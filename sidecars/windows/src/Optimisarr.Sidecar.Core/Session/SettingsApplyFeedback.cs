namespace Optimisarr.Sidecar.Core.Session;

/// <summary>What the restarted worker actually chose after saving tray settings.</summary>
public sealed record SettingsApplyOutcome(bool Succeeded, string Message);

/// <summary>
/// Compares the settings an operator asked for with what the restarted worker actually reported
/// over the local monitor pipe. Never claims "Applied" when the worker refused the work folder or
/// fell back on concurrency.
/// </summary>
public static class SettingsApplyFeedback
{
    public static SettingsApplyOutcome Evaluate(MonitorSnapshot? snapshot, string requestedWorkLocation, int requestedConcurrency)
    {
        if (snapshot is null)
        {
            return new(false,
                "Settings were saved and the worker restarted, but the tray could not read back what it chose yet. "
                + "Check Preferences or Windows Event Viewer to confirm the worker accepted them.");
        }

        var expectedWork = WorkLocation.Resolve(requestedWorkLocation, null).Path;
        var actualWork = snapshot.WorkLocation;
        var actualJobs = snapshot.MaxConcurrency;

        if (!string.IsNullOrWhiteSpace(snapshot.WorkLocationProblem))
        {
            var detail = $"The worker restarted, but refused the work folder and is taking no jobs: {snapshot.WorkLocationProblem}";
            if (!string.IsNullOrWhiteSpace(snapshot.ConcurrencyProblem))
            {
                detail += $" Concurrency also fell back to {actualJobs ?? 1}: {snapshot.ConcurrencyProblem}";
            }
            return new(false, detail);
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ConcurrencyProblem))
        {
            var workNote = actualWork is not null ? $"Work folder: {actualWork}. " : "";
            return new(false,
                $"The worker restarted, but could not use the requested concurrency and fell back to {actualJobs ?? 1}: {snapshot.ConcurrencyProblem} {workNote}".Trim());
        }

        var workMatches = expectedWork is not null
            && actualWork is not null
            && string.Equals(expectedWork, actualWork, StringComparison.OrdinalIgnoreCase);
        var concurrencyMatches = actualJobs == requestedConcurrency;

        if (!workMatches || !concurrencyMatches)
        {
            var chosenWork = actualWork ?? "(none)";
            var chosenJobs = actualJobs?.ToString() ?? "unknown";
            return new(false,
                $"The worker restarted with different active settings than requested. Active work folder: {chosenWork}. Active jobs at once: {chosenJobs}.");
        }

        return new(true,
            $"Applied. Active work folder: {actualWork}. Jobs at once: {actualJobs}.");
    }
}
