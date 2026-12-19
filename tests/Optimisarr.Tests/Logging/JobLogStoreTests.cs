using Optimisarr.Api.Logging;
using Optimisarr.Core.Logging;
using Optimisarr.Data;

namespace Optimisarr.Tests.Logging;

public sealed class JobLogStoreTests
{
    [Fact]
    public async Task Lines_are_kept_in_order_and_follow_the_jobs_attempt()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.Say(7, "queued", attempt: 0);
        host.Say(7, "started", attempt: 2);
        for (var i = 0; i < 500; i++) host.Say(7, $"line {i}");

        var entries = await host.ReadAsync(7);

        Assert.Equal(["queued", "started", .. Enumerable.Range(0, 500).Select(i => $"line {i}")], entries.Select(entry => entry.Text));
        Assert.Equal(2, entries[^1].Attempt);
    }

    [Fact]
    public async Task A_restart_continues_the_same_file_and_attempt()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.Say(7, "before", attempt: 3);
        await host.ReadAsync(7);
        await host.RestartAsync();
        host.Say(7, "after");

        Assert.Equal([("before", 3), ("after", 3)], (await host.ReadAsync(7)).Select(entry => (entry.Text, entry.Attempt)));
    }

    [Fact]
    public async Task A_line_cut_short_by_a_crash_does_not_spoil_the_next_one()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.Say(7, "whole");
        await host.ReadAsync(7);
        await host.Store.DisposeAsync();
        await File.AppendAllTextAsync(LogFiles.JobFile(host.DefaultFolder, 7), "{\"t\":\"2026-12-19T1");
        await host.RestartAsync();
        host.Say(7, "next");

        Assert.Equal(["whole", "next"], (await host.ReadAsync(7)).Select(entry => entry.Text));
    }

    [Fact]
    public async Task A_new_job_never_continues_the_log_of_an_old_one_with_the_same_number()
    {
        await using var host = await LogTestHost.CreateAsync();
        var old = DateTimeOffset.UtcNow.AddDays(-3);
        host.Store.Begin(7, old, isNew: true);
        host.Say(7, "the old job");
        await host.ReadAsync(7);
        await host.RestartAsync();

        var now = DateTimeOffset.UtcNow;
        Assert.Null(host.Store.FindJobFile(7, now));
        host.Store.Begin(7, now, isNew: true);
        host.Say(7, "the new job");

        Assert.Equal(["the new job"], (await host.ReadAsync(7)).Select(entry => entry.Text));
        Assert.NotNull(host.Store.FindJobFile(7, now));
        Assert.Null(host.Store.FindJobFile(7, old));
    }

    private static JobLogEntry FromWorker(long sequence, string text, string lease = "a", int attempt = 1, JobLogKind kind = JobLogKind.Step) =>
        new(DateTimeOffset.UtcNow, attempt, "Studio Mac", JobLogLevel.Info, kind, "worker.note", text, Lease: lease, Sequence: sequence);

    [Fact]
    public async Task Worker_lines_sent_again_are_written_once_even_after_a_restart()
    {
        await using var host = await LogTestHost.CreateAsync();
        var queued = DateTimeOffset.UtcNow;
        var wait = TimeSpan.FromSeconds(10);
        Assert.True(await host.Store.AppendFromWorkerAsync(7, queued, [FromWorker(1, "one"), FromWorker(2, "two")], wait));
        Assert.True(await host.Store.AppendFromWorkerAsync(7, queued, [FromWorker(1, "one"), FromWorker(2, "two"), FromWorker(3, "three")], wait));
        await host.RestartAsync();
        Assert.True(await host.Store.AppendFromWorkerAsync(7, queued, [FromWorker(3, "three"), FromWorker(4, "four")], wait));
        Assert.True(await host.Store.AppendFromWorkerAsync(7, queued, [FromWorker(1, "another claim", "b")], wait));

        Assert.Equal(["one", "two", "three", "four", "another claim"], (await host.ReadAsync(7)).Select(entry => entry.Text));
        Assert.NotNull(host.Store.FindJobFile(7, queued));
    }

    [Fact]
    public async Task A_worker_catching_up_does_not_take_the_job_back_to_an_earlier_attempt()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.Say(7, "second attempt", attempt: 2);
        await host.Store.AppendFromWorkerAsync(7, DateTimeOffset.UtcNow, [FromWorker(1, "late", attempt: 1)], TimeSpan.FromSeconds(10));
        host.Say(7, "still second");
        await host.ReadAsync(7);
        await host.RestartAsync();
        host.Say(7, "second after a restart");

        Assert.Equal([2, 1, 2, 2], (await host.ReadAsync(7)).Select(entry => entry.Attempt));
    }

    [Fact]
    public async Task Worker_output_that_no_longer_fits_is_accepted_and_left_out()
    {
        await using var host = await LogTestHost.CreateAsync(jobBytes: 20_000, reserved: 8_000);
        var lines = Enumerable.Range(1, 60).Select(i => FromWorker(i, new string('x', 400), kind: JobLogKind.Output)).ToList();

        Assert.True(await host.Store.AppendFromWorkerAsync(7, DateTimeOffset.UtcNow, lines, TimeSpan.FromSeconds(10)));
        Assert.Single(await host.ReadAsync(7), entry => entry.Code == "log.detailStopped");
    }

    [Fact]
    public async Task Worker_lines_are_not_accepted_when_they_cannot_be_stored()
    {
        await using var host = await LogTestHost.CreateAsync(start: false);
        Directory.CreateDirectory(Path.GetDirectoryName(host.DefaultFolder)!);
        await File.WriteAllTextAsync(host.DefaultFolder, "a file where the folder should be");
        await host.Housekeeping.StartAsync(default);

        Assert.False(await host.Store.AppendFromWorkerAsync(7, DateTimeOffset.UtcNow, [FromWorker(1, "one")], TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Output_stops_before_the_limit_and_steps_carry_on()
    {
        await using var host = await LogTestHost.CreateAsync(jobBytes: 20_000, reserved: 8_000);
        for (var i = 0; i < 60; i++) host.Say(7, new string('x', 400), JobLogKind.Output);
        host.Say(7, "verified", JobLogKind.Result);
        host.Say(7, "more output", JobLogKind.Output);

        var entries = await host.ReadAsync(7);

        Assert.Single(entries, entry => entry.Code == "log.detailStopped");
        Assert.Contains(entries, entry => entry.Text == "verified");
        Assert.DoesNotContain(entries, entry => entry.Text == "more output");
        Assert.True(new FileInfo(LogFiles.JobFile(host.DefaultFolder, 7)).Length < 20_000);
    }

    [Fact]
    public async Task A_full_log_says_so_once()
    {
        await using var host = await LogTestHost.CreateAsync(jobBytes: 5_000, reserved: 2_000);
        for (var i = 0; i < 60; i++) host.Say(7, $"{i} " + new string('x', 400));

        var entries = await host.ReadAsync(7);

        Assert.Single(entries, entry => entry.Code == "log.full");
        Assert.Equal("log.full", entries[^1].Code);
    }

    [Fact]
    public async Task Lines_that_could_not_be_queued_are_counted()
    {
        await using var host = await LogTestHost.CreateAsync(start: false);
        for (var i = 0; i < JobLogStore.QueueCapacity + 25; i++) host.Say(7, "busy");
        host.Store.Start();
        await host.ReadAsync(7);
        host.Say(7, "calm again");

        Assert.Contains(await host.ReadAsync(7), entry => entry.Code == "log.dropped" && entry.Text.StartsWith("25 ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Output_gives_way_before_steps_when_the_queue_is_busy()
    {
        await using var host = await LogTestHost.CreateAsync(start: false);
        for (var i = 0; i < JobLogStore.QueueCapacity; i++) host.Say(7, "noise", JobLogKind.Output);
        host.Say(7, "a step");
        host.Store.Start();

        Assert.Contains(await host.ReadAsync(7), entry => entry.Text == "a step");
    }

    [Fact]
    public async Task Secrets_are_removed_before_a_line_is_written()
    {
        await using var host = await LogTestHost.CreateAsync();
        await host.InDb(async db =>
        {
            db.ArrConnections.Add(new ArrConnection { Name = "a", BaseUrl = "http://a", ApiKey = "stored-api-key-value" });
            db.NotificationTargets.Add(new NotificationTarget { Name = "n", Url = "https://hooks.example/T0/very-secret-path" });
            await db.SaveChangesAsync();
        });
        await host.Secrets.ReloadAsync(default);
        host.Say(7, "used stored-api-key-value and the-admin-token-value at https://hooks.example/T0/very-secret-path");
        await host.ReadAsync(7);

        var raw = await File.ReadAllTextAsync(LogFiles.JobFile(host.DefaultFolder, 7));
        Assert.DoesNotContain("stored-api-key-value", raw);
        Assert.DoesNotContain("the-admin-token-value", raw);
        Assert.DoesNotContain("very-secret-path", raw);
    }

    [Fact]
    public async Task An_unusable_folder_falls_back_and_is_used_again_when_it_returns()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "optimisarr-log-blocker-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(blocker, "a file where the folder should be");
        var chosen = Path.Combine(blocker, "logs");
        try
        {
            await using var host = await LogTestHost.CreateAsync(new(null, chosen, null, null));
            host.Say(7, "first");
            Assert.Equal("first", Assert.Single(await host.ReadAsync(7, host.DefaultFolder)).Text);
            Assert.True(host.Store.Status().UsingFallback);

            File.Delete(blocker);
            await host.AddJobAsync(JobStatus.Completed);
            await host.Housekeeping.RunAsync(default);
            host.Say(1, "second");

            Assert.False(host.Store.Status().UsingFallback);
            Assert.Equal("second", Assert.Single(await host.ReadAsync(1, chosen)).Text);
        }
        finally
        {
            if (Directory.Exists(blocker)) Directory.Delete(blocker, true); else File.Delete(blocker);
        }
    }

    [Fact]
    public async Task With_no_usable_folder_lines_are_accepted_and_nothing_is_thrown()
    {
        await using var host = await LogTestHost.CreateAsync(start: false);
        await File.WriteAllTextAsync(host.DefaultFolder, "a file where the folder should be");
        host.Store.Start();
        host.Say(7, "lost");

        Assert.True(await host.Store.FlushAsync(TimeSpan.FromSeconds(10)));
        Assert.True(host.Store.Status().Unavailable);
        File.Delete(host.DefaultFolder);
        await host.Store.RecheckFolderAsync(default);
        host.Say(7, "back");
        Assert.Equal(["back"], (await host.ReadAsync(7)).Select(entry => entry.Text));
    }

    [Fact]
    public async Task The_folder_disappearing_while_running_does_not_stop_the_writer()
    {
        await using var host = await LogTestHost.CreateAsync();
        host.Say(7, "before");
        await host.ReadAsync(7);
        Directory.Delete(host.DefaultFolder, recursive: true);
        host.Say(7, "lost or kept");
        host.Say(7, "after");

        Assert.Contains(await host.ReadAsync(7), entry => entry.Text == "after");
    }

    [Fact]
    public async Task The_server_log_rolls_over_and_keeps_five_files()
    {
        await using var host = await LogTestHost.CreateAsync(serverBytes: 2_000);
        for (var i = 0; i < 120; i++)
        {
            host.Store.AppendServer(new(DateTimeOffset.UtcNow, 0, "Scan", JobLogLevel.Info, JobLogKind.Step, "server", $"{i} {new string('x', 200)}"));
            if (i % 5 == 0) await host.Store.FlushAsync(TimeSpan.FromSeconds(5));
        }
        await host.Store.FlushAsync(TimeSpan.FromSeconds(5));

        var files = host.Store.ServerFiles();
        Assert.Equal(5, files.Count);
        Assert.StartsWith("119 ", LogReader.Read(files, new(Limit: 1)).Entries.Single().Text);
    }

    [Fact]
    public async Task A_log_file_that_is_a_link_is_neither_written_nor_deleted()
    {
        await using var host = await LogTestHost.CreateAsync();
        var target = Path.Combine(host.Root, "precious.txt");
        await File.WriteAllTextAsync(target, "precious");
        File.CreateSymbolicLink(LogFiles.JobFile(host.DefaultFolder, 7), target);
        host.Say(7, "through the link");
        await host.Store.FlushAsync(TimeSpan.FromSeconds(5));
        await host.Store.DeleteAsync([7], default);

        Assert.Equal("precious", await File.ReadAllTextAsync(target));
    }

    [Fact]
    public async Task Long_output_truncation_keeps_both_the_start_and_the_end()
    {
        var input = "HEADER_START " + new string('a', JobLogStore.MaximumTextLength + 5_000) + " FINAL_FFMPEG_ERROR";
        var bounded = JobLogStore.Bounded(new(DateTimeOffset.UtcNow, 1, "Server", JobLogLevel.Info, JobLogKind.Output, "tool.output", input));

        Assert.Contains("HEADER_START", bounded.Text);
        Assert.Contains("FINAL_FFMPEG_ERROR", bounded.Text);
        Assert.Contains("characters in the middle left out", bounded.Text);
    }

    [Fact]
    public async Task Lines_written_during_fallback_are_preserved_when_the_chosen_folder_returns()
    {
        var chosen = Path.Combine(Path.GetTempPath(), "optimisarr-log-fallback-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var host = await LogTestHost.CreateAsync(new(null, chosen, null, null));
            var enqueued = DateTimeOffset.UtcNow;
            var jobId = await host.AddJobAsync(JobStatus.Completed, enqueued);
            host.Store.Begin(jobId, enqueued, isNew: true);
            host.Say(jobId, "before outage");
            await host.ReadAsync(jobId, chosen);

            // Simulate the chosen folder becoming unusable mid-run.
            var backup = chosen + "-backup";
            Directory.Move(chosen, backup);
            await File.WriteAllTextAsync(chosen, "not a directory");

            host.Say(jobId, "fallback 1");
            host.Say(jobId, "fallback 2");
            host.Say(jobId, "fallback 3");
            await host.Store.FlushAsync(TimeSpan.FromSeconds(10));
            Assert.True(host.Store.Status().UsingFallback);
            Assert.False(host.Store.Status().Unavailable);

            // Restore the chosen folder and run recovery housekeeping.
            File.Delete(chosen);
            Directory.Move(backup, chosen);
            await host.Housekeeping.RunAsync(default);

            Assert.False(host.Store.Status().UsingFallback);
            var texts = (await host.ReadAsync(jobId, chosen)).Select(entry => entry.Text).ToList();
            Assert.Equal(["before outage", "fallback 1", "fallback 2", "fallback 3"], texts);
            Assert.False(File.Exists(LogFiles.JobFile(host.DefaultFolder, jobId)));
        }
        finally
        {
            if (Directory.Exists(chosen)) Directory.Delete(chosen, true);
            else if (File.Exists(chosen)) File.Delete(chosen);
            if (Directory.Exists(chosen + "-backup")) Directory.Delete(chosen + "-backup", true);
        }
    }

    [Fact]
    public async Task A_file_write_failure_falls_back_without_stopping_the_writer_and_recovers()
    {
        var chosen = Path.Combine(Path.GetTempPath(), "optimisarr-log-fail-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var host = await LogTestHost.CreateAsync(new(null, chosen, null, null));
            host.Say(7, "initial");
            await host.ReadAsync(7, chosen);

            // Replace the jobs directory with a file so writing fails synchronously inside the writer loop.
            Directory.Delete(chosen, true);
            await File.WriteAllTextAsync(chosen, "blocked");

            host.Say(7, "during failure");
            Assert.True(await host.Store.FlushAsync(TimeSpan.FromSeconds(10)));
            Assert.True(host.Store.Status().UsingFallback);
            Assert.Contains(await host.ReadAsync(7, host.DefaultFolder), entry => entry.Text == "during failure");

            File.Delete(chosen);
            await host.Store.RecheckFolderAsync(default);
            host.Say(8, "after recovery");
            Assert.Contains(await host.ReadAsync(8, chosen), entry => entry.Text == "after recovery");
        }
        finally
        {
            if (Directory.Exists(chosen)) Directory.Delete(chosen, true);
            else if (File.Exists(chosen)) File.Delete(chosen);
        }
    }

    [Fact]
    public async Task A_readable_but_unwritable_chosen_folder_falls_back_preserving_attempt_and_merges_on_recovery()
    {
        if (OperatingSystem.IsWindows()) return;
        var chosen = Path.Combine(Path.GetTempPath(), "optimisarr-log-ro-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var host = await LogTestHost.CreateAsync(new(null, chosen, null, null));
            var enqueued = DateTimeOffset.UtcNow;
            var jobId = await host.AddJobAsync(JobStatus.Completed, enqueued);
            host.Store.Begin(jobId, enqueued, isNew: true);
            host.Say(jobId, "attempt two before full disk", attempt: 2);
            await host.ReadAsync(jobId, chosen);

            // Make the existing log and directories read-only (0444 / 0555) so the old log stays
            // readable, matching a full volume, while any new write fails.
            var logPath = LogFiles.JobFile(chosen, jobId);
            var jobsDir = LogFiles.JobDirectory(chosen);
            var serverDir = LogFiles.ServerDirectory(chosen);
            File.SetUnixFileMode(logPath, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            File.SetUnixFileMode(jobsDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            File.SetUnixFileMode(serverDir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            try
            {
                host.Say(jobId, "during outage");
                Assert.True(await host.Store.FlushAsync(TimeSpan.FromSeconds(10)));
                Assert.True(host.Store.Status().UsingFallback);
                Assert.False(host.Store.Status().Unavailable);

                var fallbackEntries = await host.ReadAsync(jobId, host.DefaultFolder);
                var fallbackEntry = Assert.Single(fallbackEntries);
                Assert.Equal("during outage", fallbackEntry.Text);
                Assert.Equal(2, fallbackEntry.Attempt);
            }
            finally
            {
                File.SetUnixFileMode(jobsDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(serverDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(logPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            await host.Housekeeping.RunAsync(default);
            Assert.False(host.Store.Status().UsingFallback);
            var merged = await host.ReadAsync(jobId, chosen);
            Assert.Equal(["attempt two before full disk", "during outage"], merged.Select(e => e.Text));
            Assert.All(merged, e => Assert.Equal(2, e.Attempt));
            Assert.False(File.Exists(LogFiles.JobFile(host.DefaultFolder, jobId)));
        }
        finally
        {
            if (Directory.Exists(chosen)) Directory.Delete(chosen, true);
        }
    }

    [Fact]
    public async Task An_empty_target_file_does_not_block_recovery_from_fallback()
    {
        var chosen = Path.Combine(Path.GetTempPath(), "optimisarr-log-empty-target-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var host = await LogTestHost.CreateAsync(new(null, chosen, null, null));
            var enqueued = DateTimeOffset.UtcNow;
            var jobId = await host.AddJobAsync(JobStatus.Completed, enqueued);
            Directory.CreateDirectory(LogFiles.JobDirectory(chosen));
            Directory.CreateDirectory(LogFiles.JobDirectory(host.DefaultFolder));
            // Simulate a 0-byte target left when ENOSPC happened right after file creation.
            await File.WriteAllBytesAsync(LogFiles.JobFile(chosen, jobId), []);
            await File.WriteAllLinesAsync(LogFiles.JobFile(host.DefaultFolder, jobId),
            [
                JobLogFormat.Header(jobId, enqueued),
                JobLogFormat.Serialize(new(enqueued.AddSeconds(1), 1, "Server", JobLogLevel.Info, JobLogKind.Step, "x", "recovered line"))
            ]);

            await host.Housekeeping.RunAsync(default);

            Assert.Equal(["recovered line"], (await host.ReadAsync(jobId, chosen)).Select(e => e.Text));
            Assert.False(File.Exists(LogFiles.JobFile(host.DefaultFolder, jobId)));
        }
        finally
        {
            if (Directory.Exists(chosen)) Directory.Delete(chosen, true);
        }
    }
}
