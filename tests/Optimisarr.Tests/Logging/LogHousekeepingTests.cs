using Optimisarr.Api.Logging;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Tests.Logging;

public sealed class LogHousekeepingTests
{
    [Fact]
    public async Task Old_logs_go_and_jobs_still_in_progress_keep_theirs()
    {
        await using var host = await LogTestHost.CreateAsync();
        var finished = await host.AddJobAsync(JobStatus.Completed);
        var recent = await host.AddJobAsync(JobStatus.Failed);
        var waiting = await host.AddJobAsync(JobStatus.ReadyToReplace);
        foreach (var id in new[] { finished, recent, waiting }) { host.Say(id, "x"); await host.ReadAsync(id); }
        foreach (var id in new[] { finished, waiting })
            File.SetLastWriteTimeUtc(LogFiles.JobFile(host.DefaultFolder, id), DateTime.UtcNow.AddDays(-91));

        await host.Housekeeping.RunAsync(default);

        Assert.Equal([recent, waiting], LogFiles.JobLogs(host.DefaultFolder).Select(log => log.JobId).Order());
    }

    [Fact]
    public async Task Logs_of_deleted_jobs_go_and_files_it_did_not_make_stay()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.Say(999, "orphan");
        await host.ReadAsync(999);
        var foreign = new[] { "notes.txt", "job-12.jsonl.bak", "job-x.jsonl", "my-job-12.jsonl" }
            .Select(name => Path.Combine(LogFiles.JobDirectory(host.DefaultFolder), name)).ToList();
        foreach (var path in foreign) { await File.WriteAllTextAsync(path, "mine"); File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddYears(-5)); }

        await host.Housekeeping.RunAsync(default);

        Assert.False(File.Exists(LogFiles.JobFile(host.DefaultFolder, 999)));
        Assert.All(foreign, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public async Task Changing_the_folder_moves_finished_logs_and_a_running_job_finishes_where_it_began()
    {
        await using var host = await LogTestHost.CreateAsync();
        var finished = await host.AddJobAsync(JobStatus.Completed);
        var running = await host.AddJobAsync(JobStatus.Transcoding);
        host.Say(finished, "done", attempt: 1);
        host.Say(running, "begun", attempt: 1);
        host.Store.AppendServer(new(DateTimeOffset.UtcNow, 0, "Scan", JobLogLevel.Info, JobLogKind.Step, "server", "scanned"));
        await host.ReadAsync(running);

        var chosen = Path.Combine(host.Root, "elsewhere");
        await host.Settings.SaveAsync(new(null, chosen, null, null), default);
        await host.Housekeeping.ApplySettingsAsync(default);
        await host.Housekeeping.RunAsync(default);
        host.Say(running, "still going");

        Assert.Equal("done", Assert.Single(await host.ReadAsync(finished, chosen)).Text);
        Assert.Empty(await host.ReadAsync(finished, host.DefaultFolder));
        Assert.Equal(["begun", "still going"], (await host.ReadAsync(running, host.DefaultFolder)).Select(entry => entry.Text));
        Assert.Equal("scanned", Assert.Single(LogReader.Read(host.Store.ServerFiles(), new()).Entries).Text);

        // Once it finishes, its log follows, and nothing is left to look for in the old folder.
        await host.InDb(async db => { (await db.Jobs.FindAsync(running))!.Status = JobStatus.Completed; await db.SaveChangesAsync(); });
        await host.Housekeeping.RunAsync(default);
        Assert.Equal(["begun", "still going"], (await host.ReadAsync(running, chosen)).Select(entry => entry.Text));
        Assert.Empty(host.Store.OtherFolders);
    }

    [Fact]
    public async Task A_folder_changed_by_a_variable_at_restart_is_moved_too()
    {
        await using var host = await LogTestHost.CreateAsync();
        var id = await host.AddJobAsync(JobStatus.Completed);
        host.Say(id, "done");
        await host.ReadAsync(id);
        var chosen = Path.Combine(host.Root, "mounted");
        await host.RestartAsync(new(null, chosen, null, null));
        await host.Housekeeping.RunAsync(default);

        Assert.Equal("done", Assert.Single(await host.ReadAsync(id, chosen)).Text);
    }

    [Fact]
    public async Task Parts_of_one_log_in_two_folders_are_joined_in_time_order()
    {
        await using var host = await LogTestHost.CreateAsync();
        var enqueued = DateTimeOffset.UtcNow;
        var id = await host.AddJobAsync(JobStatus.Completed, enqueued);
        var chosen = Path.Combine(host.Root, "elsewhere");
        foreach (var (folder, time, text) in new[] { (host.DefaultFolder, 1, "first"), (chosen, 2, "second") })
        {
            Directory.CreateDirectory(LogFiles.JobDirectory(folder));
            await File.WriteAllLinesAsync(LogFiles.JobFile(folder, id),
            [
                JobLogFormat.Header(id, enqueued),
                JobLogFormat.Serialize(new(enqueued.AddMinutes(time), 1, "Server", JobLogLevel.Info, JobLogKind.Step, "x", text))
            ]);
        }
        await host.RestartAsync(new(null, chosen, null, null));
        await host.Housekeeping.RunAsync(default);

        Assert.Equal(["first", "second"], (await host.ReadAsync(id, chosen)).Select(entry => entry.Text));
        Assert.False(File.Exists(LogFiles.JobFile(host.DefaultFolder, id)));
    }

    [Fact]
    public async Task Changing_the_folder_twice_quickly_moves_logs_from_the_middle_folder()
    {
        await using var host = await LogTestHost.CreateAsync();
        var idA = await host.AddJobAsync(JobStatus.Completed);
        host.Say(idA, "in A");
        await host.ReadAsync(idA);

        var folderB = Path.Combine(host.Root, "folder-b");
        var folderC = Path.Combine(host.Root, "folder-c");

        await host.Settings.SaveAsync(new(null, folderB, null, null), default);
        await host.Housekeeping.ApplySettingsAsync(default);
        var idB = await host.AddJobAsync(JobStatus.Completed);
        host.Say(idB, "in B");
        await host.ReadAsync(idB, folderB);

        // Switch B -> C while a move from A -> B is starting.
        var moveTask = host.Housekeeping.RunAsync(default);
        await host.Settings.SaveAsync(new(null, folderC, null, null), default);
        await host.Housekeeping.ApplySettingsAsync(default);
        await moveTask;
        await host.Housekeeping.RunAsync(default);

        Assert.Equal("in A", Assert.Single(await host.ReadAsync(idA, folderC)).Text);
        Assert.Equal("in B", Assert.Single(await host.ReadAsync(idB, folderC)).Text);
        Assert.Empty(LogFiles.JobLogs(folderB));
    }

    [Fact]
    public async Task Stale_part_files_are_cleaned_during_housekeeping()
    {
        await using var host = await LogTestHost.CreateAsync();
        var part = Path.Combine(LogFiles.JobDirectory(host.DefaultFolder), "job-42.jsonl.part");
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        await File.WriteAllTextAsync(part, "partial");

        await host.Housekeeping.RunAsync(default);

        Assert.False(File.Exists(part));
    }
}
