using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Diagnostics;
using Optimisarr.Api.Endpoints;
using Optimisarr.Api.Library;
using Optimisarr.Api.Metrics;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Security;
using Optimisarr.Api.Setup;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Settings;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Verification;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

internal static class LibraryEndpoints
{
    public static void MapLibraryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/libraries", async (OptimisarrDbContext db, CancellationToken cancellationToken) =>
        {
            var libraries = await db.Libraries
                .AsNoTracking()
                .OrderBy(library => library.Name)
                .Select(library => new { Library = library, FileCount = library.MediaFiles.Count })
                .ToListAsync(cancellationToken);

            return Results.Ok(libraries.Select(row => LibraryDto.From(row.Library, row.FileCount)));
        })
        .WithName("ListLibraries");

        // Pre-flight access check for a library's path: confirms Optimisarr can reach, read, and (most
        // importantly for safe replacement) write the folder, so a permissions problem surfaces here
        // rather than as a failed replace later.
        app.MapGet("/api/libraries/{id:int}/access", async (
            int id,
            OptimisarrDbContext db,
            IHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var library = await db.Libraries.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
            if (library is null)
            {
                return ApiErrors.NotFound("library.notFound", $"No library with id {id}.", new { id });
            }

            var (exists, readable, writable) = PathAccessProbe.Probe(library.Path);
            var evidence = FileSystemEvidenceProbe.Probe(library.Path);
            var workEvidence = FileSystemEvidenceProbe.Probe(WorkPaths.Resolve(environment));
            var quarantineEvidence = FileSystemEvidenceProbe.Probe(TrashPaths.Resolve(environment));
            return Results.Ok(new
            {
                path = library.Path,
                exists,
                readable,
                writable,
                ok = LibraryAccessEvaluator.IsOk(exists, readable, writable),
                message = LibraryAccessEvaluator.Describe(exists, readable, writable),
                issue = SetupPathIssueClassifier.ToWireValue(SetupPathIssueClassifier.Classify(
                    exists,
                    readable,
                    writable,
                    evidence.AvailableBytes,
                    requiredBytes: null)),
                evidence.FileSystemId,
                evidence.MountId,
                evidence.MountPoint,
                evidence.FileSystemType,
                evidence.AvailableBytes,
                evidence.TotalBytes,
                atomicWithWork = AtomicRelationship(evidence, workEvidence),
                atomicWithQuarantine = AtomicRelationship(evidence, quarantineEvidence)
            });
        })
        .WithName("CheckLibraryAccess");

        // Says whether a folder may collect a library's optimised files, and why not when it may
        // not, so the editor can explain a refusal before Save rather than after it.
        app.MapPost("/api/libraries/target-folder-check", async (
            TargetFolderCheckRequest request,
            OptimisarrDbContext db,
            IHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var path = request.Path?.Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                return ApiErrors.BadRequest("library.validation", "A folder is required.");
            }

            var libraryPath = request.LibraryPath?.Trim();
            if (!TargetFolderRule.IsUsablePath(path)
                || (!string.IsNullOrWhiteSpace(libraryPath) && !TargetFolderRule.IsUsablePath(libraryPath)))
            {
                return ApiErrors.BadRequest("library.validation", "That is not a path this server can use.");
            }

            // An unsaved library's own folder counts too, so the editor can refuse a folder inside
            // the library it is about to create or move.
            var beingSaved = string.IsNullOrWhiteSpace(libraryPath)
                ? null
                : new LibraryFolder(request.LibraryName?.Trim() ?? string.Empty, libraryPath);
            return Results.Ok(await TargetFolderGuard.CheckAsync(
                path, db, environment, cancellationToken, beingSaved, beingSaved is null ? null : request.LibraryId));
        })
        .WithName("CheckLibraryTargetFolder");

        app.MapPost("/api/libraries", async (
            SaveLibraryRequest request,
            OptimisarrDbContext db,
            IHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            if (!LibraryRequestParser.TryParse(request, out var parsed, out var error))
            {
                return ApiErrors.BadRequest("library.validation", error!);
            }

            if (await db.Libraries.AnyAsync(library => library.Path == parsed.Path, cancellationToken))
            {
                return ApiErrors.Conflict("library.pathConflict", $"A library already exists for path: {parsed.Path}", new { path = parsed.Path });
            }

            if (await RefusedTargetFolderAsync(parsed, null, db, environment, cancellationToken) is { } refused)
            {
                return refused;
            }

            var library = new Optimisarr.Data.Library
            {
                Name = parsed.Name,
                Path = parsed.Path,
                MediaType = parsed.MediaType,
                RuleProfile = parsed.RuleProfile,
                Enabled = parsed.Enabled,
                Priority = parsed.Priority,
                MinFileSizeBytes = parsed.MinFileSizeBytes,
                MaxHeight = parsed.MaxHeight,
                VideoDownscaleHeight = parsed.VideoDownscaleHeight,
                MaxFrameRate = parsed.MaxFrameRate,
                CropBlackBars = parsed.CropBlackBars,
                ReencodeSameCodecAboveBytes = parsed.ReencodeSameCodecAboveBytes,
                SkipEfficientSources = parsed.SkipEfficientSources,
                TargetVideoCodec = parsed.TargetVideoCodec,
                TargetContainer = parsed.TargetContainer,
                HdrHandling = parsed.HdrHandling,
                OptimiseDolbyVision = parsed.OptimiseDolbyVision,
                DeinterlaceVideo = parsed.DeinterlaceVideo,
                NoiseReduction = parsed.NoiseReduction ?? NoiseReduction.Off,
                ExcludePaths = parsed.ExcludePaths,
                ExcludeHardLinkedFiles = parsed.ExcludeHardLinkedFiles,
                SkipSourceCodecs = parsed.SkipSourceCodecs,
                ContentTune = parsed.ContentTune,
                MaxBitrateKbps = parsed.MaxBitrateKbps,
                MinBitrateKbps = parsed.MinBitrateKbps,
                StrongerAdaptiveQuantisation = parsed.StrongerAdaptiveQuantisation,
                QualityCrf = parsed.QualityCrf,
                EncoderPreset = parsed.EncoderPreset,
                AudioTargetCodec = parsed.AudioTargetCodec,
                AudioBitrateKbps = parsed.AudioBitrateKbps,
                VideoAudioCodec = parsed.VideoAudioCodec,
                VideoAudioBitrateKbps = parsed.VideoAudioBitrateKbps,
                DownmixToStereo = parsed.DownmixToStereo,
                NormalizeOpusChannelLayout = parsed.NormalizeOpusChannelLayout,
                TrimAudioSilence = parsed.TrimAudioSilence,
                AudioSilenceThresholdDb = parsed.AudioSilenceThresholdDb,
                AudioSilenceMinimumSeconds = parsed.AudioSilenceMinimumSeconds,
                TrimSilenceWithoutConverting = parsed.TrimSilenceWithoutConverting,
                SuperResolutionEnabled = parsed.SuperResolutionEnabled,
                SuperResolutionQualityCheck = parsed.SuperResolutionQualityCheck,
                SuperResolutionEngine = parsed.SuperResolutionEngine,
                SuperResolutionModel = parsed.SuperResolutionModel,
                SuperResolutionScale = parsed.SuperResolutionScale,
                KeepAudioLanguages = parsed.KeepAudioLanguages,
                KeepSubtitleLanguages = parsed.KeepSubtitleLanguages,
                MinimumTrackRemovalSavingPercent = parsed.MinimumTrackRemovalSavingPercent,
                MinimumTrackRemovalSavingBytes = parsed.MinimumTrackRemovalSavingBytes,
                KeyframeIntervalSeconds = parsed.KeyframeIntervalSeconds,
                ReencodeLossyAudio = parsed.ReencodeLossyAudio,
                TargetImageFormat = parsed.TargetImageFormat,
                ImageQuality = parsed.ImageQuality,
                ReencodeLossyImages = parsed.ReencodeLossyImages,
                ImageDownscaleMode = parsed.ImageDownscaleMode,
                ImageDownscaleValue = parsed.ImageDownscaleValue,
                MoveOnComplete = parsed.MoveOnComplete,
                TargetFolder = parsed.TargetFolder,
                MoveOverwrite = parsed.MoveOverwrite,
                MinVmafHarmonicMean = parsed.MinVmafHarmonicMean,
                MinVmafMin = parsed.MinVmafMin,
                VmafQualityGateEnabled = parsed.VmafQualityGateEnabled,
                MinVmafCatastrophicMin = parsed.MinVmafCatastrophicMin,
                ClipVmafEnabled = parsed.ClipVmafEnabled,
                VmafFrameSubsample = parsed.VmafFrameSubsample,
                DurationTolerancePercent = parsed.DurationTolerancePercent,
                RequireAudioRetained = parsed.RequireAudioRetained,
                RequireSubtitlesRetained = parsed.RequireSubtitlesRetained,
                RequireSizeReduction = parsed.RequireSizeReduction,
                MinimumSizeSavingPercent = parsed.MinimumSizeSavingPercent,
                MaximumSizeSavingPercent = parsed.MaximumSizeSavingPercent,
                AudioLoudnessGateEnabled = parsed.AudioLoudnessGateEnabled,
                MaxLoudnessDriftLufs = parsed.MaxLoudnessDriftLufs,
                AudioClippingGateEnabled = parsed.AudioClippingGateEnabled,
                AudioQualityReportingEnabled = parsed.AudioQualityReportingEnabled,
                AudioQualityGateEnabled = parsed.AudioQualityGateEnabled,
                MaximumAudioQualityDistance = parsed.MaximumAudioQualityDistance,
                SoundtrackQualityReportingEnabled = parsed.SoundtrackQualityReportingEnabled,
                SoundtrackQualityGateEnabled = parsed.SoundtrackQualityGateEnabled,
                MaximumSoundtrackQualityDistance = parsed.MaximumSoundtrackQualityDistance,
                MaxTruePeakDbtp = parsed.MaxTruePeakDbtp,
                ImageQualityGateEnabled = parsed.ImageQualityGateEnabled,
                ImagePerceptualReportingEnabled = parsed.ImagePerceptualReportingEnabled,
                ImagePerceptualGateEnabled = parsed.ImagePerceptualGateEnabled,
                MinimumImagePerceptualScore = parsed.MinimumImagePerceptualScore,
                MinimumImageSsim = parsed.MinimumImageSsim,
                ImageMetadataGateEnabled = parsed.ImageMetadataGateEnabled,
                VideoQualityStrategy = parsed.VideoQualityStrategy,
                AdaptiveAudioQuality = parsed.AdaptiveAudioQuality,
                AdaptiveImageQuality = parsed.AdaptiveImageQuality,
                AdaptiveSoundtrackQuality = parsed.AdaptiveSoundtrackQuality,
                WorkPlacement = parsed.WorkPlacement,
                AutoEnqueueEnabled = parsed.AutoEnqueueEnabled,
                AutoEnqueueWindowStart = parsed.AutoEnqueueWindowStart,
                AutoEnqueueWindowEnd = parsed.AutoEnqueueWindowEnd,
                AutoReplace = parsed.AutoReplace
            };
            db.Libraries.Add(library);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Created($"/api/libraries/{library.Id}", LibraryDto.From(library, 0));
        })
        .WithName("CreateLibrary");

        app.MapPut("/api/libraries/{id:int}", async (
            int id,
            SaveLibraryRequest request,
            OptimisarrDbContext db,
            IHostEnvironment environment,
            CancellationToken cancellationToken) =>
        {
            var library = await db.Libraries.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
            if (library is null)
            {
                return ApiErrors.NotFound("library.notFound", $"No library with id {id}.", new { id });
            }

            request = request with
            {
                AdaptiveAudioQuality = request.AdaptiveAudioQuality ?? library.AdaptiveAudioQuality,
                AdaptiveImageQuality = request.AdaptiveImageQuality ?? library.AdaptiveImageQuality,
                AdaptiveSoundtrackQuality = request.AdaptiveSoundtrackQuality ?? library.AdaptiveSoundtrackQuality,
                AudioQualityGateEnabled = request.AudioQualityGateEnabled ?? library.AudioQualityGateEnabled,
                AudioQualityReportingEnabled = request.AudioQualityReportingEnabled ?? library.AudioQualityReportingEnabled,
                MaximumAudioQualityDistance = request.MaximumAudioQualityDistance ?? library.MaximumAudioQualityDistance,
                SoundtrackQualityGateEnabled = request.SoundtrackQualityGateEnabled ?? library.SoundtrackQualityGateEnabled,
                MaximumSoundtrackQualityDistance = request.MaximumSoundtrackQualityDistance ?? library.MaximumSoundtrackQualityDistance,
                ImagePerceptualReportingEnabled = request.ImagePerceptualReportingEnabled ?? library.ImagePerceptualReportingEnabled,
                ImagePerceptualGateEnabled = request.ImagePerceptualGateEnabled ?? library.ImagePerceptualGateEnabled,
                MinimumImagePerceptualScore = request.MinimumImagePerceptualScore ?? library.MinimumImagePerceptualScore,
                // An update that leaves the field out keeps the library's stored choice; only an
                // explicit false turns the automatic conversion off.
                NormalizeOpusChannelLayout = request.NormalizeOpusChannelLayout ?? library.NormalizeOpusChannelLayout,
                // A client older than silence trimming leaves these out; the library keeps its settings.
                TrimAudioSilence = request.TrimAudioSilence ?? library.TrimAudioSilence,
                AudioSilenceThresholdDb = request.AudioSilenceThresholdDb ?? library.AudioSilenceThresholdDb,
                AudioSilenceMinimumSeconds = request.AudioSilenceMinimumSeconds ?? library.AudioSilenceMinimumSeconds,
                TrimSilenceWithoutConverting = request.TrimSilenceWithoutConverting ?? library.TrimSilenceWithoutConverting,
            };

            if (!LibraryRequestParser.TryParse(request, out var parsed, out var error))
            {
                return ApiErrors.BadRequest("library.validation", error!);
            }

            if (await db.Libraries.AnyAsync(l => l.Path == parsed.Path && l.Id != id, cancellationToken))
            {
                return ApiErrors.Conflict("library.pathConflict", $"A library already exists for path: {parsed.Path}", new { path = parsed.Path });
            }

            if (await RefusedTargetFolderAsync(parsed, id, db, environment, cancellationToken) is { } refused)
            {
                return refused;
            }

            library.Name = parsed.Name;
            library.Path = parsed.Path;
            library.MediaType = parsed.MediaType;
            library.RuleProfile = parsed.RuleProfile;
            library.Enabled = parsed.Enabled;
            library.Priority = parsed.Priority;
            library.MinFileSizeBytes = parsed.MinFileSizeBytes;
            library.MaxHeight = parsed.MaxHeight;
            library.VideoDownscaleHeight = parsed.VideoDownscaleHeight;
            library.MaxFrameRate = parsed.MaxFrameRate;
            library.CropBlackBars = parsed.CropBlackBars;
            library.ReencodeSameCodecAboveBytes = parsed.ReencodeSameCodecAboveBytes;
            library.SkipEfficientSources = parsed.SkipEfficientSources;
            library.TargetVideoCodec = parsed.TargetVideoCodec;
            library.TargetContainer = parsed.TargetContainer;
            library.HdrHandling = parsed.HdrHandling;
            library.OptimiseDolbyVision = parsed.OptimiseDolbyVision;
            library.DeinterlaceVideo = parsed.DeinterlaceVideo;
            library.NoiseReduction = parsed.NoiseReduction ?? library.NoiseReduction;
            library.ExcludePaths = parsed.ExcludePaths;
            library.ExcludeHardLinkedFiles = parsed.ExcludeHardLinkedFiles;
            library.SkipSourceCodecs = parsed.SkipSourceCodecs;
            library.ContentTune = parsed.ContentTune;
            library.MaxBitrateKbps = parsed.MaxBitrateKbps;
            library.MinBitrateKbps = parsed.MinBitrateKbps;
            library.StrongerAdaptiveQuantisation = parsed.StrongerAdaptiveQuantisation;
            library.QualityCrf = parsed.QualityCrf;
            library.EncoderPreset = parsed.EncoderPreset;
            library.AudioTargetCodec = parsed.AudioTargetCodec;
            library.AudioBitrateKbps = parsed.AudioBitrateKbps;
            library.VideoAudioCodec = parsed.VideoAudioCodec;
            library.VideoAudioBitrateKbps = parsed.VideoAudioBitrateKbps;
            library.DownmixToStereo = parsed.DownmixToStereo;
            library.NormalizeOpusChannelLayout = parsed.NormalizeOpusChannelLayout;
            library.TrimAudioSilence = parsed.TrimAudioSilence;
            library.AudioSilenceThresholdDb = parsed.AudioSilenceThresholdDb;
            library.AudioSilenceMinimumSeconds = parsed.AudioSilenceMinimumSeconds;
            library.TrimSilenceWithoutConverting = parsed.TrimSilenceWithoutConverting;
            library.SuperResolutionEnabled = parsed.SuperResolutionEnabled;
            library.SuperResolutionQualityCheck = parsed.SuperResolutionQualityCheck;
            if (parsed.SuperResolutionChoiceSent)
            {
                library.SuperResolutionEngine = parsed.SuperResolutionEngine;
                library.SuperResolutionModel = parsed.SuperResolutionModel;
                library.SuperResolutionScale = parsed.SuperResolutionScale;
            }
            library.KeepAudioLanguages = parsed.KeepAudioLanguages;
            library.KeepSubtitleLanguages = parsed.KeepSubtitleLanguages;
            library.MinimumTrackRemovalSavingPercent = parsed.MinimumTrackRemovalSavingPercent;
            library.MinimumTrackRemovalSavingBytes = parsed.MinimumTrackRemovalSavingBytes;
            library.KeyframeIntervalSeconds = parsed.KeyframeIntervalSeconds;
            library.ReencodeLossyAudio = parsed.ReencodeLossyAudio;
            library.TargetImageFormat = parsed.TargetImageFormat;
            library.ImageQuality = parsed.ImageQuality;
            library.ReencodeLossyImages = parsed.ReencodeLossyImages;
            library.ImageDownscaleMode = parsed.ImageDownscaleMode;
            library.ImageDownscaleValue = parsed.ImageDownscaleValue;
            library.MoveOnComplete = parsed.MoveOnComplete;
            library.TargetFolder = parsed.TargetFolder;
            library.MoveOverwrite = parsed.MoveOverwrite;
            library.MinVmafHarmonicMean = parsed.MinVmafHarmonicMean;
            library.MinVmafMin = parsed.MinVmafMin;
            library.VmafQualityGateEnabled = parsed.VmafQualityGateEnabled;
            library.MinVmafCatastrophicMin = parsed.MinVmafCatastrophicMin;
            library.ClipVmafEnabled = parsed.ClipVmafEnabled;
            library.VmafFrameSubsample = parsed.VmafFrameSubsample;
            library.DurationTolerancePercent = parsed.DurationTolerancePercent;
            library.RequireAudioRetained = parsed.RequireAudioRetained;
            library.RequireSubtitlesRetained = parsed.RequireSubtitlesRetained;
            library.RequireSizeReduction = parsed.RequireSizeReduction;
            library.MinimumSizeSavingPercent = parsed.MinimumSizeSavingPercent;
            library.MaximumSizeSavingPercent = parsed.MaximumSizeSavingPercent;
            library.AudioLoudnessGateEnabled = parsed.AudioLoudnessGateEnabled;
            library.MaxLoudnessDriftLufs = parsed.MaxLoudnessDriftLufs;
            library.AudioClippingGateEnabled = parsed.AudioClippingGateEnabled;
            library.AudioQualityReportingEnabled = request.AudioQualityReportingEnabled ?? library.AudioQualityReportingEnabled;
            library.AudioQualityGateEnabled = parsed.AudioQualityGateEnabled;
            library.MaximumAudioQualityDistance = parsed.MaximumAudioQualityDistance;
            library.SoundtrackQualityReportingEnabled = request.SoundtrackQualityReportingEnabled ?? library.SoundtrackQualityReportingEnabled;
            library.SoundtrackQualityGateEnabled = parsed.SoundtrackQualityGateEnabled;
            library.MaximumSoundtrackQualityDistance = parsed.MaximumSoundtrackQualityDistance;
            library.MaxTruePeakDbtp = parsed.MaxTruePeakDbtp;
            library.ImageQualityGateEnabled = parsed.ImageQualityGateEnabled;
            library.ImagePerceptualReportingEnabled = request.ImagePerceptualReportingEnabled ?? library.ImagePerceptualReportingEnabled;
            library.ImagePerceptualGateEnabled = request.ImagePerceptualGateEnabled ?? library.ImagePerceptualGateEnabled;
            library.MinimumImagePerceptualScore = request.MinimumImagePerceptualScore ?? library.MinimumImagePerceptualScore;
            library.MinimumImageSsim = parsed.MinimumImageSsim;
            library.ImageMetadataGateEnabled = parsed.ImageMetadataGateEnabled;
            library.VideoQualityStrategy = parsed.VideoQualityStrategy;
            library.AdaptiveAudioQuality = parsed.AdaptiveAudioQuality;
            library.AdaptiveImageQuality = parsed.AdaptiveImageQuality;
            library.AdaptiveSoundtrackQuality = parsed.AdaptiveSoundtrackQuality;
            library.WorkPlacement = parsed.WorkPlacement;
            library.AutoEnqueueEnabled = parsed.AutoEnqueueEnabled;
            library.AutoEnqueueWindowStart = parsed.AutoEnqueueWindowStart;
            library.AutoEnqueueWindowEnd = parsed.AutoEnqueueWindowEnd;
            library.AutoReplace = parsed.AutoReplace;
            library.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);

            var fileCount = await db.MediaFiles.CountAsync(f => f.LibraryId == id, cancellationToken);
            return Results.Ok(LibraryDto.From(library, fileCount));
        })
        .WithName("UpdateLibrary");

        // Stops the library's unfinished work and discards its scratch files before the rows go.
        // Refused while an original can still be put back, because its record would go with them.
        app.MapDelete("/api/libraries/{id:int}", async (
            int id,
            LibraryRemovalService removal,
            CancellationToken cancellationToken) =>
        {
            var outcome = await removal.RemoveAsync(id, cancellationToken);
            return outcome.Status switch
            {
                LibraryRemovalStatus.Removed => Results.NoContent(),
                LibraryRemovalStatus.NotFound =>
                    ApiErrors.NotFound("library.notFound", $"No library with id {id}.", new { id }),
                LibraryRemovalStatus.OriginalsInQuarantine => ApiErrors.Conflict("library.delete.originalsInQuarantine",
                    $"Originals from this library that can still be restored: {outcome.RestorableOriginals}. Approve or restore them in Quarantine, then delete the library.",
                    new { count = outcome.RestorableOriginals }),
                _ => ApiErrors.Conflict("library.delete.workInUse",
                    "The library was kept because one of its work files is still in use. Its unfinished jobs were stopped. Try deleting it again in a moment."),
            };
        })
        .WithName("DeleteLibrary")
        .Produces(StatusCodes.Status204NoContent)
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/libraries/{id:int}/scan", async (
            int id,
            OptimisarrDbContext db,
            LibraryInventoryService inventory,
            CancellationToken cancellationToken) =>
        {
            var library = await db.Libraries.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
            if (library is null)
            {
                return ApiErrors.NotFound("library.notFound", $"No library with id {id}.", new { id });
            }

            if (!Directory.Exists(library.Path))
            {
                return ApiErrors.BadRequest("library.pathMissing", $"Library path does not exist: {library.Path}", new { path = library.Path });
            }

            if (!LibraryPathSafety.IsSafeDirectory(library.Path))
                return ApiErrors.BadRequest("library.pathUnsafe",
                    "Library root must be a real, accessible directory without a symbolic link or reparse point. Configure the target directory as the library root.");

            var summary = await inventory.ScanAsync(library, cancellationToken);
            return Results.Ok(summary);
        })
        .WithName("ScanLibrary");

        app.MapPost("/api/libraries/scan", async (
            LibraryInventoryService inventory,
            CancellationToken cancellationToken) =>
        {
            var summary = await inventory.ScanEnabledAsync(cancellationToken);
            return Results.Ok(summary);
        })
        .WithName("ScanAllLibraries");
    }

    /// <summary>
    /// Null when the library does not save elsewhere, or its folder may be used. The library being
    /// saved is judged by the folder in the request, so moving a library onto its own target folder
    /// is refused in the same request.
    /// </summary>
    private static async Task<IResult?> RefusedTargetFolderAsync(
        ParsedLibrary parsed,
        int? id,
        OptimisarrDbContext db,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!parsed.MoveOnComplete || parsed.TargetFolder is null)
        {
            return null;
        }

        var check = await TargetFolderGuard.CheckAsync(
            parsed.TargetFolder,
            db,
            environment,
            cancellationToken,
            new LibraryFolder(parsed.Name, parsed.Path),
            id);
        return check.Allowed
            ? null
            : ApiErrors.BadRequest(
                $"library.targetFolder.{check.Reason}",
                check.Message,
                new { path = check.Path, library = check.LibraryName ?? string.Empty });
    }

    private static bool? AtomicRelationship(FileSystemEvidence first, FileSystemEvidence second) =>
        string.IsNullOrWhiteSpace(first.MountId) || string.IsNullOrWhiteSpace(second.MountId)
            ? null
            : FileSystemEvidenceProbe.SharesAtomicBoundary(first, second);
}

/// <summary>
/// The folder to judge. The library fields are optional and describe the library being edited,
/// so its unsaved name and folder are used in place of what is stored.
/// </summary>
internal sealed record TargetFolderCheckRequest(
    string? Path,
    int? LibraryId = null,
    string? LibraryName = null,
    string? LibraryPath = null);
