using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.SignalR;
using Optimisarr.Api;
using Optimisarr.Api.Diagnostics;
using Optimisarr.Api.Endpoints;
using Optimisarr.Api.Library;
using Optimisarr.Api.Metrics;
using Optimisarr.Api.Queue;
using Optimisarr.Api.Realtime;
using Optimisarr.Api.Replacement;
using Optimisarr.Api.Workers;
using Optimisarr.Api.Security;
using Optimisarr.Api.Stats;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Domain;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Rules;
using Optimisarr.Core.Settings;
using Optimisarr.Core.Tools;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

internal static class MediaAndQueueEndpoints
{
    public static void MapMediaAndQueueEndpoints(this WebApplication app)
    {
        // The inventory list. Optional `libraryId`, `status` (a MediaFileStatus), and `search` (a
        // case-insensitive substring of the relative path) narrow the set; `page`/`pageSize` page it. The
        // body stays a MediaFileDto array (existing callers are unaffected); the pre-paging total is returned
        // in the X-Total-Count header. Filtering, counting, ordering, and paging all run in the database.
        app.MapGet("/api/media", async (
            int? libraryId,
            string? status,
            string? search,
            int? page,
            int? pageSize,
            HttpResponse response,
            OptimisarrDbContext db,
            CancellationToken cancellationToken) =>
        {
            MediaFileStatus? wantedStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<MediaFileStatus>(status, ignoreCase: true, out var parsed))
                {
                    return ApiErrors.BadRequest("media.status.invalid",
                        $"Unknown media status '{status}'. Valid values: {string.Join(", ", Enum.GetNames<MediaFileStatus>())}.",
                        new { value = status });
                }
                wantedStatus = parsed;
            }

            var result = await MediaQueries.QueryAsync(db, new MediaQuery
            {
                LibraryId = libraryId,
                Status = wantedStatus,
                Search = search,
                Page = page ?? 1,
                PageSize = pageSize ?? 0
            }, cancellationToken);

            response.Headers["X-Total-Count"] = result.Total.ToString();
            return Results.Ok(result.Items);
        })
        .WithName("ListMedia");

        app.MapPost("/api/media/{id:int}/enqueue", async (
            int id,
            JobEnqueueService enqueue,
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var result = await enqueue.EnqueueFileAsync(id, cancellationToken);
            switch (result.Outcome)
            {
                case FileEnqueueOutcome.NotFound:
                    return ApiErrors.NotFound("media.notFound", $"No media file with id {id}.", new { id });
                case FileEnqueueOutcome.Enqueued:
                    dispatcher.Wake();
                    return Results.Ok(new FileEnqueueDto(result.JobId!.Value, AlreadyQueued: false));
                case FileEnqueueOutcome.AlreadyActive:
                    return Results.Ok(new FileEnqueueDto(result.JobId!.Value, AlreadyQueued: true));
                default:
                    return ApiErrors.Conflict(result.Outcome switch
                    {
                        FileEnqueueOutcome.NeedsProbe => "media.enqueue.needsProbe",
                        FileEnqueueOutcome.Importing => "media.enqueue.importing",
                        _ => "media.enqueue.ineligible",
                    }, result.Reason!);
            }
        })
        .WithName("EnqueueMediaFile")
        .Produces<FileEnqueueDto>()
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        // What queueing this file would do, by its library's settings as they are now. Read-only:
        // the same verdict and resolver the queue uses, with nothing queued and no FFmpeg run.
        app.MapGet("/api/media/{id:int}/plan", async (
            int id,
            OptimisarrDbContext db,
            CandidateService candidates,
            SettingsStore settings,
            CancellationToken cancellationToken) =>
        {
            var file = await db.MediaFiles.AsNoTracking().Include(f => f.Library)
                .SingleOrDefaultAsync(f => f.Id == id, cancellationToken);
            if (file is null)
            {
                return ApiErrors.NotFound("media.notFound", $"No media file with id {id}.", new { id });
            }

            if (file.Status != MediaFileStatus.Probed)
            {
                return ApiErrors.Conflict("media.enqueue.needsProbe", "Probe this file before queueing it.");
            }

            var candidate = (await candidates.EvaluateAsync(file.LibraryId, cancellationToken))
                .FirstOrDefault(c => c.MediaFileId == id);
            var saved = LibraryRuleResolution.Resolve(file.Library);
            // The same two facts the dispatcher works out before it plans a job: whether this file
            // would be upscaled, which copies its audio, and whether its audio fits in MP4.
            var superResolution = await settings.GetSuperResolutionOptionsAsync(cancellationToken);
            var upscales = saved.TargetVideoCodec is not null && SuperResolutionRouting.Applies(
                superResolution.Enabled, file.Library?.SuperResolutionEnabled == true, file.MediaKind, replaceBound: true);
            var rules = QueueDispatcher.SuperResolutionRules(saved, upscales);
            var mp4IncompatibleAudio = file.MediaKind == MediaKind.Video
                && TranscodeSpecResolver.IsMp4Container(OutputContainer.For(rules.TargetContainer, file.Path))
                && AudioContainerCompatibility.ContainsMp4Incompatible(file.AudioCodecs);
            var plan = OptimisationPlanner.Plan(
                CandidateService.PropertiesOf(file),
                rules,
                file.Library?.QualityCrf ?? rules.DefaultCrf,
                mp4IncompatibleAudio,
                upscales);
            return Results.Ok(MediaPlanDto.From(file, candidate, plan));
        })
        .WithName("GetMediaPlan")
        .Produces<MediaPlanDto>()
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status409Conflict);

        app.MapPost("/api/media/{id:int}/probe", async (
            int id,
            LibraryInventoryService inventory,
            CancellationToken cancellationToken) =>
        {
            var file = await inventory.ProbeAsync(id, cancellationToken);
            if (file is null)
            {
                return ApiErrors.NotFound("media.notFound", $"No media file with id {id}.", new { id });
            }

            return Results.Ok(new MediaFileDto(
                file.Id,
                file.LibraryId,
                file.RelativePath,
                file.SizeBytes,
                file.Status.ToString(),
                file.MediaKind.ToString(),
                file.Container,
                file.VideoCodec,
                file.Width,
                file.Height,
                file.DurationSeconds,
                file.AudioCodecs,
                file.AudioLanguages,
                file.AudioTrackCount,
                file.SubtitleTrackCount,
                file.ProbedAt,
                file.ProbeError,
                file.OptimisedMarker,
                file.FieldOrder));
        })
        .WithName("ProbeMedia");

        // Phase 2: optimisation candidates derived from the probed inventory, with a
        // human-readable reason for every file (eligible or skipped). No FFmpeg runs here.
        app.MapGet("/api/candidates", async (
            int? libraryId,
            CandidateService candidates,
            CancellationToken cancellationToken) =>
        {
            var results = await candidates.EvaluateAsync(libraryId, cancellationToken);
            return Results.Ok(results);
        })
        .WithName("ListCandidates");

        // Per-library eligible/skipped tallies for the Libraries workspace, so the list can show each
        // library's candidate counts without fetching every probed file row.
        app.MapGet("/api/candidates/summary", async (
            CandidateService candidates,
            CancellationToken cancellationToken) =>
        {
            var summary = await candidates.SummariseAsync(cancellationToken);
            return Results.Ok(summary);
        })
        .WithName("CandidateSummary");

        // The Inventory view: discovered files paired with their rule verdict, filtered, counted, and paged
        // on the server. `show` is all/eligible/skipped/unprobed; `search` matches a path substring;
        // `interlaced=true` keeps only files whose field order says they are interlaced; `sort` is
        // name/size/verdict with an _asc/_desc suffix (blank keeps path order). The response carries the
        // page, the filtered total, and the per-filter tallies for the UI chips.
        app.MapGet("/api/inventory", async (
            int? libraryId,
            string? show,
            string? search,
            bool? interlaced,
            string? sort,
            int? page,
            int? pageSize,
            InventoryQueries inventory,
            CancellationToken cancellationToken) =>
        {
            var filter = InventoryFilter.All;
            if (!string.IsNullOrWhiteSpace(show) && !Enum.TryParse(show, ignoreCase: true, out filter))
            {
                return ApiErrors.BadRequest("inventory.filter.invalid",
                    $"Unknown inventory filter '{show}'. Valid values: {string.Join(", ", Enum.GetNames<InventoryFilter>())}.",
                    new { value = show });
            }
            if (!InventoryQueries.TryParseSort(sort, out var order))
            {
                return ApiErrors.BadRequest("inventory.sort.invalid",
                    $"Unknown inventory sort '{sort}'. Valid values: {string.Join(", ", InventoryQueries.SortValues.Keys)}.",
                    new { value = sort });
            }

            return Results.Ok(await inventory.QueryAsync(
                libraryId, filter, search, page ?? 1, pageSize ?? 0, order, interlaced ?? false, cancellationToken));
        })
        .WithName("GetInventory");

        // One inventory row, for the file's own page: it can be opened from a link when the list that
        // holds it is on another page or filtered differently.
        app.MapGet("/api/inventory/{id:int}", async (int id, InventoryQueries inventory, CancellationToken cancellationToken) =>
            await inventory.FindAsync(id, cancellationToken) is { } row
                ? Results.Ok(row)
                : ApiErrors.NotFound("media.notFound", $"No media file with id {id}.", new { id }))
        .WithName("GetInventoryFile")
        .Produces<InventoryRow>()
        .Produces<ApiError>(StatusCodes.Status404NotFound);

        // Phase 3: enqueue a library's eligible candidates as transcode jobs.
        app.MapPost("/api/libraries/{id:int}/enqueue", async (
            int id,
            OptimisarrDbContext db,
            JobEnqueueService enqueue,
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            var library = await db.Libraries.FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
            if (library is null)
            {
                return ApiErrors.NotFound("library.notFound", $"No library with id {id}.", new { id });
            }

            var result = await enqueue.EnqueueEligibleAsync(library, cancellationToken);
            if (result.Enqueued > 0)
            {
                dispatcher.Wake();
            }
            return Results.Ok(result);
        })
        .WithName("EnqueueLibrary");

        // Phase 11: settings preview. Queue a throwaway transcode of one file with its library's
        // resolved settings so the operator can compare original vs encoded before committing.
        app.MapPost("/api/media/{id:int}/preview", async (
            int id,
            PreviewService preview,
            CancellationToken cancellationToken) =>
        {
            var jobId = await preview.CreateAsync(id, cancellationToken);
            return jobId is null
                ? ApiErrors.NotFound("media.previewUnavailable", $"No media file with id {id} (or it has no library).", new { id })
                : Results.Ok(new { jobId });
        })
        .Produces<ApiError>(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status200OK)
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .WithName("CreatePreview");

        app.MapGet("/api/preview/{jobId:int}", async (
            int jobId,
            PreviewService preview,
            CancellationToken cancellationToken) =>
        {
            var comparison = await preview.GetAsync(jobId, cancellationToken);
            return comparison is null ? Results.NotFound() : Results.Ok(comparison);
        })
        .WithName("GetPreview");

        app.MapDelete("/api/preview/{jobId:int}", async (
            int jobId,
            PreviewService preview,
            CancellationToken cancellationToken) =>
        {
            var deleted = await preview.DeleteAsync(jobId, cancellationToken);
            return deleted ? Results.NoContent() : Results.NotFound();
        })
        .Produces<ApiError>(StatusCodes.Status409Conflict)
        .Produces(StatusCodes.Status204NoContent)
        .Produces(StatusCodes.Status404NotFound)
        .WithName("DeletePreview");

        // Streams the original media file for side-by-side comparison (range-enabled so the browser
        // can seek video/audio). Paths come from the database, never from the request.
        app.MapGet("/api/media/{id:int}/content", async (
            int id,
            OptimisarrDbContext db,
            CancellationToken cancellationToken) =>
        {
            var source = await db.MediaFiles.AsNoTracking()
                .Where(file => file.Id == id)
                .Select(file => new { file.Path, LibraryRoot = file.Library == null ? null : file.Library.Path })
                .FirstOrDefaultAsync(cancellationToken);
            return source is null ? Results.NotFound() : FileServing.ServeLibraryFile(source.Path, source.LibraryRoot);
        })
        .WithName("GetMediaContent");

        // Streams a preview job's encoded output for the comparison view.
        app.MapGet("/api/preview/{jobId:int}/content", async (
            int jobId,
            OptimisarrDbContext db,
            CancellationToken cancellationToken) =>
        {
            var path = await db.Jobs
                .Where(job => job.Id == jobId && job.Type == JobType.Preview)
                .Select(job => job.WorkOutputPath)
                .FirstOrDefaultAsync(cancellationToken);
            return FileServing.ServeFile(path);
        })
        .WithName("GetPreviewContent");

        // Streams an output that can be compared against its original: a verified output waiting
        // to replace, a verified output saved elsewhere into a target folder, or a failed output
        // whose only fault is a picture-quality score under target. Anything else has nothing to compare.
        app.MapGet("/api/jobs/{id:int}/output/content", async (
            int id,
            OptimisarrDbContext db,
            CancellationToken cancellationToken) =>
        {
            var job = await db.Jobs.AsNoTracking().Include(row => row.MediaFile).ThenInclude(file => file!.Library)
                .FirstOrDefaultAsync(row => row.Id == id && row.Type == JobType.Normal, cancellationToken);
            var comparable = job switch
            {
                { Status: JobStatus.ReadyToReplace, VerificationPassed: true } => true,
                { Status: JobStatus.Completed, VerificationPassed: true, WorkOutputPath: { Length: > 0 } outputPath,
                    MediaFile.Library: { MoveOnComplete: true, TargetFolder: { Length: > 0 } targetFolder } }
                    => LibraryPathSafety.IsSafeFile(outputPath, targetFolder),
                { Status: JobStatus.Failed, MediaFile: { } media } => BelowTargetEligibility.Decide(
                    job, media.MediaKind, media.Library?.MoveOnComplete == true, dryRun: false).Eligible,
                _ => false
            };
            return FileServing.ServeFile(comparable ? job!.WorkOutputPath : null);
        })
        .WithName("GetJobOutputContent");

        app.MapGet("/api/preview/{jobId:int}/reference", async (
            int jobId, PreviewService preview, CancellationToken cancellationToken) =>
            FileServing.ServeFile(await preview.ReferencePathAsync(jobId, cancellationToken)))
        .WithName("GetPreviewReference");

        // The queue feed and the diagnostics list. All query params are optional: status, libraryId, and
        // category (a FailureCategory) narrow the set; since/until (ISO-8601) bound a job's finished/enqueued
        // time; page/pageSize page the result. The body stays a JobDto array (so existing callers are
        // unaffected); the pre-paging total is returned in the X-Total-Count header. Waiting,
        // finished and cancelled jobs come without their large text fields unless full=true; a row's
        // details read them from GET /api/jobs/{id}.
        app.MapGet("/api/jobs", async (
            string? status,
            bool? live,
            int? libraryId,
            string? category,
            DateTimeOffset? since,
            DateTimeOffset? until,
            int? page,
            int? pageSize,
            bool? full,
            HttpResponse response,
            OptimisarrDbContext db,
            SettingsStore settingsStore,
            RemoteWorkersFeature remoteWorkers,
            ReplacementCoordinator replacementCoordinator,
            QueueDispatcher dispatcher,
            TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            JobStatus? wantedStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!Enum.TryParse<JobStatus>(status, ignoreCase: true, out var parsed))
                {
                    return ApiErrors.BadRequest("job.status.invalid",
                        $"Unknown job status '{status}'. Valid values: {string.Join(", ", Enum.GetNames<JobStatus>())}.",
                        new { value = status });
                }
                wantedStatus = parsed;
            }

            FailureCategory? wantedCategory = null;
            if (!string.IsNullOrWhiteSpace(category))
            {
                if (!Enum.TryParse<FailureCategory>(category, ignoreCase: true, out var parsed))
                {
                    return ApiErrors.BadRequest("job.failureCategory.invalid",
                        $"Unknown failure category '{category}'. Valid values: {string.Join(", ", Enum.GetNames<FailureCategory>())}.",
                        new { value = category });
                }
                wantedCategory = parsed;
            }

            var queueSettings = await settingsStore.GetQueueSettingsAsync(cancellationToken);
            var availability = await WorkerAvailability.ResolveAsync(
                db, queueSettings.RemoteWorkersEnabled, remoteWorkers, DateTimeOffset.UtcNow, cancellationToken);
            var result = await JobQueries.QueryAsync(db, new JobQuery
            {
                Status = wantedStatus,
                Live = live ?? false,
                LibraryId = libraryId,
                Category = wantedCategory,
                Since = since,
                Until = until,
                Page = page ?? 1,
                PageSize = pageSize ?? 0,
                Light = full != true
            }, cancellationToken, availability, clock);

            response.Headers["X-Total-Count"] = result.Total.ToString();
            return Results.Ok(result.Items.Select(job => job with
            {
                Finalizing = replacementCoordinator.IsActive(job.Id),
                WaitingForResources = job.Status == nameof(JobStatus.Queued) && dispatcher.IsLocallyHeldForCapacity(job.Id, job.ExecutionAttempt)
            }));
        })
        .WithName("ListJobs")
        .Produces<IReadOnlyList<JobDto>>();

        // One job with every field, for the details the queue opens on a row.
        app.MapGet("/api/jobs/{id:int}", async (
            int id,
            OptimisarrDbContext db,
            SettingsStore settingsStore,
            RemoteWorkersFeature remoteWorkers,
            ReplacementCoordinator replacementCoordinator,
            QueueDispatcher dispatcher,
            TimeProvider clock,
            CancellationToken cancellationToken) =>
        {
            var queueSettings = await settingsStore.GetQueueSettingsAsync(cancellationToken);
            var availability = await WorkerAvailability.ResolveAsync(
                db, queueSettings.RemoteWorkersEnabled, remoteWorkers, DateTimeOffset.UtcNow, cancellationToken);
            var result = await JobQueries.QueryAsync(db, new JobQuery { Id = id }, cancellationToken, availability, clock);
            return result.Items.FirstOrDefault() is { } job
                ? Results.Ok(job with
                {
                    Finalizing = replacementCoordinator.IsActive(job.Id),
                    WaitingForResources = job.Status == nameof(JobStatus.Queued) && dispatcher.IsLocallyHeldForCapacity(job.Id, job.ExecutionAttempt)
                })
                : ApiErrors.NotFound("job.notFound", $"No job with id {id}.", new { id });
        })
        .WithName("GetJob")
        .Produces<JobDto>()
        .Produces<ApiError>(StatusCodes.Status404NotFound);

        // Diagnostics: failed jobs grouped by classified reason (size-saving, container incompatibility,
        // replacement collision, …) with counts and recent samples, so "why are jobs failing?" is answerable
        // from the API without reading container logs. Optionally scoped to one library.
        app.MapGet("/api/jobs/failures", async (int? libraryId, OptimisarrDbContext db, CancellationToken cancellationToken) =>
            Results.Ok(await JobQueries.SummariseFailuresAsync(db, cancellationToken, libraryId)))
        .WithName("JobFailureSummary")
        .Produces<IReadOnlyList<FailureGroupDto>>();

        // Backdrop artwork for a job's title, proxied from the first connected media server. 404 when
        // there's no server, no match, or the file isn't film/TV — the hero just shows no background then.
        app.MapGet("/api/jobs/{id:int}/artwork", async (
            int id,
            ArtworkService artwork,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            var result = await artwork.GetBackdropAsync(id, cancellationToken);
            if (result is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.File(result.Value.Bytes, result.Value.ContentType);
        })
        .WithName("JobArtwork");

        // Thumbnail for a media file, by kind: a poster (Radarr/Sonarr first, then a media server) for video,
        // the embedded cover art for audio, and a down-scaled still for an image. Bytes are produced/proxied
        // by the backend so no server token reaches the browser. 404 when nothing is available — the UI then
        // shows its plain placeholder.
        app.MapGet("/api/media/{id:int}/thumbnail", async (
            int id,
            ArtworkService artwork,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            var result = await artwork.GetThumbnailAsync(id, cancellationToken);
            if (result is null)
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "public, max-age=86400";
            return Results.File(result.Value.Bytes, result.Value.ContentType);
        })
        .WithName("MediaThumbnail");

        // A still from one tenth of a film (step 0 to 9), shown behind the job working on it. 404 for
        // anything else, and the UI then uses the poster.
        app.MapGet("/api/media/{id:int}/frames/{step:int}", async (
            int id,
            int step,
            ArtworkService artwork,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            var frame = await artwork.GetFrameAsync(id, step, cancellationToken);
            if (frame is null)
            {
                return Results.NotFound();
            }

            var etag = $"\"{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(frame.Value.Bytes).AsSpan(0, 8))}\"";
            context.Response.Headers.ETag = etag;
            context.Response.Headers.CacheControl = "private, max-age=300";
            if (string.Equals(context.Request.Headers.IfNoneMatch.ToString(), etag, StringComparison.Ordinal))
            {
                return Results.StatusCode(StatusCodes.Status304NotModified);
            }
            return Results.File(frame.Value.Bytes, frame.Value.ContentType);
        })
        .WithName("MediaFrame");

        app.MapGet("/api/playback/{key}/artwork", async (
            string key, ArtworkService artwork, ActivityMonitor activityMonitor,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            var result = await artwork.GetPlaybackAsync(key, activityMonitor, cancellationToken);
            if (result is null)
            {
                context.Response.Headers.CacheControl = "private, no-store";
                return Results.NotFound();
            }

            // The key is a SHA-256 of watcher + artwork path, so a short private cache avoids
            // re-fetching the same still on every status poll without ever serving stale art.
            context.Response.Headers.CacheControl = "private, max-age=60";
            return Results.File(result.Value.Bytes, result.Value.ContentType);
        })
        .WithName("PlaybackArtwork");

        // Remove finished jobs (completed, failed, cancelled) to declutter the queue. A job whose
        // original is still in quarantine is the live rollback path and is kept; clearing it would
        // destroy a recorded rollback, which the safety standard forbids. Re-optimisation of the
        // cleared files is still prevented by the embedded optimisation marker, so losing the
        // history rows is safe.
        app.MapPost("/api/jobs/clear", async (
            string? scope,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            // scope: "finished" = completed only; "errored" = failed/cancelled; anything else (or
            // omitted) = every terminal job. The IsClearable safety check below still protects jobs
            // that hold a live rollback regardless of scope.
            var statuses = (scope?.Trim().ToLowerInvariant()) switch
            {
                "finished" => new[] { JobStatus.Completed },
                "errored" => new[] { JobStatus.Failed, JobStatus.Cancelled },
                _ => new[] { JobStatus.Completed, JobStatus.Failed, JobStatus.Cancelled },
            };

            var terminalIds = await db.Jobs.AsNoTracking()
                .Where(j => statuses.Contains(j.Status)
                    && (j.Type == JobType.Normal || j.Status == JobStatus.Failed))
                .Select(j => j.Id).ToListAsync(cancellationToken);
            var cleared = 0;
            // Reserve the SQLite writer before rechecking each small batch. A recovery record
            // cannot appear between this check and deletion, and the full history is never locked.
            foreach (var batch in terminalIds.Chunk(64))
            {
                await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
                db.ChangeTracker.Clear();
                var protectedIds = (await db.Replacements.AsNoTracking()
                    .Where(r => batch.Contains(r.JobId) && JobClearing.LiveReplacementStatuses.Contains(r.Status))
                    .Select(r => r.JobId).ToListAsync(cancellationToken)).ToHashSet();
                var terminal = await db.Jobs
                    .Where(j => batch.Contains(j.Id) && statuses.Contains(j.Status)
                        && (j.Type == JobType.Normal || j.Status == JobStatus.Failed))
                    .ToListAsync(cancellationToken);
                var clearable = new List<Job>();
                foreach (var job in terminal)
                {
                    if (JobClearing.IsClearable(job, protectedIds)
                        && await dispatcher.TryDiscardWorkOutputAsync(db, job, cancellationToken)) clearable.Add(job);
                }
                var ids = clearable.Select(j => j.Id).ToArray();
                var spent = await db.Replacements.Where(r => ids.Contains(r.JobId)
                    && (r.Status == ReplacementStatus.RolledBack || r.Status == ReplacementStatus.Purged))
                    .ToListAsync(cancellationToken);
                db.Replacements.RemoveRange(spent);
                db.Jobs.RemoveRange(clearable);
                await db.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                cleared += clearable.Count;
            }
            return Results.Ok(new { cleared });
        })
        .WithName("ClearJobs");

        // Reset the pending queue (e.g. after a rules change): cancel anything in flight, then remove all
        // queued and ready-to-replace jobs and discard their /work outputs. No original is touched — see
        // QueueDispatcher.ClearPendingQueueAsync.
        app.MapPost("/api/jobs/clear-pending", async (QueueDispatcher dispatcher, CancellationToken cancellationToken) =>
        {
            var cleared = await dispatcher.ClearPendingQueueAsync(cancellationToken);
            return Results.Ok(new { cleared });
        })
        .WithName("ClearPendingJobs");

        app.MapPost("/api/jobs/{id:int}/cancel", async (
            int id,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var job = await db.Jobs.FirstOrDefaultAsync(
                j => j.Id == id && j.Type == JobType.Normal,
                cancellationToken);
            if (job is null)
            {
                return ApiErrors.NotFound("job.notFound", $"No job with id {id}.", new { id });
            }

            if (!JobEnqueueService.ActiveStatuses.Contains(job.Status))
            {
                return ApiErrors.BadRequest("job.cancel.invalidState", $"Job {id} is already {job.Status} and cannot be cancelled.", new { id, status = job.Status.ToString() });
            }

            job.Status = JobStatus.Cancelled;
            job.FinishedAt = DateTimeOffset.UtcNow;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            var leases = await db.JobLeases.Where(lease => lease.JobId == id && lease.State == LeaseState.Held)
                .ToListAsync(cancellationToken);
            foreach (var lease in leases)
            {
                lease.State = LeaseState.Released;
                lease.EndedAt = job.FinishedAt;
            }
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            // Stop the running ffmpeg, if this job is in flight.
            dispatcher.RequestCancel(job.Id);

            return Results.Ok(new { id = job.Id, status = job.Status.ToString() });
        })
        .WithName("CancelJob");

        // Operator approval permits a full encode despite the sample-size forecast. The
        // adaptive search is repeated on the worker that actually receives the queued job;
        // its selected quality is encoder-specific. Final size and quality gates remain active.
        app.MapPost("/api/jobs/{id:int}/approve-size-preflight", async (
            int id,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            IHubContext<JobsHub> hub,
            CancellationToken cancellationToken) =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var job = await db.Jobs.FirstOrDefaultAsync(
                j => j.Id == id && j.Type == JobType.Normal,
                cancellationToken);
            if (job is null)
            {
                return ApiErrors.NotFound("job.notFound", $"No job with id {id}.", new { id });
            }

            if (job.Status != JobStatus.AwaitingSizeReview)
            {
                return ApiErrors.BadRequest("job.sizePreflight.invalidState",
                    $"Job {id} is {job.Status} and is not awaiting size review.",
                    new { id, status = job.Status.ToString() });
            }

            job.BypassSizePreflight = true;
            job.ClearAdaptiveVideoQuality();
            job.AdaptiveAudioBitrateKbps = null;
            job.AdaptiveImageQuality = null;
            job.PerceptualSearchJson = null;
            job.SoundtrackSearchJson = null;
            job.VmafModel = null;
            job.ErrorMessage = null;
            job.Progress = 0;
            job.Status = JobStatus.Queued;
            job.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            dispatcher.Wake();
            await hub.Clients.All.SendAsync("jobsChanged", cancellationToken);
            return Results.Ok(new { id = job.Id, status = job.Status.ToString() });
        })
        .WithName("ApproveSizePreflight");

        // Removes a cancelled or failed job so an operator can reset it and enqueue it again.
        // Completed replacements are deliberately excluded: their job record protects rollback state.
        app.MapDelete("/api/jobs/{id:int}", async (
            int id,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken) =>
        {
            // The rules live in JobOperations so the batch endpoint applies exactly the same
            // checks; this endpoint only translates the outcome into an HTTP status.
            var outcome = await JobOperations.RemoveAsync(db, dispatcher, id, cancelActive: false, cancellationToken);
            if (outcome.Succeeded) return Results.NoContent();
            return outcome.Failure switch
            {
                JobOperationFailure.NotFound => ApiErrors.NotFound("job.notFound", outcome.Message, outcome.Args ?? new { id }),
                JobOperationFailure.RecoveryPending => ApiErrors.Conflict("job.recoveryPending", outcome.Message),
                JobOperationFailure.WorkCleanupFailed => ApiErrors.Conflict("job.workCleanupFailed", outcome.Message),
                _ => ApiErrors.BadRequest("job.remove.active", outcome.Message),
            };
        })
        .WithName("RemoveResettableJob");

        // Re-queue a failed or cancelled job so the user can deliberately try a file again
        // (e.g. after fixing an encoder setting). The history guard otherwise holds failed
        // files back, so this is the explicit way to retry one.
        app.MapPost("/api/jobs/{id:int}/retry", async (
            int id,
            OptimisarrDbContext db,
            QueueDispatcher dispatcher,
            CancellationToken cancellationToken,
            bool higherQuality = false) =>
        {
            var outcome = await JobOperations.RetryAsync(db, dispatcher, id, higherQuality, cancellationToken);
            if (outcome.Succeeded) return Results.Ok(new { id, status = JobStatus.Queued.ToString() });
            if (outcome.Failure == JobOperationFailure.Reserved) throw new DedupeReservationConflictException();
            return outcome.Failure switch
            {
                JobOperationFailure.NotFound => ApiErrors.NotFound("job.notFound", outcome.Message, outcome.Args ?? new { id }),
                JobOperationFailure.InvalidState => ApiErrors.BadRequest("job.retry.invalidState", outcome.Message, outcome.Args ?? new { id }),
                JobOperationFailure.Excluded => ApiErrors.Conflict("job.retry.excluded", outcome.Message),
                JobOperationFailure.AlreadyActive => ApiErrors.Conflict("job.retry.alreadyActive", outcome.Message),
                JobOperationFailure.RecoveryPending => ApiErrors.Conflict("job.recoveryPending", outcome.Message),
                _ => ApiErrors.Conflict("job.workCleanupFailed", outcome.Message),
            };
        })
        .WithName("RetryJob");

        // --- Exclusions: files the operator never wants optimised. Durable and path-keyed, so they
        // survive clearing the queue and re-scanning — unlike the soft "previously failed" skip. ---

        app.MapExclusionEndpoints();

        app.MapPost("/api/jobs/replace-ready", async (
            ReplacementService replacement,
            IHubContext<JobsHub> hub,
            IHostApplicationLifetime lifetime) =>
        {
            // Large-file hashing and cross-filesystem staging can exceed reverse-proxy timeouts.
            // Bind the replacement lifecycle to host shutdown rather than HTTP RequestAborted,
            // and broadcast jobsChanged so clients that timed out still see the completed state.
            var result = await replacement.ReplaceReadyAsync(lifetime.ApplicationStopping);
            await hub.Clients.All.SendAsync("jobsChanged", CancellationToken.None);
            return Results.Ok(result);
        })
        .WithName("ReplaceReadyJobs")
        .Produces<BulkReplacementResult>(StatusCodes.Status200OK);

        // Phase 5: safe replacement. A verified ReadyToReplace job can replace its
        // original — the original is quarantined first and the move is recorded so it can
        // always be rolled back.
        app.MapPost("/api/jobs/{id:int}/replace", async (
            int id,
            ReplacementService replacement,
            IHubContext<JobsHub> hub,
            IHostApplicationLifetime lifetime) =>
        {
            var result = await replacement.ReplaceAsync(id, lifetime.ApplicationStopping);
            await hub.Clients.All.SendAsync("jobsChanged", CancellationToken.None);
            return ReplacementResults.ToHttp(result);
        })
        .WithName("ReplaceFromJob");

        // The one exception to "every check must pass": a person accepts a failed output whose only
        // fault is a picture-quality score under target. The original is quarantined as for Replace.
        app.MapPost("/api/jobs/{id:int}/accept-below-target", async (
            int id,
            AcceptBelowTargetRequest request,
            ReplacementService replacement,
            IHubContext<JobsHub> hub,
            IHostApplicationLifetime lifetime) =>
        {
            var result = await replacement.AcceptBelowTargetAsync(id, request.ExecutionAttempt, lifetime.ApplicationStopping);
            await hub.Clients.All.SendAsync("jobsChanged", CancellationToken.None);
            return ReplacementResults.ToHttp(result);
        })
        .WithName("AcceptJobBelowTarget");
    }
}

/// <summary>The attempt the person looked at, so a job retried since is not accepted on stale evidence.</summary>
internal sealed record AcceptBelowTargetRequest(int ExecutionAttempt);

internal sealed record FileEnqueueDto(int JobId, bool AlreadyQueued);

/// <summary>
/// What optimising one file would do, with the verdict the queue would give it. Enumerations are
/// sent by name, as everywhere else in the API.
/// </summary>
internal sealed record MediaPlanDto(
    int MediaFileId,
    int? LibraryId,
    bool Eligible,
    string Reason,
    string Kind,
    string Action,
    MediaPlanSourceDto Source,
    MediaPlanPictureDto? Picture,
    PlannedSound? Sound,
    IReadOnlyList<PlannedTrack>? AudioTracks,
    IReadOnlyList<PlannedTrack>? SubtitleTracks,
    PlannedFile File,
    MediaPlanImageDto? Image,
    int? RetryJobId,
    PlannedTrackSaving? TrackSaving)
{
    public static MediaPlanDto From(MediaFile file, Candidate? candidate, OptimisationPlan plan) => new(
        file.Id,
        file.LibraryId,
        candidate?.Eligible ?? false,
        candidate?.Reason ?? "This file can't be optimised.",
        plan.Kind.ToString(),
        plan.Action,
        new MediaPlanSourceDto(
            file.RelativePath, file.SizeBytes, file.Container, file.VideoCodec, file.Width, file.Height,
            file.DurationSeconds, file.IsHdr, file.IsDolbyVision, VideoFieldOrder.IsInterlaced(file.FieldOrder),
            file.AudioCodecs, file.MaxAudioChannels, file.AudioTrackCount, file.SubtitleTrackCount),
        plan.Picture is { } picture
            ? new MediaPlanPictureDto(
                picture.Codec, picture.Crf, picture.Width, picture.Height, picture.ShrinkToHeight, picture.FrameRateCap,
                picture.TonemapToSdr, picture.Deinterlace, picture.CropBlackBars, picture.NoiseReduction.ToString(), picture.Upscales,
                picture.KeyframeIntervalSeconds)
            : null,
        plan.Sound,
        plan.AudioTracks,
        plan.SubtitleTracks,
        plan.File,
        plan.Image is { } image
            ? new MediaPlanImageDto(image.Format, image.Quality, image.ResizeMode.ToString(), image.ResizeValue, image.RecompressesLossy)
            : null,
        candidate?.RetryJobId,
        plan.TrackSaving);
}

/// <summary>The file as it is now: the "before" side of the plan, from what the last probe recorded.</summary>
internal sealed record MediaPlanSourceDto(
    string RelativePath,
    long SizeBytes,
    string? Container,
    string? VideoCodec,
    int? Width,
    int? Height,
    double? DurationSeconds,
    bool IsHdr,
    bool IsDolbyVision,
    bool Interlaced,
    string? AudioCodecs,
    int MaxAudioChannels,
    int? AudioTrackCount,
    int? SubtitleTrackCount);

internal sealed record MediaPlanPictureDto(
    string Codec,
    int? Crf,
    int? Width,
    int? Height,
    int? ShrinkToHeight,
    int? FrameRateCap,
    bool TonemapToSdr,
    bool Deinterlace,
    bool CropBlackBars,
    string NoiseReduction,
    bool Upscales,
    int? KeyframeIntervalSeconds);

/// <summary>Enums are sent as their names, as the rest of the API sends them.</summary>
internal sealed record MediaPlanImageDto(string Format, int Quality, string ResizeMode, int ResizeValue, bool RecompressesLossy);
