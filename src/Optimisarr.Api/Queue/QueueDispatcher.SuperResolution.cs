using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;

namespace Optimisarr.Api.Queue;

/// <summary>
/// The super-resolution pipeline: a video job's frames are extracted as a PNG
/// sequence, upscaled by the engine directory-to-directory, and reassembled with the source's
/// audio, subtitles and attachments into the candidate the normal verification and replacement
/// flow then judges. It reuses <see cref="QueueDispatcher"/>'s process handling, progress
/// reporting, work-directory reservation and cleanup — a super-resolution job is the same job,
/// with a three-stage encode.
/// </summary>
public sealed partial class QueueDispatcher
{
    /// <summary>The engine options and quality check frozen before this attempt is planned.</summary>
    internal sealed record SuperResolutionChoice(SuperResolutionOptions Options, SuperResolutionQualityCheck QualityCheck);

    /// <summary>The pipeline copies audio; container selection must use that contract too.</summary>
    internal static RuleSettings SuperResolutionRules(RuleSettings saved, bool enabledForAttempt) =>
        enabledForAttempt ? saved with
        {
            VideoAudioCodec = null,
            DownmixToStereo = false,
            NormalizeOpusChannelLayout = false,
        } : saved;

    /// <summary>
    /// The job-side shape that may run through the engine at all: an ordinary replace-bound video
    /// encode. A preview or calibration sample exists to show or compare a normal encode — routing
    /// it through super-resolution would change what it previews — and non-video jobs and clips
    /// have no frames for the engine to upscale.
    /// </summary>
    internal static bool IsSuperResolutionCandidate(JobWork work) =>
        work.Spec.Kind == MediaKind.Video
        && work.Spec.VideoCodec is not null
        && !work.IsDisposable
        && work.Spec.ClipSeconds is null
        && !work.Spec.VideoOnly;

    /// <summary>
    /// The routing decision as pure facts: the job's shape and <see cref="SuperResolutionRouting"/>,
    /// the one rule every placement and claim decision shares. With the feature off, an opted-in
    /// library's jobs take exactly the path they always took.
    /// </summary>
    internal static bool RoutesThroughSuperResolution(
        JobWork work, SuperResolutionOptions options, bool libraryOptedIn) =>
        IsSuperResolutionCandidate(work)
        && SuperResolutionRouting.Applies(options.Enabled, libraryOptedIn, work.Spec.Kind, replaceBound: true);

    /// <summary>
    /// The placement a job effectively runs under. Work a worker cannot be asked to do, such as
    /// deinterlacing, stays on this server whatever the library says. Super-resolution is not such
    /// work: it keeps the operator's placement and is matched to workers by <see cref="SuperResolutionNeed"/>.
    /// </summary>
    internal static WorkPlacement EffectivePlacement(WorkPlacement placement, bool keepOnServer) =>
        keepOnServer ? WorkPlacement.LocalOnly : placement;

    /// <summary>
    /// The engine run a library's job needs from a worker, or null for an ordinary encode. One rule for
    /// the dispatcher, the queue page and the claim route, so they cannot disagree about who may take it.
    /// </summary>
    internal static SuperResolutionRequirement? SuperResolutionNeed(
        SuperResolutionOptions server, bool libraryOptedIn, string? engine, string? model, int? scale,
        MediaKind kind, bool replaceBound) =>
        SuperResolutionRouting.Applies(server.Enabled, libraryOptedIn, kind, replaceBound)
            // Where the engine is installed on this server says nothing about a worker.
            ? SuperResolutionRequirement.For(server.ForEngine(SuperResolutionEnginePaths.Bundled, engine, model, scale))
            : null;

    /// <summary>
    /// The work an upscaled attempt is judged as: the candidate is expected at the upscaled size,
    /// verification follows the library's quality check with the size-saving gates off, the size
    /// forecast is skipped, and the result always waits for a person to approve its replacement.
    /// </summary>
    internal static JobWork PrepareSuperResolutionWork(
        JobWork work, SuperResolutionOptions options, SuperResolutionQualityCheck qualityCheck)
    {
        var upscaled = options.UpscaledSize(work.SourcePicture)
            ?? throw new InvalidOperationException(
                "Super-resolution needs the source's picture dimensions, which the probe does not report. Re-probe the file and retry.");
        return work with
        {
            VerificationPolicy = SuperResolutionPolicy.ForUpscaledCandidate(work.VerificationPolicy, qualityCheck),
            // The encoder copies audio untouched, so nothing is re-encoded, downmixed or filtered,
            // and no soundtrack bitrate search runs.
            Original = work.Original with
            {
                ExpectedWidth = upscaled.Width,
                ExpectedHeight = upscaled.Height,
                PixelShapeMustMatch = true,
                AudioReencoded = false,
                AudioDownmixed = false,
                AudioFiltered = false,
                ExpectedAudioCodec = null,
            },
            AdaptiveSoundtrackQuality = false,
            BypassSizePreflight = true,
            AutoReplace = false,
            MoveOnComplete = false,
            TargetFolder = null,
            MoveOverwrite = false,
        };
    }

    /// <summary>The engine's command for each batch of pictures, with threads to suit this server.</summary>
    internal static Func<string, string, IReadOnlyList<string>> EngineCommand(
        SuperResolutionOptions options, string modelsRoot, PictureSize upscaled, int processors, int cpuThreadLimit)
    {
        var run = SuperResolutionThreads.Apply(options, upscaled, processors, cpuThreadLimit);
        return (input, output) => options.Engine.BuildArguments(input, output, modelsRoot, run);
    }

    /// <summary>
    /// One super-resolution attempt as a bounded stream (see <see cref="SuperResolutionPipeline"/>).
    /// Returns the encoder's <see cref="FfmpegRun"/>, so every existing failure, verification and
    /// replacement behaviour applies unchanged to the candidate it produced.
    /// </summary>
    private async Task<FfmpegRun> RunSuperResolutionAsync(
        int jobId,
        JobWork work,
        SuperResolutionOptions options,
        CancellationToken cancellationToken)
    {
        // The options were frozen when this attempt was planned: the expected dimensions
        // verification holds the candidate to came from them, so a settings edit mid-attempt
        // must not change the engine run.
        RefuseUnsuitableSource(work, options);

        var detection = await new SuperResolutionDetectionService(options).DetectAsync(cancellationToken);
        if (detection.Readiness != SuperResolutionReadiness.Ready || detection.BinaryPath is null || detection.ModelsRoot is null)
        {
            throw new InvalidOperationException(
                "Super-resolution is enabled for this library but the engine is not usable: " +
                string.Join(" ", detection.Problems));
        }

        var source = await ProbeSuperResolutionSourceAsync(work.Spec.InputPath, cancellationToken, work.Spec.Deinterlace);
        if (source.Refusal is { } refusal)
        {
            throw new InvalidOperationException(refusal + " Leave the file to the normal pipeline.");
        }
        var frameRate = source.FrameRate ?? work.VideoFrameRate ?? throw new InvalidOperationException(
            "Super-resolution needs the source's frame rate, which the probe does not report. Re-probe the file and retry.");
        var sourcePicture = work.SourcePicture!;
        var upscaled = options.UpscaledSize(sourcePicture)!;

        var queue = await GetQueueSettingsAsync(cancellationToken);
        var free = WorkPaths.TryGetAvailableFreeSpace(_workRoot);
        var framesPerBatch = SuperResolutionBatchPlan.FramesPerBatch(
            sourcePicture, options.Scale, free ?? long.MaxValue, queue.MinFreeDiskBytes);
        var batchBytes = SuperResolutionBatchPlan.MinimumFrames
            * SuperResolutionBatchPlan.WorstCaseBytesPerFrame(sourcePicture, options.Scale);
        if (framesPerBatch is not { } frames)
        {
            throw new InvalidOperationException(
                $"Super-resolution needs about {batchBytes / (1024.0 * 1024 * 1024):0.#} GiB of working space above the " +
                "free-space reserve for even a small batch of pictures. Free some space on the work volume and retry.");
        }

        var workspace = WorkOutputRoot.ForSuperResolution(_workRoot, jobId, Guid.NewGuid());
        // Matroska attachments are added by a copy after the encode; see BuildAttachmentRemux.
        var videoPass = !work.Spec.VideoOnly && source.AttachmentCount > 0 && !IsMp4Family(work.Spec.OutputPath)
            ? SuperResolutionCommandBuilder.VideoPassPath(workspace, work.Spec.OutputPath)
            : null;
        var encoderArguments = SuperResolutionCommandBuilder.BuildEncoder(
            work.Spec, work.VideoEncoder!, frameRate, work.CpuThreadLimit, OptimisedMarkerValue, source.VideoStartSeconds,
            source.BitDepth, source.Colour!, source.PixelAspect, videoPass);
        await UpdateStageArgumentsAsync(jobId, encoderArguments, cancellationToken);
        logger.LogInformation(
            "Job {JobId}: super-resolution — {Frames} pictures per batch, {Run}, noise {Noise}, device {Device}",
            jobId, frames, options.RunDescription, options.NoiseLevel, options.Device);

        var expectedFrames = SuperResolutionBatchPlan.EstimateExpectedFrames(work.FrameCount, work.DurationSeconds, frameRate);
        using var outputDirectory = WorkPaths.PrepareOutputDirectory(work.Spec.OutputPath, ReserveWorkDirectory);
        var request = new SuperResolutionRunRequest(
            transcodeOptions.Ffmpeg,
            detection.BinaryPath,
            SuperResolutionCommandBuilder.BuildDecoder(work.Spec.InputPath, work.CpuThreadLimit, source.BitDepth, source.Colour!, work.Spec.Deinterlace, work.Spec.Denoise),
            encoderArguments,
            EngineCommand(options, detection.ModelsRoot, upscaled, Environment.ProcessorCount, work.CpuThreadLimit),
            workspace,
            upscaled,
            expectedFrames,
            frames,
            frames * SuperResolutionBatchPlan.WorstCaseBytesPerFrame(sourcePicture, options.Scale),
            queue.MinFreeDiskBytes,
            SuperResolutionPipeline.StallLimit)
        {
            Finish = videoPass is null ? null : new SuperResolutionFinish(
                SuperResolutionCommandBuilder.BuildAttachmentRemux(videoPass, work.Spec.InputPath, work.Spec.OutputPath),
                work.Spec.OutputPath,
                SuperResolutionFinish.AllowanceFor(new FileInfo(work.Spec.InputPath).Length)),
        };
        var hooks = new SuperResolutionRunHooks(
            () => WorkPaths.TryGetAvailableFreeSpace(_workRoot),
            () => pauseManager.IsPaused,
            processId => TrackProcess(processId, hardwareEncoder: false),
            fraction => UpdateProgressAsync(jobId, fraction),
            TrackEncoder: processId => TrackProcess(processId, IsHardwareEncoder(work.VideoEncoder)),
            TryReportEngineOutput: log =>
            {
                var devices = SuperResolutionVulkanDevice.ParseDevices(log);
                var selected = SuperResolutionVulkanDevice.ResolveSelectedDevice(devices, options);
                if (selected is null)
                {
                    return false;
                }
                if (SuperResolutionVulkanDevice.SoftwareFallbackWarning(selected, options) is { } warning)
                {
                    logger.LogWarning("Job {JobId}: {Warning}", jobId, warning);
                }
                else
                {
                    logger.LogInformation("Job {JobId}: super-resolution using Vulkan device [{Index}] {DeviceName}",
                        jobId, selected.Index, selected.Name);
                }
                return true;
            },
            ReportBatchCompleted: (batch, written, expected) =>
            {
                if (expected is > 0)
                {
                    logger.LogInformation("Job {JobId}: super-resolution batch {Batch} complete ({Written}/{Expected} pictures)",
                        jobId, batch, written, expected);
                }
                else
                {
                    logger.LogInformation("Job {JobId}: super-resolution batch {Batch} complete ({Written} pictures)",
                        jobId, batch, written);
                }
            });
        var pipelineRun = await SuperResolutionPipeline.RunAsync(request, hooks, cancellationToken);
        var run = new FfmpegRun(pipelineRun.ExitCode, pipelineRun.Error, pipelineRun.Log);
        if (run.ExitCode != 0 || source.AttachmentCount == 0 || IsMp4Family(work.Spec.OutputPath))
        {
            return run;
        }

        var candidate = await ProbeSuperResolutionSourceAsync(work.Spec.OutputPath, cancellationToken);
        return MissingAttachments(source, candidate, work.Spec.OutputPath) is { } missing
            ? run with { ExitCode = -1, Error = missing }
            : run;

        IDisposable TrackProcess(int processId, bool hardwareEncoder)
        {
            var registration = encodes.Track(processId, hardwareEncoder);
            pauseManager.OnEncodeStarted(processId);
            return registration;
        }
    }

    /// <summary>
    /// Freezes a super-resolution job for a worker that proved its engine run, or says why it cannot be
    /// offered. The worker only encodes: it is asked for no measurement and no verification evidence,
    /// even where the server asks that of ordinary jobs, so every gate runs here on what it delivers.
    /// </summary>
    private async Task<RemoteWorkPlan> PrepareRemoteSuperResolutionAsync(
        int jobId, JobWork loaded, SuperResolutionChoice saved, WorkerCapabilities worker, CancellationToken cancellationToken)
    {
        if (!WorkPlacementPolicy.MayRunOnWorker(loaded.Placement))
        {
            return RemoteWorkPlan.Refused("The library keeps its work on this server.");
        }

        // The saved device and engine paths describe this server. A worker uses its own.
        var options = saved.Options with { Device = "auto", BinaryPath = string.Empty, ModelsPath = string.Empty };
        JobWork work;
        try
        {
            RefuseUnsuitableSource(loaded, options);
            work = PrepareSuperResolutionWork(
                loaded with { SuperResolution = saved with { Options = options } }, options, saved.QualityCheck);
        }
        catch (InvalidOperationException unsuitable)
        {
            await FailQueuedJobAsync(jobId, unsuitable.Message, cancellationToken);
            return RemoteWorkPlan.Refused(unsuitable.Message);
        }

        var picture = work.SourcePicture!;
        // Settled before the source is probed, because an unsuitable worker asks again every few seconds.
        if (worker.ProtocolVersion < WorkerProtocol.SuperResolutionVersion
            || worker.SuperResolution?.Supports(SuperResolutionRequirement.For(options)) != true)
        {
            return RemoteWorkPlan.Refused($"The worker has not proved {options.RunDescription} on a Vulkan GPU.");
        }
        if (WorkerScratchBudget.PlanSuperResolution(
            work.Original.SizeBytes, picture, options.Scale, hasAttachments: false, worker.FreeScratchBytes) is null)
        {
            return RemoteWorkPlan.Refused("The worker does not have enough working space for the source, the upscaled file and one batch of pictures.");
        }

        SuperResolutionSource source;
        try
        {
            source = await ProbeSuperResolutionSourceAsync(work.Original.Path, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or JsonException
            || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return RemoteWorkPlan.Refused($"The source could not be read for super-resolution: {ex.Message}");
        }

        if ((source.FrameRate ?? work.VideoFrameRate) is not { } frameRate)
        {
            const string noFrameRate = "Super-resolution needs the source's frame rate, which the probe does not report. Re-probe the file and retry.";
            await FailQueuedJobAsync(jobId, noFrameRate, cancellationToken);
            return RemoteWorkPlan.Refused(noFrameRate);
        }

        var plan = RemoteSuperResolutionPlanner.Plan(
            options, worker.SuperResolution, work.Spec, work.VideoEncoder!, source, picture, frameRate,
            SuperResolutionBatchPlan.EstimateExpectedFrames(work.FrameCount, work.DurationSeconds, frameRate),
            work.Original.SizeBytes, worker.FreeScratchBytes, OptimisedMarkerValue);
        if (plan.Assignment is not { } assignment)
        {
            if (plan.SourceUnsuitable)
            {
                await FailQueuedJobAsync(jobId, plan.Reason!, cancellationToken);
            }
            return RemoteWorkPlan.Refused(plan.Reason!);
        }

        // The encoder stage stands for the job wherever one command is shown or recorded.
        work = work with
        {
            Arguments = assignment.EncoderArguments,
            SoftwareFallbackArguments = null,
            UsedHardwareDecode = false,
            UsedHardwareToneMap = false,
        };
        return RemoteWorkPlan.For(new RemoteAssignment(
            work.VideoEncoder,
            work.Arguments,
            Path.GetExtension(work.Spec.OutputPath).TrimStart('.'),
            work.VerificationPolicy,
            work.Original.VmafModel ?? QualityScoreCommandBuilder.ModelVersionFor(
                picture.Width, picture.Height, referenceFrameRate: frameRate),
            VerificationWorkJson: JsonSerializer.Serialize(work, ReportJsonOptions),
            RequestedVideoQuality: work.VideoQuality?.Requested,
            EffectiveVideoQuality: work.VideoQuality?.Effective,
            VideoQualityMode: work.VideoQuality?.Mode,
            // The size the working space was planned for, so the two cannot disagree after a rescan.
            SourceBytes: work.Original.SizeBytes,
            SuperResolution: assignment));
    }

    /// <summary>
    /// Why a candidate lost attachments, or null. Verification does not compare attachments, so the
    /// subtitle fonts this pipeline promises to keep are checked wherever the file was encoded.
    /// </summary>
    internal static string? MissingAttachments(SuperResolutionSource source, SuperResolutionSource candidate, string candidatePath) =>
        IsMp4Family(candidatePath) || candidate.AttachmentCount >= source.AttachmentCount
            ? null
            : $"The candidate kept {candidate.AttachmentCount} of the source's {source.AttachmentCount} attachments, " +
                "such as subtitle fonts; it was not accepted.";

    private static bool IsMp4Family(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov";

    /// <summary>One ffprobe of a file's streams, read by <see cref="SuperResolutionSource"/>.</summary>
    private async Task<SuperResolutionSource> ProbeSuperResolutionSourceAsync(string path, CancellationToken cancellationToken, bool deinterlaced = false)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ISuperResolutionSourceProbe>().ProbeAsync(path, deinterlaced, cancellationToken);
    }

    /// <summary>A source the pipeline cannot faithfully upscale is refused with a clear reason
    /// before anything runs — never silently processed into a wrong result.</summary>
    internal static void RefuseUnsuitableSource(JobWork work, SuperResolutionOptions options)
    {
        var problems = options.Validate();
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                "The super-resolution configuration is not valid: " + problems[0].Message);
        }
        // The candidate's expected size is the promise verification holds the output to. A
        // source whose dimensions were never probed gives no honest expectation, and guessing
        // one would turn the dimension gate into either a rubber stamp or a false accusation.
        if (work.SourcePicture is not { } sourcePicture
            || sourcePicture.Width <= 0 || sourcePicture.Height <= 0)
        {
            throw new InvalidOperationException(
                "Super-resolution needs the source's picture dimensions, which the probe does not report. " +
                "Re-probe the file and retry.");
        }
        if (SuperResolutionBatchPlan.FramesPerBatch(sourcePicture, options.Scale, long.MaxValue, 0) is null)
        {
            throw new InvalidOperationException(
                $"Pictures of {sourcePicture.Width}x{sourcePicture.Height} are too large to upscale {options.Scale}x within the " +
                "pipeline's working-space limit. Choose a smaller scale or leave the file to the normal pipeline.");
        }
        if (work.Original.IsHdr)
        {
            throw new InvalidOperationException(
                "Super-resolution does not support HDR sources: the frame extraction would fold the " +
                "HDR picture into SDR. Leave the file to the normal pipeline.");
        }
        if (work.Spec.SourceIsVariableFrameRate)
        {
            throw new InvalidOperationException(
                "Super-resolution does not support variable-frame-rate sources: reassembling the " +
                "upscaled frames at a constant rate would mistime them.");
        }
        if (work.Spec.CropTo is { } crop)
        {
            throw new InvalidOperationException(
                $"This library's rules crop the picture to {crop.Width}x{crop.Height}, which a " +
                "super-resolution job does not apply. Remove the crop for this library or leave the file to the normal pipeline.");
        }
        if (work.Spec.DownscaleTo is { } downscale)
        {
            throw new InvalidOperationException(
                $"This library's rules downscale to {downscale.Width}x{downscale.Height}, which a " +
                "super-resolution job contradicts: the engine upscales, it does not shrink. Remove the downscale or leave the file to the normal pipeline.");
        }
        if (work.Spec.FrameRate is { } decimation)
        {
            throw new InvalidOperationException(
                "This library's rules cap the frame rate, which a super-resolution job does not " +
                "apply: the engine runs on every source frame. Remove the cap or leave the file to the normal pipeline.");
        }
        if (IsHardwareEncoder(work.VideoEncoder)
            && work.VideoEncoder is not ("h264_nvenc" or "hevc_nvenc" or "av1_nvenc"))
        {
            throw new InvalidOperationException(
                $"Super-resolution reassembles with the library's encoder ({work.VideoEncoder}), which is a " +
                "hardware encoder not supported by the super-resolution pipeline. Choose software " +
                "or NVIDIA NVENC in the queue's encoder mode, or leave this file to the normal pipeline.");
        }
    }

    private Task UpdateStageArgumentsAsync(int jobId, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
        WithJobAsync(jobId, job =>
        {
            job.FfmpegArguments = string.Join(' ', arguments);
            job.UpdatedAt = DateTimeOffset.UtcNow;
        }, cancellationToken);
}
