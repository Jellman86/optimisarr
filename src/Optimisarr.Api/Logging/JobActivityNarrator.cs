using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Queue;
using Optimisarr.Core.Verification;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Api.Logging;

/// <summary>Turns saved job changes into the lines a person reads. Pure, so each sentence can be tested.</summary>
public static class JobActivityNarrator
{
    private static readonly JsonSerializerOptions ReportOptions = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static IEnumerable<JobLogEntry> Describe(JobActivity activity, DateTimeOffset nowUtc) => activity switch
    {
        JobChanged change => DescribeJob(change, nowUtc),
        LeaseChanged change => DescribeLease(change, nowUtc),
        ReplacementChanged change => DescribeReplacement(change, nowUtc),
        _ => []
    };

    private static IEnumerable<JobLogEntry> DescribeJob(JobChanged change, DateTimeOffset now)
    {
        JobLogEntry Line(string code, string text, JobLogLevel level = JobLogLevel.Info, JobLogKind kind = JobLogKind.Step,
            params (string Key, string? Value)[] values) => Entry(change, now, level, kind, code, text, values);

        var (before, after) = (change.Before, change.After);
        if (before is null)
        {
            yield return Line("job.queued", string.IsNullOrWhiteSpace(after.EnqueueReason) ? "Queued" : $"Queued: {after.EnqueueReason}");
            if (after.Status == JobStatus.Queued) yield break;
        }

        if (after.VerificationReportJson is not null && after.VerificationReportJson != before?.VerificationReportJson)
            foreach (var line in DescribeReport(change, now)) yield return line;

        if (after.Status != before?.Status)
        {
            if (after.Status == JobStatus.Transcoding && before?.Status is JobStatus.Queued or JobStatus.Probing)
                yield return Line("attempt.started", "Started on this server", values: ("machine", JobLogEntry.ServerSource));
            else if (after.Status == JobStatus.Queued && before is not null)
                yield return Line("job.requeued", RetryReason(after.RetryReason) is { } why ? $"Back in the queue: {why}" : "Back in the queue",
                    values: ("outcome", "requeued"));
            else if (Status(after) is var (code, text, level, outcome) && text is not null)
                yield return Line(code, text, level, values: ("outcome", outcome));
        }

        if (after.Status == JobStatus.Transcoding && after.Arguments is not null && after.Arguments != before?.Arguments)
            yield return Line("encode.started", after.VideoEncoder is null ? "Processing the file"
                    : $"Encoding with {after.VideoEncoder}" + (after.EffectiveVideoQuality is { } quality
                        ? string.Create(CultureInfo.InvariantCulture, $" at {after.VideoQualityMode ?? "quality"} {quality}") : ""),
                values: ("encoder", after.VideoEncoder));
    }

    private static (string Code, string? Text, JobLogLevel Level, string? Outcome) Status(JobState job) => job.Status switch
    {
        JobStatus.Probing => ("job.probing", "Reading the file", JobLogLevel.Info, null),
        JobStatus.AwaitingVerification => ("job.received", "Finished file received, waiting to be checked", JobLogLevel.Info, null),
        JobStatus.Verifying => ("verify.started", "Checking the new file against the original", JobLogLevel.Info, null),
        JobStatus.ReadyToReplace => ("job.ready", "Passed every check and ready to replace the original", JobLogLevel.Info, "ready"),
        JobStatus.AwaitingSizeReview => ("job.sizeReview", job.Error ?? "Samples predict too small a saving, so this is waiting for a decision", JobLogLevel.Warning, "waiting"),
        JobStatus.Completed => ("job.completed", "Completed", JobLogLevel.Info, "completed"),
        JobStatus.Failed => ("job.failed", $"Failed: {job.Error ?? "no reason was recorded"}. The original is untouched".Replace("..", "."), JobLogLevel.Error, "failed"),
        JobStatus.Cancelled => ("job.cancelled", string.IsNullOrWhiteSpace(job.Error) ? "Cancelled" : job.Error, JobLogLevel.Info, "cancelled"),
        // The lease line already says which worker took it.
        _ => (string.Empty, null, JobLogLevel.Info, null)
    };

    private static IEnumerable<JobLogEntry> DescribeReport(JobChanged change, DateTimeOffset now)
    {
        VerificationReport? report;
        try { report = JsonSerializer.Deserialize<VerificationReport>(change.After.VerificationReportJson!, ReportOptions); }
        catch (JsonException) { report = null; }
        if (report?.Checks is null) yield break;

        if (change.After is { SourceSizeBytes: > 0 and var source, OutputSizeBytes: > 0 and var output })
            yield return Entry(change, now, JobLogLevel.Info, JobLogKind.Result, "verify.size", SizeLine(source, output));
        foreach (var check in report.Checks)
            yield return Entry(change, now, check.Outcome == CheckOutcome.Failed ? JobLogLevel.Error : JobLogLevel.Info, JobLogKind.Result,
                check.Outcome == CheckOutcome.Failed ? "verify.failed" : "verify.passed",
                $"{check.Name} {(check.Outcome == CheckOutcome.Failed ? "failed" : "passed")}" + (string.IsNullOrWhiteSpace(check.Detail) ? "" : $": {check.Detail}"));
    }

    private static IEnumerable<JobLogEntry> DescribeLease(LeaseChanged change, DateTimeOffset now)
    {
        JobLogEntry Line(string code, string text, JobLogLevel level = JobLogLevel.Info, params (string, string?)[] values) =>
            Entry(change, now, level, JobLogKind.Step, code, text, values);

        if (change.Before is null)
            yield return Line("lease.claimed", $"{change.Worker} took the job", values: [("machine", change.Worker), ("decoder", change.HardwareDecoder)]);
        else if (change.After != change.Before)
        {
            yield return change.After switch
            {
                LeaseState.Completed => Line("lease.completed", $"{change.Worker} delivered the finished file"),
                LeaseState.Expired => Line("lease.expired",
                    $"{change.Worker} stopped responding, so its claim ended. The original is untouched", JobLogLevel.Warning, ("outcome", "interrupted")),
                LeaseState.Released when EndReason(change.EndReason) is { } reason => Line("lease.ended", $"{change.Worker}: {reason}", values: ("outcome", "returned")),
                LeaseState.Released when FirstLine(change.Failure) is { } failure => Line("lease.returned",
                    $"{change.Worker} gave the job back: {failure}", JobLogLevel.Warning, ("outcome", "returned")),
                _ => Line("lease.returned", $"{change.Worker} gave the job back", values: ("outcome", "returned"))
            };
            if (change.After == LeaseState.Released && change.Failure?.Trim() is { } detail && detail.Contains('\n'))
                yield return Entry(change, now, JobLogLevel.Info, JobLogKind.Output, "lease.failureDetail", detail);
        }

        if (change.Stage is { } stage && stage != change.StageBefore && change.After == LeaseState.Held)
            yield return Line("stage." + stage, $"{change.Worker}: " + stage switch
            {
                RemoteStage.FetchingSource => "receiving the original",
                RemoteStage.Encoding => "encoding",
                RemoteStage.Measuring => "measuring quality",
                _ => "sending the finished file"
            });
    }

    private static IEnumerable<JobLogEntry> DescribeReplacement(ReplacementChanged change, DateTimeOffset now)
    {
        if (change.After == change.Before) yield break;
        var (code, text, level) = change.After switch
        {
            ReplacementStatus.Pending => ("replace.started", "Replacing the original. It is kept in quarantine so it can be put back", JobLogLevel.Info),
            ReplacementStatus.Replaced when change.Before == ReplacementStatus.RollbackPending =>
                ("replace.rollbackFailed", "The original could not be put back, so the new file stays in place", JobLogLevel.Warning),
            ReplacementStatus.Replaced => ("replace.done", $"Original replaced. {SizeLine(change.OriginalBytes, change.NewBytes)}", JobLogLevel.Info),
            ReplacementStatus.RollbackPending => ("replace.rollback", "Putting the original back", JobLogLevel.Info),
            ReplacementStatus.RolledBack => ("replace.rolledBack", "The original is back in place", JobLogLevel.Info),
            _ => ("replace.purged", "The quarantined original was deleted. This replacement can no longer be undone", JobLogLevel.Info)
        };
        yield return Entry(change, now, level, JobLogKind.Step, code, text);
    }

    private static JobLogEntry Entry(JobActivity activity, DateTimeOffset now, JobLogLevel level, JobLogKind kind, string code, string text,
        params (string Key, string? Value)[] values)
    {
        var known = values.Where(value => !string.IsNullOrWhiteSpace(value.Value)).ToDictionary(value => value.Key, value => value.Value!);
        return new(now, activity.Attempt, JobLogEntry.ServerSource, level, kind, code, text, known.Count == 0 ? null : known);
    }

    private static string SizeLine(long original, long output)
    {
        var change = original > 0 ? (output - original) * 100.0 / original : 0;
        return string.Create(CultureInfo.InvariantCulture, $"Original {Size(original)}, new file {Size(output)} ({Math.Abs(change):0.#}% {(change <= 0 ? "smaller" : "larger")})");
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):0.##} GB"),
        >= 1L << 20 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 20):0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB")
    };

    private static string? FirstLine(string? text) =>
        text?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

    private static string? EndReason(LeaseEndReason? reason) => reason switch
    {
        LeaseEndReason.HeldForSizeReview => "samples predict too small a saving, so the job waits for a decision",
        LeaseEndReason.PredictedSizeFailure => "samples predict the new file would be too large, so it was not encoded",
        LeaseEndReason.SourceAssessmentUnavailable => "the original could not be inspected, so nothing was encoded",
        LeaseEndReason.CapacityUnavailable => "not enough memory or working space just now, so the job was handed back",
        LeaseEndReason.WorkerInterrupted => "the worker stopped, so the job was handed back",
        _ => null
    };

    private static string? RetryReason(string? reason) => reason switch
    {
        null or "" => null,
        "SoftwareDecode" or HardwareDecodeFallback.WorkerHardwareDecodeRetryReason => "hardware decoding damaged the picture, so it will be decoded in software",
        IntelQsvTimestampFallback.RetryReason => "Intel Quick Sync cannot encode this file's timestamps, so another encoder will be used",
        "HigherPerceptualQualityRetry" => "quality was below target, so it will be tried once more at higher quality",
        _ => reason
    };
}

/// <summary>Writes saved job changes to their logs.</summary>
public sealed class JobLogFeed(JobLogStore store, LogSecrets secrets, TimeProvider clock, ILogger<JobLogFeed> logger) : IJobActivitySink
{
    public void Record(IReadOnlyList<JobActivity> activity)
    {
        foreach (var change in activity)
        {
            // The change is already saved. Whatever happens here must not look like it failed.
            try
            {
                if (change is JobRemoved) { store.Forget(change.JobId); continue; }
                if (change is JobChanged job) store.Begin(job.JobId, job.After.EnqueuedAt, isNew: job.Before is null);
                foreach (var entry in JobActivityNarrator.Describe(change, clock.GetUtcNow())) store.Append(change.JobId, entry);
            }
            catch (Exception ex) { logger.LogWarning(ex, "A change could not be added to a job's log"); }
        }
    }

    public void CredentialsChanged() => _ = Task.Run(async () =>
    {
        try { await secrets.ReloadAsync(CancellationToken.None); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not refresh the credentials kept out of logs; it will be tried again within the hour"); }
    });
}
