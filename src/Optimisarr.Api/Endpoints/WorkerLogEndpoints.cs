using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Optimisarr.Api.Library;
using Optimisarr.Api.Logging;
using Optimisarr.Api.Workers;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Endpoints;

/// <param name="Sequence">Counts up from 1 within a claim. A number the server already has is ignored.</param>
/// <param name="Time">By the worker's own clock.</param>
/// <param name="Level">info, warning or error.</param>
/// <param name="Kind">step, result, command or output.</param>
/// <param name="Values">Only <c>tool</c> and <c>run</c> are kept; they tie a command to its output.</param>
internal sealed record WorkerLogLine(long Sequence, DateTimeOffset Time, string? Level, string? Kind, string? Code, string? Text,
    IReadOnlyDictionary<string, string>? Values = null);

/// <param name="SentAt">The worker's clock as it sends, so the times can be corrected when that clock is wrong.</param>
/// <param name="SessionId">Identifies one worker run for device logs so sequence numbers restart cleanly after reboot.</param>
internal sealed record WorkerLogBatch(DateTimeOffset SentAt, IReadOnlyList<WorkerLogLine>? Lines, string? SessionId = null);

/// <param name="Acknowledged">Every line up to this number is safely stored, so the worker can delete its copy.</param>
internal sealed record WorkerLogReceipt(long Acknowledged);

internal static class WorkerLogEndpoints
{
    private const int MostLines = 500;
    private const int LargestRequest = 256 * 1024;
    private const int LongestCode = 64;
    private const int LongestValue = 128;

    /// <summary>How long after its claim ends a worker that lost its connection may still catch up.</summary>
    private static readonly TimeSpan OpenAfterLeaseEnds = TimeSpan.FromHours(24);

    /// <summary>Anything less is the time the request took to arrive.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan StoreWait = TimeSpan.FromSeconds(10);

    public static void MapWorkerLogEndpoints(this WebApplication app)
    {
        app.MapPost("/api/workers/leases/{leaseId:guid}/log", async (Guid leaseId, WorkerLogBatch batch, HttpRequest http,
            SettingsStore settings, OptimisarrDbContext db, JobLogStore store, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (await WorkerGate.RefusedAsync(settings, cancellationToken) is { } refused) return refused;
            // Renewals already say this worker is here; a log line need not write to the database as well.
            if (await WorkerAuth.ResolveAsync(http, db, cancellationToken, recordSeen: false) is not { } worker) return WorkerGate.Unauthenticated();

            var lease = await db.JobLeases.AsNoTracking().Where(item => item.Id == leaseId)
                .Select(item => new { item.JobId, item.WorkerId, item.ExecutionAttempt, item.State, item.AcquiredAt, item.ExpiresAt, item.EndedAt, item.Job!.EnqueuedAt })
                .FirstOrDefaultAsync(cancellationToken);
            if (lease is null) return ApiErrors.NotFound("worker.lease.notFound", $"No lease with id {leaseId}.");
            if (lease.WorkerId != worker.Id)
                return Results.Json(new ApiError("worker.lease.notHolder", "That lease belongs to another worker."), statusCode: StatusCodes.Status403Forbidden);

            var now = clock.GetUtcNow();
            if (lease.State != LeaseState.Held && now - (lease.EndedAt ?? lease.ExpiresAt) > OpenAfterLeaseEnds)
                return Results.Json(new ApiError("worker.log.closed", "That lease ended too long ago to add to its log."), statusCode: StatusCodes.Status410Gone);

            if (batch.Lines is not { Count: > 0 and <= MostLines } lines)
                return ApiErrors.BadRequest("worker.log.invalid", $"Send 1 to {MostLines} lines at a time.");

            var clockIsRight = (now - batch.SentAt).Duration() <= ClockTolerance;
            var credential = new LogSecretFilter([WorkerAuth.BearerCredential(http)]);
            var entries = new List<JobLogEntry>(lines.Count);
            foreach (var line in lines)
            {
                if (line is not { Text: { } text } || line.Sequence <= (entries.LastOrDefault()?.Sequence ?? 0)
                    || !Named<JobLogLevel>(line.Level, out var level) || !Named<JobLogKind>(line.Kind, out var kind))
                    return ApiErrors.BadRequest("worker.log.invalid", "Each line needs a higher number than the one before it, a known level and kind, and its text.");
                // How long ago it happened is right even when the worker's clock is not. Nothing can
                // have happened before the claim, or after now.
                var age = (clockIsRight ? now : batch.SentAt) - line.Time;
                var time = age < TimeSpan.Zero ? now : age > now - lease.AcquiredAt ? lease.AcquiredAt : now - age;
                entries.Add(new(time, lease.ExecutionAttempt, worker.Name,
                    level, kind, Code(line.Code), credential.Clean(text), Values(line.Values), leaseId.ToString("N"), line.Sequence));
            }

            return await store.AppendFromWorkerAsync(lease.JobId, lease.EnqueuedAt, entries, StoreWait)
                ? Results.Ok(new WorkerLogReceipt(entries[^1].Sequence!.Value))
                : Results.Json(new ApiError("worker.log.unavailable", "The log cannot be written to at the moment. Send these lines again later."),
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        })
        .WithName("AppendWorkerLog")
        .WithMetadata(new RequestSizeLimitAttribute(LargestRequest))
        .Produces<WorkerLogReceipt>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status403Forbidden)
        .Produces<ApiError>(StatusCodes.Status404NotFound)
        .Produces<ApiError>(StatusCodes.Status410Gone)
        .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable);

        // Operational/daemon logs from a paired worker, mirroring the server's own log so every
        // device's startup, pairing, capability and runtime events can be inspected in one place.
        app.MapPost("/api/workers/log", async (WorkerLogBatch batch, HttpRequest http,
            SettingsStore settings, OptimisarrDbContext db, JobLogStore store, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (await WorkerGate.RefusedAsync(settings, cancellationToken) is { } refused) return refused;
            if (await WorkerAuth.ResolveAsync(http, db, cancellationToken, recordSeen: false) is not { } worker) return WorkerGate.Unauthenticated();

            if (batch.Lines is not { Count: > 0 and <= MostLines } lines)
                return ApiErrors.BadRequest("worker.log.invalid", $"Send 1 to {MostLines} lines at a time.");

            var now = clock.GetUtcNow();
            var clockIsRight = (now - batch.SentAt).Duration() <= ClockTolerance;
            var credential = new LogSecretFilter([WorkerAuth.BearerCredential(http)]);
            var session = Session(batch.SessionId);
            var maxAge = TimeSpan.FromDays(7);
            var entries = new List<JobLogEntry>(lines.Count);
            foreach (var line in lines)
            {
                if (line is not { Text: { } text } || line.Sequence <= (entries.LastOrDefault()?.Sequence ?? 0)
                    || !Named<JobLogLevel>(line.Level, out var level) || !Named<JobLogKind>(line.Kind, out var kind))
                    return ApiErrors.BadRequest("worker.log.invalid", "Each line needs a higher number than the one before it, a known level and kind, and its text.");
                var age = (clockIsRight ? now : batch.SentAt) - line.Time;
                var time = age < TimeSpan.Zero ? now : age > maxAge ? now - maxAge : now - age;
                var source = Category(line.Values?.GetValueOrDefault("category")) ?? worker.Name;
                entries.Add(new(time, 0, source, level, kind, Code(line.Code), credential.Clean(text), Values(line.Values), session, line.Sequence));
            }

            return await store.AppendWorkerDeviceLogsAsync(worker.Id, entries, StoreWait)
                ? Results.Ok(new WorkerLogReceipt(entries[^1].Sequence!.Value))
                : Results.Json(new ApiError("worker.log.unavailable", "The log cannot be written to at the moment. Send these lines again later."),
                    statusCode: StatusCodes.Status503ServiceUnavailable);
        })
        .WithName("AppendWorkerDeviceLog")
        .WithMetadata(new RequestSizeLimitAttribute(LargestRequest))
        .Produces<WorkerLogReceipt>()
        .Produces<ApiError>(StatusCodes.Status400BadRequest)
        .Produces<ApiError>(StatusCodes.Status401Unauthorized)
        .Produces<ApiError>(StatusCodes.Status503ServiceUnavailable);
    }

    private static bool Named<T>(string? name, out T value) where T : struct, Enum =>
        Enum.TryParse(name, ignoreCase: true, out value) && Enum.IsDefined(value) && !char.IsAsciiDigit(name![0]);

    /// <summary>The server gives its own codes meaning, so a worker's are kept apart from them.</summary>
    private static string Code(string? code)
    {
        var plain = new string((code ?? "note").Where(c => char.IsAsciiLetterOrDigit(c) || c == '.').Take(LongestCode).ToArray());
        return plain.StartsWith("tool.", StringComparison.Ordinal) || plain.StartsWith("worker.", StringComparison.Ordinal) ? plain : "worker." + plain;
    }

    private static string Session(string? raw)
    {
        var clean = new string((raw ?? "device").Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(LongestCode).ToArray());
        return clean.Length > 0 ? clean : "device";
    }

    private static string? Category(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var clean = new string(raw.Trim().Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ' ').Take(LongestCode).ToArray()).Trim();
        return clean.Length > 0 ? clean : null;
    }

    private static Dictionary<string, string>? Values(IReadOnlyDictionary<string, string>? values)
    {
        var kept = new[] { "tool", "run" }.Where(key => values?.GetValueOrDefault(key) is { Length: > 0 })
            .ToDictionary(key => key, key => values![key] is { Length: > LongestValue } value ? value[..LongestValue] : values![key]);
        return kept.Count == 0 ? null : kept;
    }
}
