using Microsoft.EntityFrameworkCore;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Workers;
using Optimisarr.Data;

namespace Optimisarr.Tests.Logging;

public sealed class JobActivityTests
{
    private static async Task<string[]> TextsAsync(LogTestHost host, int jobId) =>
        (await host.ReadAsync(jobId)).Select(entry => entry.Text).ToArray();

    [Fact]
    public async Task A_jobs_life_on_this_server_reads_in_order()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Queued);

        await ChangeAsync(host, id, job => { job.Status = JobStatus.Transcoding; job.ExecutionAttempt = 1; });
        await ChangeAsync(host, id, job =>
        {
            job.VideoEncoder = "hevc_nvenc"; job.VideoQualityMode = "CQ"; job.EffectiveVideoQuality = 24; job.FfmpegArguments = "-i a b";
        });
        await ChangeAsync(host, id, job => job.Status = JobStatus.Verifying);
        await ChangeAsync(host, id, job => { job.Status = JobStatus.Failed; job.ErrorMessage = "Duration check failed."; });

        Assert.Equal(
            ["Queued", "Started on this server", "Encoding with hevc_nvenc at CQ 24", "Checking the new file against the original",
                "Failed: Duration check failed. The original is untouched"], await TextsAsync(host, id));
        Assert.Equal([0, 1, 1, 1, 1], (await host.ReadAsync(id)).Select(entry => entry.Attempt));
    }

    [Fact]
    public async Task Each_check_and_the_sizes_are_listed_and_a_failed_check_is_a_problem()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Verifying);

        await ChangeAsync(host, id, job =>
        {
            job.SourceSizeBytes = 4L << 30; job.OutputSizeBytes = 1L << 30;
            job.VerificationReportJson = """{"passed":false,"checks":[{"name":"Duration","outcome":"Passed","detail":"Matches"},{"name":"Video quality","outcome":"Failed","detail":"VMAF 80 is below 93"}]}""";
        });

        var lines = await host.ReadAsync(id);
        Assert.Contains(lines, line => line.Text == "Original 4 GB, new file 1 GB (75% smaller)");
        Assert.Contains(lines, line => line.Text == "Duration passed: Matches" && !line.IsProblem);
        Assert.Contains(lines, line => line.Text == "Video quality failed: VMAF 80 is below 93" && line.IsProblem);
    }

    [Fact]
    public async Task A_workers_claim_stages_and_silence_are_told_by_name()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Queued);
        var leaseId = Guid.NewGuid();
        await host.InDb(async db =>
        {
            var worker = db.Workers.Add(new Worker { Name = "Studio Mac", ProtocolVersion = WorkerProtocol.JobLogVersion }).Entity;
            await db.SaveChangesAsync();
            db.JobLeases.Add(new JobLease
            {
                Id = leaseId, JobId = id, WorkerId = worker.Id, ExecutionAttempt = 1, State = LeaseState.Held,
                AcquiredAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1)
            });
            await db.SaveChangesAsync();
        });
        await host.InDb(async db => { (await db.JobLeases.SingleAsync()).Stage = RemoteStage.Encoding; await db.SaveChangesAsync(); });
        await host.InDb(async db => { (await db.JobLeases.SingleAsync()).State = LeaseState.Expired; await db.SaveChangesAsync(); });

        Assert.Equal(["Queued", "Studio Mac took the job", "Studio Mac: encoding",
            "Studio Mac stopped responding, so its claim ended. The original is untouched"], await TextsAsync(host, id));
    }

    [Fact]
    public async Task A_worker_too_old_to_send_its_own_lines_is_pointed_out_when_it_takes_the_job()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Queued);
        await host.InDb(async db =>
        {
            var worker = db.Workers.Add(new Worker { Name = "Studio Mac", ProtocolVersion = WorkerProtocol.JobLogVersion - 1 }).Entity;
            await db.SaveChangesAsync();
            db.JobLeases.Add(new JobLease
            {
                Id = Guid.NewGuid(), JobId = id, WorkerId = worker.Id,
                ExecutionAttempt = 1, State = LeaseState.Held, AcquiredAt = DateTimeOffset.UtcNow, ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(1)
            });
            await db.SaveChangesAsync();
        });

        Assert.EndsWith("update it to see them here", (await TextsAsync(host, id))[^1]);
    }

    [Fact]
    public async Task Nothing_is_written_for_a_change_that_was_rolled_back_or_abandoned()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Queued);

        await host.InDb(async db =>
        {
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                (await db.Jobs.SingleAsync()).Status = JobStatus.Cancelled;
                await db.SaveChangesAsync();
                await transaction.RollbackAsync();
            }
            db.ChangeTracker.Clear();
            await using (await db.Database.BeginTransactionAsync())
            {
                (await db.Jobs.SingleAsync()).Status = JobStatus.Failed;
                await db.SaveChangesAsync();
            }
            db.ChangeTracker.Clear();
            (await db.Jobs.SingleAsync()).Status = JobStatus.Verifying;
            await db.SaveChangesAsync();
        });

        Assert.Equal(["Queued", "Checking the new file against the original"], await TextsAsync(host, id));
    }

    [Fact]
    public async Task Changes_inside_a_transaction_are_written_once_it_commits()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Queued);

        await host.InDb(async db =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            (await db.Jobs.SingleAsync()).Status = JobStatus.Verifying;
            await db.SaveChangesAsync();
            Assert.Equal(["Queued"], await TextsAsync(host, id));
            await transaction.CommitAsync();
        });

        Assert.Equal(2, (await TextsAsync(host, id)).Length);
    }

    [Fact]
    public async Task Deleting_a_job_deletes_its_log()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.Queued);
        Assert.Single(await host.ReadAsync(id));

        await host.InDb(async db => { db.Jobs.Remove(await db.Jobs.SingleAsync()); await db.SaveChangesAsync(); });

        Assert.Empty(await host.ReadAsync(id));
    }

    [Fact]
    public async Task Replacing_and_rolling_back_are_recorded()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.RecordActivity();
        var id = await host.AddJobAsync(JobStatus.ReadyToReplace);
        await host.InDb(async db =>
        {
            var job = await db.Jobs.Include(item => item.MediaFile).SingleAsync();
            db.Replacements.Add(new Replacement
            {
                JobId = id, MediaFileId = job.MediaFileId, OriginalPath = "/media/a.mkv", QuarantinePath = "/trash/a.mkv",
                FinalPath = "/media/a.mkv", OriginalSizeBytes = 200 << 20, NewSizeBytes = 100 << 20, Status = ReplacementStatus.Pending
            });
            await db.SaveChangesAsync();
        });
        foreach (var status in new[] { ReplacementStatus.Replaced, ReplacementStatus.RollbackPending, ReplacementStatus.RolledBack })
            await host.InDb(async db => { (await db.Replacements.SingleAsync()).Status = status; await db.SaveChangesAsync(); });

        Assert.Equal(["Replacing the original. It is kept in quarantine so it can be put back",
            "Original replaced. Original 200 MB, new file 100 MB (50% smaller)", "Putting the original back", "The original is back in place"],
            (await TextsAsync(host, id)).TakeLast(4));
    }

    private static Task ChangeAsync(LogTestHost host, int id, Action<Job> change) => host.InDb(async db =>
    {
        change(await db.Jobs.SingleAsync(job => job.Id == id));
        await db.SaveChangesAsync();
    });
}
