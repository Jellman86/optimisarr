using Optimisarr.Sidecar.Core.Session;
using Optimisarr.Sidecar.Service;

namespace Optimisarr.Sidecar.Core.Tests;

public sealed class MonitorTests
{
    [Fact]
    public void Local_monitor_never_exposes_query_tokens_or_fragments() =>
        Assert.Equal("https://server.test/base", MonitorProtocol.PublicServerAddress("https://server.test/base?token=secret#private"));

    [Fact]
    public async Task Native_pipe_pause_and_resume_only_change_claiming_and_return_no_secrets()
    {
        if (!OperatingSystem.IsWindows()) return;
        var session = new SidecarSession(new SidecarClient(new HttpClient()), new InMemoryCredentialStore(),
            _ => throw new InvalidOperationException("Must not probe"), () => null, Task.Delay);
        foreach (var command in new byte[] { MonitorProtocol.Pause, MonitorProtocol.Read,
            MonitorProtocol.ReadPreview, MonitorProtocol.EndPreview, MonitorProtocol.Resume, 255 })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var name = "Optimisarr-test-" + Guid.NewGuid().ToString("N");
            using var pipe = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1,
                System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            var serve = Task.Run(async () =>
            {
                if (!OperatingSystem.IsWindows()) return;
                await pipe.WaitForConnectionAsync(timeout.Token);
                await MonitorServer.ExchangeAsync(pipe, session, _ => new MonitorSnapshot("Test", "Connected", "Ready", session.IsPaused,
                    "http://test", null, null, [], null, "test"), timeout.Token);
                pipe.Disconnect();
            });
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            await client.ConnectAsync(timeout.Token);
            await client.WriteAsync(new[] { command }, timeout.Token);
            if (command == 255) { await serve; Assert.False(session.IsPaused); continue; }
            var header = new byte[4];
            await client.ReadExactlyAsync(header, timeout.Token);
            var responseBytes = new byte[BitConverter.ToInt32(header)];
            await client.ReadExactlyAsync(responseBytes, timeout.Token);
            await client.WriteAsync(new byte[] { 0 }, timeout.Token);
            await serve;
            var response = System.Text.Encoding.UTF8.GetString(responseBytes);
            Assert.DoesNotContain("Credential", response);
            var snapshot = System.Text.Json.JsonSerializer.Deserialize<MonitorSnapshot>(response)!;
            Assert.Equal(command != MonitorProtocol.Resume, snapshot.Paused);
        }
    }

    [Fact]
    public void Monitor_pipe_grants_interactive_access_but_denies_network_tokens()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var pipe = MonitorServer.CreatePipe("Optimisarr-acl-test-" + Guid.NewGuid().ToString("N"));
        var rules = System.IO.Pipes.PipesAclExtensions.GetAccessControl(pipe).GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier));
        var entries = rules.Cast<System.IO.Pipes.PipeAccessRule>().ToArray();
        Assert.Contains(entries, r => OperatingSystem.IsWindows() && r.IdentityReference.Value == "S-1-5-2" && r.AccessControlType == System.Security.AccessControl.AccessControlType.Deny);
        Assert.Contains(entries, r => OperatingSystem.IsWindows() && r.IdentityReference.Value == "S-1-5-4" && r.AccessControlType == System.Security.AccessControl.AccessControlType.Allow);
    }

    [Fact]
    public void Disconnection_clears_live_figures_and_does_not_claim_the_worker_is_idle()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", new MachineLoad(0.5, 0.6), 100, [], null, "test"));
        Assert.Equal("50%", model.Cpu);
        model.Disconnect("No local connection");
        Assert.Equal("—", model.Cpu);
        Assert.Equal("—", model.Free);
        Assert.False(model.Available);
        Assert.False(model.Working);
        Assert.Equal("Worker not connected", model.Title);
    }

    [Theory]
    [InlineData("Working", 1, false, false, "Working", "live")]
    [InlineData("Connected", 0, false, false, "Ready", "live")]
    [InlineData("Connected", 0, true, false, "Paused", "warn")]
    [InlineData("Connected", 0, false, true, "Shutdown armed", "warn")]
    [InlineData("Unreachable", 0, false, false, "No server", "warn")]
    [InlineData("Unpaired", 0, false, false, "Not paired", "info")]
    [InlineData("Faulted", 0, false, false, "Needs attention", "bad")]
    [InlineData("Stopped", 0, false, false, "Stopped", "warn")]
    public void The_status_chip_uses_the_wording_and_tone_shared_with_the_Mac(
        string state, int jobs, bool paused, bool shutdown, string label, string tone)
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        MonitorJob[] running = jobs > 0 ? [new MonitorJob(7, "Film", "hevc_nvenc", RemoteStage.Encoding, 1)] : [];
        model.Update(new MonitorSnapshot("PC", state, "", paused, "http://test", null, null, running, null, "test",
            ShutdownArmed: shutdown));
        Assert.Equal(label, model.State);
        Assert.Equal(tone, model.StateTone);
    }

    [Fact]
    public void A_worker_the_tray_cannot_reach_is_a_fault_rather_than_a_quiet_state()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Disconnect("No local connection");
        Assert.Equal("Worker offline", model.State);
        Assert.Equal("bad", model.StateTone);
    }

    [Theory]
    [InlineData("Connected", true)]
    [InlineData("Working", true)]
    [InlineData("Unreachable", false)]
    [InlineData("Unpaired", false)]
    [InlineData("Stopped", false)]
    [InlineData("Faulted", false)]
    public void The_indicator_is_filled_only_while_the_server_is_connected(string state, bool connected)
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        Assert.False(model.Connected);
        model.Update(new MonitorSnapshot("PC", state, "", false, "http://test", null, null, [], null, "test"));
        Assert.Equal(connected, model.Connected);
        model.Disconnect("Offline");
        Assert.False(model.Connected);
    }

    [Fact]
    public void Losing_the_server_mid_job_keeps_the_explanation_in_the_warning_tone()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Unreachable", "Cannot reach the server", false, "http://test", null, null,
            [new MonitorJob(7, "Film", "hevc_nvenc", RemoteStage.Encoding, 1)], null, "test"));
        Assert.Equal("Working", model.State);
        Assert.False(model.Connected);
        Assert.Equal("warn", model.StatusDetailTone);
        model.Update(model.Snapshot! with { State = "Faulted", Jobs = [] });
        Assert.Equal("bad", model.StatusDetailTone);
    }

    [Fact]
    public void Load_meters_show_bounded_readings_and_disappear_when_there_is_none()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Connected", "", false, "http://test", new MachineLoad(0, 1.4), null, [], null, "test"));
        Assert.True(model.HasCpu);
        Assert.Equal(0, model.CpuPercent);
        Assert.True(model.HasGpu);
        Assert.Equal(100, model.GpuPercent);

        model.Update(model.Snapshot! with { Load = new MachineLoad(0.18, double.NaN) });
        Assert.Equal(18, model.CpuPercent, 6);
        Assert.False(model.HasGpu);
        Assert.Equal(0, model.GpuPercent);

        model.Disconnect("Offline");
        Assert.False(model.HasCpu);
        Assert.Equal(0, model.CpuPercent);
    }

    [Theory]
    [InlineData(RemoteStage.Encoding, "encoding")]
    [InlineData(RemoteStage.Measuring, "checking")]
    [InlineData(RemoteStage.FetchingSource, "transfer")]
    [InlineData(RemoteStage.Delivering, "transfer")]
    public void The_progress_colour_follows_the_stage_named_beside_it(RemoteStage stage, string tone)
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Working", "", false, "http://test", null, null,
            [new MonitorJob(7, "Film", "hevc_nvenc", stage, null)], null, "test"));
        Assert.Equal(tone, model.ProgressTone);
    }

    [Theory]
    [InlineData(RemoteStage.Encoding, 751d, "0:12:31 encoded")]
    [InlineData(RemoteStage.Measuring, null, "Measuring quality")]
    [InlineData(RemoteStage.FetchingSource, null, "")]
    public void The_line_under_the_progress_bar_matches_the_Mac(RemoteStage stage, double? seconds, string expected)
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Working", "", false, "http://test", null, null,
            [new MonitorJob(7, "Film", "hevc_nvenc", stage, seconds)], null, "test"));
        Assert.Equal(expected, model.ProgressText);
        Assert.Equal(expected.Length > 0, model.ShowProgressText);
    }

    [Fact]
    public void An_idle_card_shows_no_picture_box_and_a_video_job_does()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Connected", "", false, "http://test", null, null, [], null, "test"));
        Assert.False(model.ShowThumbnail);
        Assert.Equal(0, model.PreviewColumnWidth);
        model.Update(new MonitorSnapshot("PC", "Working", "", false, "http://test", null, null,
            [new MonitorJob(7, "Film", "hevc_nvenc", RemoteStage.Encoding, 1)], null, "test"));
        Assert.True(model.ShowThumbnail);
        model.Disconnect("Offline");
        Assert.False(model.ShowThumbnail);
    }

    [Theory]
    [InlineData(459_561_500_672L, "428 GB")]
    [InlineData(5_368_709_120L, "5.0 GB")]
    public void Free_space_is_written_as_the_Mac_writes_it(long bytes, string expected)
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Connected", "", false, "http://test", null, bytes, [], null, "test"));
        Assert.Equal(expected, model.Free);
    }

    [Fact]
    public void An_older_worker_says_so_and_offers_the_release_page()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "0.2.14",
            UpdateVersion: "0.2.15", UpdateUrl: "https://github.com/Jellman86/optimisarr/releases/tag/v0.2.15"));

        Assert.True(model.UpdateAvailable);
        Assert.Contains("0.2.15", model.UpdateText);
        Assert.Equal("https://github.com/Jellman86/optimisarr/releases/tag/v0.2.15", model.UpdateReleasePage!.AbsoluteUri);

        // A current worker, or a link that is not the project's releases, shows nothing.
        model.Update(new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "0.2.15"));
        Assert.False(model.UpdateAvailable);
        model.Update(new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "0.2.14",
            UpdateVersion: "0.2.15", UpdateUrl: "https://example.com/evil"));
        Assert.False(model.UpdateAvailable);
        Assert.Null(model.UpdateReleasePage);
    }

    [Fact]
    public void A_server_connection_failure_is_not_presented_as_ready_for_work()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Unreachable", "Cannot reach the server", false, "http://test", null, null, [], null, "test"));
        Assert.Equal("No server", model.State);
        Assert.Equal("warn", model.StateTone);
        Assert.Equal("Worker needs attention", model.Title);
        Assert.Contains("Cannot reach", model.Stage);
    }

    [Fact]
    public void Armed_shutdown_explains_upload_and_exposes_cancel_without_promising_new_work()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Working", "Returning", false, "http://test", null, null,
            [new MonitorJob(7, "Film", "hevc_nvenc", RemoteStage.Delivering, null)], null, "test",
            ShutdownArmed: true, ShutdownDetail: "Waiting for 1 job", ShutdownSeconds: null));
        Assert.Equal("Shutdown armed", model.State);
        Assert.Equal("warn", model.StateTone);
        Assert.Contains("upload", model.ShutdownDetail);
        Assert.Equal("Cancel shutdown", model.ShutdownLabel);
        Assert.False(model.CanPause);
        Assert.True(model.CanArmShutdown);
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://user:secret@server.test")]
    [InlineData("")]
    public void Monitor_never_opens_non_web_or_credential_bearing_addresses(string address) =>
        Assert.Null(MonitorProtocol.ServerUri(address));

    [Fact]
    public void Bare_server_address_is_a_web_url() =>
        Assert.Equal("http://server:8787/", MonitorProtocol.ServerUri("server:8787")!.AbsoluteUri);

    [Fact]
    public void Finished_jobs_leave_the_active_list_and_keep_the_outcome()
    {
        var monitor = new WorkerMonitor();
        monitor.Observe(new MonitorJob(7, "Film", "hevc_nvenc", RemoteStage.Encoding, 12));
        var previous = monitor.Read();
        monitor.Complete(7, "Returned to server");
        Assert.Single(previous.Jobs);
        Assert.Empty(monitor.Read().Jobs);
        Assert.Contains("Returned", monitor.Read().Last);
    }

    [Fact]
    public void Preview_frames_are_bounded_job_scoped_and_only_exposed_to_an_active_viewer()
    {
        var now = DateTimeOffset.UtcNow;
        var monitor = new WorkerMonitor(() => now);
        monitor.Observe(new MonitorJob(7, "First", "hevc_nvenc", RemoteStage.Encoding, 12));
        monitor.Observe(new MonitorJob(8, "Second", "hevc_nvenc", RemoteStage.Encoding, 13));
        byte[] first = [0xff, 0xd8, 7, 0xff, 0xd9];
        byte[] second = [0xff, 0xd8, 8, 0xff, 0xd9];
        Assert.False(monitor.WantsPreviews);
        Assert.False(monitor.PublishPreview(7, first));
        monitor.RequestPreviews();
        Assert.True(monitor.WantsPreviews);
        Assert.True(monitor.PublishPreview(7, first));
        Assert.True(monitor.PublishPreview(8, second));
        Assert.False(monitor.PublishPreview(9, first));
        Assert.False(monitor.PublishPreview(7, new byte[MonitorProtocol.MaximumPreviewBytes + 1]));
        Assert.All(monitor.Read().Jobs, job => Assert.Null(job.PreviewJpeg));
        var jobs = monitor.Read(includePreviews: true).Jobs;
        Assert.Equal(first, jobs[0].PreviewJpeg);
        Assert.Equal(second, jobs[1].PreviewJpeg);
        monitor.Complete(7, "Delivered");
        Assert.Single(monitor.Read(includePreviews: true).Jobs);
        Assert.Equal(second, monitor.Read(includePreviews: true).Jobs[0].PreviewJpeg);
        now += TimeSpan.FromSeconds(6);
        Assert.False(monitor.WantsPreviews);
        monitor.RequestPreviews();
        Assert.Null(monitor.Read(includePreviews: true).Jobs[0].PreviewJpeg);
        monitor.EndPreviews();
        Assert.False(monitor.WantsPreviews);
    }

    [Fact]
    public void Compact_monitor_never_carries_an_old_titles_frame_into_a_new_job()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        byte[] first = [0xff, 0xd8, 7, 0xff, 0xd9];
        byte[] second = [0xff, 0xd8, 8, 0xff, 0xd9];
        MonitorSnapshot WithJobs(params MonitorJob[] jobs) => new("PC", "Working", "Ready", false,
            "http://test", null, null, jobs, null, "test");
        model.Update(WithJobs(new MonitorJob(7, "First", "hevc_nvenc", RemoteStage.Encoding, 1, first),
            new MonitorJob(8, "Second", "hevc_nvenc", RemoteStage.Encoding, 2, second)));
        Assert.Equal(first, model.Preview);
        Assert.Equal(second, model.Jobs[1].PreviewJpeg);
        Assert.Equal("Job #7 · Encoding · 0:00:01 encoded", model.JobRows[0].Caption);
        Assert.Equal(second, model.JobRows[1].PreviewJpeg);
        model.Update(WithJobs(new MonitorJob(8, "Second", "hevc_nvenc", RemoteStage.Encoding, 3, second)));
        Assert.Equal(second, model.Preview);
        model.Update(WithJobs(new MonitorJob(9, "Third", "hevc_nvenc", RemoteStage.Encoding, 0)));
        Assert.Null(model.Preview);
        Assert.True(model.PreviewMissing);
        Assert.Equal("Third", model.JobRows[0].Title);
        Assert.Null(model.JobRows[0].PreviewJpeg);
        model.Update(WithJobs(new MonitorJob(8, "Second", "hevc_nvenc", RemoteStage.Encoding, 4, second)));
        model.ClearPreviews();
        Assert.Null(model.Preview);
        Assert.Null(model.Jobs[0].PreviewJpeg);
        model.Disconnect("Offline");
        Assert.Empty(model.Jobs);
    }

    [Fact]
    public void Preview_payload_stays_within_the_local_pipe_limit_even_with_more_jobs_than_preview_slots()
    {
        var monitor = new WorkerMonitor();
        monitor.RequestPreviews();
        for (var id = 1; id <= 6; id++)
        {
            monitor.Observe(new MonitorJob(id, $"Synthetic job {id}", "hevc_nvenc", RemoteStage.Encoding, id));
            var frame = new byte[MonitorProtocol.MaximumPreviewBytes];
            frame[0] = frame[^2] = 0xff;
            frame[1] = 0xd8;
            frame[^1] = 0xd9;
            Assert.Equal(id <= MonitorProtocol.MaximumPreviewJobs, monitor.PublishPreview(id, frame));
        }
        var (jobs, _) = monitor.Read(includePreviews: true);
        Assert.Equal(MonitorProtocol.MaximumPreviewJobs, jobs.Count(job => job.PreviewJpeg is not null));
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new MonitorSnapshot(
            "PC", "Working", "Ready", false, "http://test", null, null, jobs, null, "test"));
        Assert.True(bytes.Length < MonitorProtocol.MaximumResponseBytes);
    }

    [Fact]
    public void Artwork_is_bounded_job_scoped_viewer_gated_and_preferred_as_card_backdrop()
    {
        var monitor = new WorkerMonitor();
        monitor.Observe(new MonitorJob(7, "First", "hevc_nvenc", RemoteStage.Encoding, 12));
        byte[] jpegArt = [0xff, 0xd8, 0xff, 0xe0, 1, 2, 3, 4, 5, 6, 0xff, 0xd9];
        byte[] preview = [0xff, 0xd8, 9, 0xff, 0xd9];
        Assert.False(monitor.PublishArtwork(7, [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0a, 0x0b, 0x0c]));
        var oversized = new byte[MonitorProtocol.MaximumArtworkBytes + 1];
        oversized[0] = oversized[^2] = 0xff;
        oversized[1] = 0xd8;
        oversized[^1] = 0xd9;
        Assert.False(monitor.PublishArtwork(7, oversized));
        Assert.True(monitor.PublishArtwork(7, jpegArt));
        Assert.Null(monitor.Read(includePreviews: false).Jobs[0].ArtworkBytes);
        Assert.Equal(jpegArt, monitor.Read(includePreviews: true).Jobs[0].ArtworkBytes);

        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Working", "Ready", false, "http://test", null, null,
            [new MonitorJob(7, "First", "hevc_nvenc", RemoteStage.Encoding, 12, preview, ArtworkBytes: jpegArt)], null, "test"));
        Assert.Equal(jpegArt, model.CardBackdrop);
        Assert.True(model.HasCardBackdrop);

        model.Update(new MonitorSnapshot("PC", "Working", "Ready", false, "http://test", null, null,
            [new MonitorJob(7, "First", "hevc_nvenc", RemoteStage.Encoding, 12, preview)], null, "test"));
        Assert.Equal(preview, model.CardBackdrop);

        model.ClearPreviews();
        Assert.Null(model.Artwork);
        Assert.Null(model.CardBackdrop);
        Assert.False(model.HasCardBackdrop);

        monitor.Complete(7, "Delivered");
        Assert.Empty(monitor.Read(includePreviews: true).Jobs);
    }

    [Fact]
    public void Preview_and_artwork_payloads_stay_within_the_local_pipe_limit()
    {
        var monitor = new WorkerMonitor();
        monitor.RequestPreviews();
        for (var id = 1; id <= 6; id++)
        {
            monitor.Observe(new MonitorJob(id, $"Synthetic job {id}", "hevc_nvenc", RemoteStage.Encoding, id));
            var frame = new byte[MonitorProtocol.MaximumPreviewBytes];
            frame[0] = frame[^2] = 0xff;
            frame[1] = 0xd8;
            frame[^1] = 0xd9;
            var art = new byte[MonitorProtocol.MaximumArtworkBytes];
            art[0] = art[^2] = 0xff;
            art[1] = 0xd8;
            art[^1] = 0xd9;
            Assert.Equal(id <= MonitorProtocol.MaximumPreviewJobs, monitor.PublishPreview(id, frame));
            Assert.Equal(id <= MonitorProtocol.MaximumPreviewJobs, monitor.PublishArtwork(id, art));
        }
        var (jobs, _) = monitor.Read(includePreviews: true);
        Assert.Equal(MonitorProtocol.MaximumPreviewJobs, jobs.Count(job => job.ArtworkBytes is not null));
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new MonitorSnapshot(
            "PC", "Working", "Ready", false, "http://test", null, null, jobs, null, "test"));
        Assert.True(bytes.Length < MonitorProtocol.MaximumResponseBytes);
    }

    [Fact]
    public void Preferences_view_model_shows_active_work_folder_concurrency_and_refusal_reasons()
    {
        var model = new Optimisarr.Sidecar.Tray.MonitorViewModel();
        model.Update(new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "test",
            WorkLocation: @"D:\OptimisarrWork", MaxConcurrency: 3));

        Assert.Equal(@"D:\OptimisarrWork", model.WorkLocation);
        Assert.False(model.HasWorkLocationProblem);
        Assert.Equal("3 jobs at once", model.ConcurrencySummary);
        Assert.False(model.HasConcurrencyProblem);

        model.Update(new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "test",
            WorkLocation: null,
            WorkLocationProblem: "The work folder is owned by somebody else.",
            MaxConcurrency: 1,
            ConcurrencyProblem: "The concurrency file is not trusted."));

        Assert.Equal("Refused (no jobs taken)", model.WorkLocation);
        Assert.True(model.HasWorkLocationProblem);
        Assert.Contains("owned by somebody else", model.WorkLocationProblem);
        Assert.Equal("1 job at once", model.ConcurrencySummary);
        Assert.True(model.HasConcurrencyProblem);
        Assert.Contains("not trusted", model.ConcurrencyProblem);

        model.Disconnect("Offline");
        Assert.Equal("Unavailable", model.WorkLocation);
        Assert.Equal("Unavailable", model.ConcurrencySummary);
        Assert.False(model.HasWorkLocationProblem);
        Assert.False(model.HasConcurrencyProblem);
    }

    [Fact]
    public void Settings_apply_feedback_reports_applied_only_when_restarted_worker_accepts_both_settings()
    {
        var accepted = new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "test",
            WorkLocation: @"D:\OptimisarrWork", MaxConcurrency: 2);

        var outcome = SettingsApplyFeedback.Evaluate(accepted, @"d:\OptimisarrWork\", 2);

        Assert.True(outcome.Succeeded);
        Assert.StartsWith("Applied.", outcome.Message);
        Assert.Contains(@"D:\OptimisarrWork", outcome.Message);
        Assert.Contains("2", outcome.Message);
    }

    [Fact]
    public void Settings_apply_feedback_never_claims_applied_when_work_folder_is_refused_or_concurrency_falls_back()
    {
        var refusedWork = new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "test",
            WorkLocation: @"D:\OptimisarrWork",
            WorkLocationProblem: "The folder is owned by another user.",
            MaxConcurrency: 2);
        var workOutcome = SettingsApplyFeedback.Evaluate(refusedWork, @"D:\OptimisarrWork", 2);
        Assert.False(workOutcome.Succeeded);
        Assert.DoesNotContain("Applied", workOutcome.Message);
        Assert.Contains("refused the work folder", workOutcome.Message);
        Assert.Contains("owned by another user", workOutcome.Message);

        var fallbackConcurrency = new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "test",
            WorkLocation: @"D:\OptimisarrWork",
            MaxConcurrency: 1,
            ConcurrencyProblem: "The concurrency file is a link.");
        var concurrencyOutcome = SettingsApplyFeedback.Evaluate(fallbackConcurrency, @"D:\OptimisarrWork", 3);
        Assert.False(concurrencyOutcome.Succeeded);
        Assert.DoesNotContain("Applied", concurrencyOutcome.Message);
        Assert.Contains("fell back to 1", concurrencyOutcome.Message);
        Assert.Contains("concurrency file is a link", concurrencyOutcome.Message);

        var mismatched = new MonitorSnapshot("PC", "Connected", "Ready", false, "http://test", null, null, [], null, "test",
            WorkLocation: @"C:\OptimisarrWork", MaxConcurrency: 1);
        var mismatchOutcome = SettingsApplyFeedback.Evaluate(mismatched, @"D:\OptimisarrWork", 2);
        Assert.False(mismatchOutcome.Succeeded);
        Assert.DoesNotContain("Applied", mismatchOutcome.Message);
        Assert.Contains(@"C:\OptimisarrWork", mismatchOutcome.Message);

        var unreadable = SettingsApplyFeedback.Evaluate(null, @"D:\OptimisarrWork", 2);
        Assert.False(unreadable.Succeeded);
        Assert.DoesNotContain("Applied", unreadable.Message);
        Assert.Contains("could not read back", unreadable.Message);
    }
}
