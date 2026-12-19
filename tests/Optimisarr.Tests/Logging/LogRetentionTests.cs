using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class LogRetentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
    private static LogFileFacts File(int id, long size, int daysOld) => new(id, size, Now.AddDays(-daysOld));

    private static IReadOnlyList<int> Select(LogFileFacts[] files, int[]? active = null, int[]? existing = null,
        int? keepDays = 90, long max = 1000, long other = 0) =>
        LogRetention.SelectExpired(files, (active ?? []).ToHashSet(),
            (existing ?? files.Select(f => f.JobId).ToArray()).ToHashSet(), Now, keepDays, max, other);

    [Fact]
    public void Logs_older_than_the_limit_go() => Assert.Equal([1], Select([File(1, 10, 91), File(2, 10, 89)]));

    [Fact]
    public void Without_an_age_limit_only_size_counts() => Assert.Empty(Select([File(1, 10, 4000)], keepDays: null));

    [Fact]
    public void Over_the_size_limit_the_oldest_finished_logs_go_first() =>
        Assert.Equal([3, 1], Select([File(1, 400, 5), File(2, 500, 1), File(3, 400, 9)], max: 600));

    [Fact]
    public void The_server_log_counts_towards_the_size_limit() =>
        Assert.Equal([1], Select([File(1, 400, 5), File(2, 400, 1)], max: 1000, other: 300));

    [Fact]
    public void A_job_in_progress_keeps_its_log_whatever_its_age_or_size() =>
        Assert.Equal([2], Select([File(1, 5000, 200), File(2, 10, 1)], active: [1], max: 100));

    [Fact]
    public void A_log_whose_job_is_gone_is_removed() => Assert.Equal([2], Select([File(1, 10, 1), File(2, 10, 1)], existing: [1]));
}
