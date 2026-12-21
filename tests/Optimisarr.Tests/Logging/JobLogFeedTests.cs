using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Optimisarr.Api.Logging;
using Optimisarr.Core.Logging;
using Optimisarr.Core.Tools;

namespace Optimisarr.Tests.Logging;

public sealed class JobLogFeedTests
{
    private static ProcessStartInfo Command(params string[] arguments)
    {
        var command = new ProcessStartInfo("/usr/bin/ffmpeg");
        foreach (var argument in arguments) command.ArgumentList.Add(argument);
        return command;
    }

    private static async Task SetLevelAsync(LogTestHost host, LogDetail level) =>
        await host.Settings.SaveAsync(new(level, null, null, null), default);

    [Fact]
    public async Task Normal_stays_quiet_about_commands_that_work()
    {
        await using var host = await LogTestHost.CreateAsync();
        using (host.Store.EnterJob(1))
        using (var run = ToolTrace.Start(Command("-i", "a.mkv"))) { run.Line("frame=1"); run.Completed(0, "fine"); }

        Assert.Empty(await host.ReadAsync(1));
    }

    [Fact]
    public async Task Normal_explains_a_command_that_failed()
    {
        await using var host = await LogTestHost.CreateAsync();
        using (host.Store.EnterJob(1))
        using (var run = ToolTrace.Start(Command("-i", "it's here.mkv"))) { run.Line("No such filter"); run.Completed(8); }

        var lines = await host.ReadAsync(1);
        Assert.Equal("ffmpeg -i 'it'\\''s here.mkv'", lines[0].Text);
        Assert.Equal((JobLogKind.Output, "No such filter"), (lines[1].Kind, lines[1].Text));
        Assert.StartsWith("ffmpeg exited with code 8 after ", lines[2].Text);
        Assert.All(lines, line => Assert.False(line.IsProblem));
    }

    [Fact]
    public async Task Verbose_records_every_command_and_one_that_was_stopped()
    {
        await using var host = await LogTestHost.CreateAsync();
        await SetLevelAsync(host, LogDetail.Verbose);
        using (host.Store.EnterJob(1))
        {
            using (var run = ToolTrace.Start(Command("-version"))) run.Completed(0, "said", "reported");
            using (var run = ToolTrace.Start(Command("-i", "b.mkv"))) run.Line("frame=1");
        }

        var texts = (await host.ReadAsync(1)).Select(line => line.Text).ToArray();
        Assert.Equal(["ffmpeg -version", "said", "reported"], texts[..3]);
        Assert.StartsWith("ffmpeg finished in ", texts[3]);
        Assert.Equal(["ffmpeg -i b.mkv", "frame=1"], texts[4..6]);
        Assert.StartsWith("ffmpeg was stopped after ", texts[6]);
    }

    [Fact]
    public async Task Changing_the_level_takes_effect_while_a_command_is_running()
    {
        await using var host = await LogTestHost.CreateAsync();
        using (host.Store.EnterJob(1))
        using (var run = ToolTrace.Start(Command("-i", "a.mkv")))
        {
            run.Line("before");
            await SetLevelAsync(host, LogDetail.Verbose);
            run.Line("after");
            run.Completed(0);
        }

        Assert.Equal(["ffmpeg -i a.mkv", "before", "after"], (await host.ReadAsync(1)).Select(line => line.Text).Take(3));
    }

    [Fact]
    public async Task Commands_run_outside_a_job_are_not_recorded()
    {
        await using var host = await LogTestHost.CreateAsync();
        using (host.Store.EnterJob(1)) { }
        using (var run = ToolTrace.Start(Command("-version"))) run.Completed(1);

        Assert.Empty(await host.ReadAsync(1));
        Assert.Null(JobLogScope.JobId);
    }

    [Fact]
    public async Task A_message_that_names_a_job_goes_to_its_log_and_the_rest_to_the_server_log()
    {
        await using var host = await LogTestHost.CreateAsync();
        using var provider = new LogFileLoggerProvider(host.Settings);
        provider.WriteTo(host.Store);
        var logger = provider.CreateLogger("Optimisarr.Api.Queue.QueueDispatcher");

        logger.LogWarning("Job {JobId}: hardware decode failed", 7);
        logger.LogInformation("Queue is empty");
        logger.LogDebug("Job {JobId}: a detail", 7);
        using (host.Store.EnterJob(7)) logger.LogError(new IOException("disk gone"), "Could not write the tags");

        var lines = await host.ReadAsync(7);
        Assert.Equal(["Hardware decode failed", "Could not write the tags: disk gone"], lines.Select(line => line.Text));
        Assert.Equal([JobLogLevel.Warning, JobLogLevel.Error], lines.Select(line => line.Level));
        var server = Assert.Single(LogReader.Read(host.Store.ServerFiles(), new()).Entries);
        Assert.Equal(("QueueDispatcher", "Queue is empty"), (server.Source, server.Text));
    }

    [Fact]
    public async Task Verbose_adds_the_servers_own_debug_messages_but_not_other_libraries()
    {
        await using var host = await LogTestHost.CreateAsync();
        await SetLevelAsync(host, LogDetail.Verbose);
        using var provider = new LogFileLoggerProvider(host.Settings);

        Assert.True(provider.CreateLogger("Optimisarr.Api.Queue").IsEnabled(LogLevel.Debug));
        Assert.False(provider.CreateLogger("Microsoft.EntityFrameworkCore").IsEnabled(LogLevel.Debug));
        Assert.False(provider.CreateLogger(typeof(JobLogStore).FullName!).IsEnabled(LogLevel.Error));
    }

    [Fact]
    public async Task A_message_repeated_every_few_seconds_is_written_once()
    {
        await using var host = await LogTestHost.CreateAsync();
        for (var i = 0; i < 3; i++) host.Say(1, "Waiting for the file to stop being hardlinked");
        host.Say(1, "Replaced");

        Assert.Equal(2, (await host.ReadAsync(1)).Count);
    }
}
