using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Diagnostics;
using Optimisarr.Api.Library;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Metrics;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Security;
using Optimisarr.Api.Stats;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Deduplication;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Settings;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Verification;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

internal static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/settings", async (
            SettingsStore settings,
            CancellationToken cancellationToken) =>
        {
            var queue = await settings.GetQueueSettingsAsync(cancellationToken);
            var superResolution = await settings.GetSuperResolutionOptionsAsync(cancellationToken);
            return Results.Ok(SettingsDto.From(queue, settings.RemoteWorkersAvailable, superResolution, await settings.GetRealEsrganPathsAsync(cancellationToken)));
        })
        .WithName("GetSettings");

        app.MapPut("/api/settings", async (
            SettingsDto request,
            SettingsStore settings,
            CancellationToken cancellationToken) =>
        {
            var current = await settings.GetQueueSettingsAsync(cancellationToken);
            if (!SettingsRequestParser.TryParse(request, settings.RemoteWorkersAvailable, out var parsed, out var error,
                    current.WorkerVerificationRequired, current))
            {
                return ApiErrors.BadRequest(error!.Code, error.Message);
            }

            // Validate every section before anything is stored, so a rejected request changes
            // nothing. An absent super-resolution section leaves the stored engine configuration
            // exactly as it was, so older clients and automations keep working unchanged.
            SuperResolutionOptions? superResolution = null;
            if (request.SuperResolution is { } requestedSuperResolution)
            {
                if (!SuperResolutionRequestParser.TryParse(
                        requestedSuperResolution, out var parsedSuperResolution, out var superResolutionError))
                {
                    return ApiErrors.BadRequest(superResolutionError!.Code, superResolutionError.Message);
                }
                superResolution = parsedSuperResolution;
                if (SuperResolutionRequestParser.RealEsrganPathError(requestedSuperResolution) is { } pathError)
                {
                    return ApiErrors.BadRequest(pathError.Code, pathError.Message);
                }
            }

            await settings.SetQueueSettingsAsync(parsed, cancellationToken);
            if (superResolution is not null)
            {
                await settings.SetSuperResolutionOptionsAsync(superResolution, cancellationToken);
                await settings.SetRealEsrganPathsAsync(
                    request.SuperResolution!.ToRealEsrganPaths(await settings.GetRealEsrganPathsAsync(cancellationToken)), cancellationToken);
            }

            var queue = await settings.GetQueueSettingsAsync(cancellationToken);
            var superResolutionOptions = await settings.GetSuperResolutionOptionsAsync(cancellationToken);
            return Results.Ok(SettingsDto.From(queue, settings.RemoteWorkersAvailable, superResolutionOptions, await settings.GetRealEsrganPathsAsync(cancellationToken)));
        })
        .WithName("UpdateSettings");

        app.MapGet("/api/settings/appearance", async (SettingsStore settings, CancellationToken cancellationToken) =>
            Results.Ok(new AppearanceDto(BrandStyles.Current, await settings.GetColourSchemeAsync(cancellationToken))))
        .WithName("GetAppearance")
        .Produces<AppearanceDto>();

        app.MapPut("/api/settings/appearance", async (
            AppearanceDto request,
            SettingsStore settings,
            CancellationToken cancellationToken) =>
        {
            if (!BrandStyles.IsKnown(request.BrandStyle))
            {
                return ApiErrors.BadRequest("settings.brandStyle.invalid", "Unknown application icon.");
            }
            if (request.ColourScheme is not null && !ColourSchemes.IsKnown(request.ColourScheme))
            {
                return ApiErrors.BadRequest("settings.colourScheme.invalid", "Unknown colour scheme.");
            }

            await settings.SaveCurrentBrandAsync(cancellationToken);
            if (request.ColourScheme is not null)
            {
                await settings.SetColourSchemeAsync(request.ColourScheme, cancellationToken);
            }
            return Results.Ok(new AppearanceDto(BrandStyles.Current, await settings.GetColourSchemeAsync(cancellationToken)));
        })
        .WithName("UpdateAppearance")
        .Produces<AppearanceDto>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest);

        app.MapGet("/api/settings/cleanup", async (
            TimedCleanupService cleanup,
            CancellationToken cancellationToken) =>
        {
            var preview = await cleanup.PreviewExpiredAsync(cancellationToken);
            return Results.Ok(preview);
        })
        .WithName("PreviewTimedCleanup")
        .Produces<TimedCleanupPreview>();

        // Read-only. Dry-run holds back more than the Replace button, so the page that offers to
        // unlock it asks here what would then happen without anyone pressing anything further.
        app.MapGet("/api/settings/dry-run-unlock", async (
            TimedCleanupService cleanup,
            OptimisarrDbContext db,
            CancellationToken cancellationToken) =>
        {
            var preview = await cleanup.PreviewWithoutDryRunAsync(cancellationToken);
            var dedupeLibraries = (await db.Libraries.AsNoTracking()
                    .Where(library => library.Enabled && library.AutoDedupeEnabled)
                    .Select(library => library.MediaType)
                    .ToListAsync(cancellationToken))
                .Count(AutoDedupeSchedule.Supports);
            // The same jobs the dispatcher's reconcile pass would replace once dry-run is off.
            var jobsToReplace = await db.Jobs.AsNoTracking().CountAsync(
                job => job.Status == JobStatus.ReadyToReplace
                    && job.VerificationPassed == true
                    && !job.SuperResolutionApplied
                    && db.Libraries.Any(library => library.Id == job.LibraryId && library.AutoReplace && !library.MoveOnComplete),
                cancellationToken);
            return Results.Ok(new DryRunUnlockEffects(
                preview.RetentionDays,
                preview.QuarantinedOriginalCount,
                preview.QuarantinedOriginalBytes,
                preview.QuarantinedCopyCount,
                preview.QuarantinedCopyBytes,
                dedupeLibraries,
                jobsToReplace));
        })
        .WithName("PreviewDryRunUnlock")
        .Produces<DryRunUnlockEffects>();

        app.MapPost("/api/settings/cleanup", async (
            TimedCleanupPreview confirmedPreview,
            TimedCleanupService cleanup,
            CancellationToken cancellationToken) =>
        {
            // Refuse a stale confirmation instead of deleting a different set of files than the
            // operator reviewed. The client refreshes and asks for confirmation again.
            var attempt = await cleanup.RunConfirmedExpiredAsync(confirmedPreview, cancellationToken);
            return attempt.Result is null
                ? ApiErrors.Conflict(
                    "settings.cleanupPreviewChanged",
                    "Reclaimable files changed. Review the updated cleanup preview and confirm again.")
                : Results.Ok(attempt.Result);
        })
        .WithName("RunTimedCleanup")
        .Produces<TimedCleanupRunResult>()
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        // Settings backup contains configuration and provider credentials but never media,
        // job, replacement, quarantine, or rollback data. Treat the downloaded JSON as secret material.
        app.MapGet("/api/settings/export", async (
            ConfigPortabilityService portability,
            CancellationToken cancellationToken) =>
        {
            var snapshot = await portability.ExportAsync(cancellationToken);
            return Results.Ok(snapshot);
        })
        .WithName("ExportSettings");

        app.MapPost("/api/settings/import", async (
            ConfigSnapshot snapshot,
            ConfigPortabilityService portability,
            ActivityMonitor activity,
            LogHousekeeping logHousekeeping,
            LogSecrets logSecrets,
            CancellationToken cancellationToken) =>
        {
            var result = await portability.ImportAsync(snapshot, cancellationToken);
            // An import can change watchers, logging level/retention/folder, and stored credentials.
            activity.Invalidate();
            if (result.Applied)
            {
                await logHousekeeping.ApplySettingsAsync(CancellationToken.None);
                await logSecrets.ReloadAsync(CancellationToken.None);
            }
            return result.Applied
                ? Results.Ok(result)
                : ApiErrors.BadRequest("settings.import.invalid", "The config file is invalid.", details: result.Errors);
        })
        .WithName("ImportSettings");

        app.MapGet("/api/queue/status", async (
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var status = await dispatcher.GetDispatchStatusAsync(cancellationToken);
            return Results.Ok(QueueStatusDto.From(status));
        })
        .WithName("GetQueueDispatchStatus");

        // The operator's manual pause: stops new work from dispatching and suspends the running
        // encodes in place (no progress is lost). Persists until resumed, across restarts.
        app.MapPost("/api/queue/pause", async (
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            await dispatcher.PauseQueueAsync(cancellationToken);
            return Results.Ok(QueueStatusDto.From(await dispatcher.GetDispatchStatusAsync(cancellationToken)));
        })
        .WithName("PauseQueue")
        .Produces<QueueStatusDto>();

        app.MapPost("/api/queue/resume", async (
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var resumed = await dispatcher.ResumeQueueAsync(cancellationToken);
            return resumed.Resumed
                ? Results.Ok(QueueStatusDto.From(await dispatcher.GetDispatchStatusAsync(cancellationToken)))
                : ApiErrors.Conflict(
                    "queue.resumeFailed",
                    "One or more running encodes could not be resumed. Queue dispatch remains paused; retry Resume queue.",
                    new { count = resumed.FailedEncodeCount });
        })
        .WithName("ResumeQueue")
        .Produces<QueueStatusDto>()
        .Produces<ApiError>(StatusCodes.Status409Conflict);
    }
}

internal sealed record AppearanceDto(string BrandStyle, string? ColourScheme = null);
