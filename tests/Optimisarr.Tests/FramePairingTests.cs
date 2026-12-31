using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public class FramePairingTests
{
    // Long enough for a busy machine to start Python, and shorter than the steady count takes in all.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(2);

    [Fact]
    public void Frames_are_paired_by_number_only_when_both_files_hold_the_same_number()
    {
        Assert.True(FramePairing.Applies(34_046, 34_046));
        // A frame lost in the encode moves every later frame number, so the timestamps stay the
        // better guide.
        Assert.False(FramePairing.Applies(34_046, 34_045));
        Assert.False(FramePairing.Applies(null, 34_046));
        Assert.False(FramePairing.Applies(34_046, null));
        Assert.False(FramePairing.Applies(0, 0));
    }

    [Fact]
    public void A_count_decodes_the_moving_picture_stream_on_four_threads_instead_of_counting_packets()
    {
        Assert.Equal(
            ["-v", "error", "-threads", "4", "-select_streams", "V:0", "-count_frames",
             "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", "/media/a.mkv"],
            FramePairing.CountArguments("/media/a.mkv"));
    }

    [Theory]
    [InlineData("34046\n", 34046)]
    [InlineData("34046,\n", 34046)]
    // FFmpeg 7 and 8 print a transport stream's video once for its programme and once for itself.
    [InlineData("34046\n\n34046\n", 34046)]
    [InlineData("34046\r\n\r\n34046\r\n34046\r\n", 34046)]
    [InlineData("34046\n\n34045\n", null)]
    [InlineData("34046\n\nN/A\n", null)]
    [InlineData("", null)]
    [InlineData("N/A", null)]
    [InlineData("-3", null)]
    public void A_count_is_read_from_ffprobe_output(string output, int? expected)
    {
        Assert.Equal(expected, FramePairing.ParseCount(output));
    }

    [Theory]
    [InlineData("[0:v]trim=start_frame=33358:end_frame=34379,settb=AVTB[d]", 37635, true)]
    [InlineData("[0:v]trim=start_frame=36435:end_frame=37635,settb=AVTB[d]", 37635, true)]
    [InlineData("[0:v]trim=start_frame=37635:end_frame=37635,settb=AVTB[d]", 37635, false)]
    [InlineData("[0:v]trim=start_frame=39171:end_frame=40370,settb=AVTB[d]", 37635, false)]
    [InlineData("[0:v]settb=AVTB,setpts=N*41708[d]", 10, true)]
    public void A_frame_window_fits_only_when_it_ends_within_the_counted_frames(string filter, int frames, bool fits)
    {
        Assert.Equal(fits, FramePairing.FitsWithin(["-nostdin", "-lavfi", filter, "-f", "null", "-"], frames));
    }

    [Fact]
    public void A_hardware_count_decodes_on_the_jobs_gpu_without_retiming_frames()
    {
        Assert.Equal(
            [
                "-nostdin", "-v", "error", "-xerror",
                "-init_hw_device", "qsv=hw",
                "-hwaccel", "qsv", "-hwaccel_output_format", "qsv", "-hwaccel_device", "hw",
                "-extra_hw_frames", "16",
                "-i", "/media/a.mkv",
                "-map", "0:V:0",
                "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
                "-f", "null", "-progress", "pipe:1", "-nostats", "-",
            ],
            FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.Qsv));

        Assert.Equal(
            [
                "-nostdin", "-v", "error", "-xerror",
                "-hwaccel", "cuda", "-hwaccel_output_format", "cuda",
                "-i", "/media/a.mkv",
                "-map", "0:V:0",
                "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
                "-f", "null", "-progress", "pipe:1", "-nostats", "-",
            ],
            FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.Cuda));

        Assert.Equal(
            [
                "-nostdin", "-v", "error", "-xerror",
                "-vaapi_device", "/dev/dri/renderD128",
                "-hwaccel", "vaapi", "-hwaccel_output_format", "vaapi", "-hwaccel_device", "/dev/dri/renderD128",
                "-extra_hw_frames", "16",
                "-i", "/media/a.mkv",
                "-map", "0:V:0",
                "-fps_mode:v", "passthrough", "-enc_time_base:v", "demux",
                "-f", "null", "-progress", "pipe:1", "-nostats", "-",
            ],
            FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.Vaapi));
    }

    [Fact]
    public void A_job_without_a_gpu_path_has_no_hardware_count()
    {
        Assert.Null(FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.None));
    }

    [Theory]
    [InlineData("frame=120\nprogress=continue\nframe=34046\nprogress=end\n", 34046)]
    [InlineData("frame=34046\ndrop_frames=0\ndup_frames=0\nprogress=end\n", 34046)]
    [InlineData("frame=120\nprogress=continue\n", null)]
    [InlineData("progress=end\n", null)]
    [InlineData("frame=N/A\nprogress=end\n", null)]
    [InlineData("frame=0\nprogress=end\n", null)]
    [InlineData("frame=34046\ndrop_frames=1\nprogress=end\n", null)]
    [InlineData("frame=34046\ndup_frames=2\nprogress=end\n", null)]
    [InlineData("frame=34046\nframe=N/A\nprogress=end\n", null)]
    public void A_hardware_count_is_read_only_from_a_finished_progress_report(string output, int? expected)
    {
        Assert.Equal(expected, FramePairing.ParseProgressCount(output));
    }

    [PosixFact]
    public async Task A_failed_hardware_count_falls_back_to_ffprobe()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ffmpeg = Tool(root, "ffmpeg", "import sys; sys.stderr.write('Device creation failed\\n'); sys.exit(1)");
            var ffprobe = Tool(root, "ffprobe", "print('34046')");
            var count = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(34046, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task A_hardware_count_with_stderr_error_on_exit_zero_falls_back_to_ffprobe()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ffmpeg = Tool(root, "ffmpeg",
                "import sys\n" +
                "sys.stderr.write('[hevc @ 0x1] Could not find ref with POC 4\\n')\n" +
                "print('frame=42965\\nprogress=end')\n");
            var ffprobe = Tool(root, "ffprobe", "print('34046')");
            var count = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(34046, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task Intel_driver_start_up_messages_do_not_discard_a_hardware_count()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // libva prints these by default, whatever ffmpeg's own log level is.
            var ffmpeg = Tool(root, "ffmpeg",
                "import os, sys\n" +
                "if int(os.environ.get('LIBVA_MESSAGING_LEVEL', '2')) >= 2:\n" +
                "    sys.stderr.write('libva info: VA-API version 1.23.0\\nlibva info: va_openDriver() returns 0\\n')\n" +
                "print('frame=42965\\nprogress=end')\n");
            var ffprobe = Tool(root, "ffprobe", "print('34046')");
            var count = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(42965, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixTheory]
    [InlineData("frame=0\\nprogress=end")]
    [InlineData("frame=42965\\nprogress=continue")]
    [InlineData("frame=42965\\ndrop_frames=1\\nprogress=end")]
    [InlineData("frame=42965\\ndup_frames=1\\nprogress=end")]
    public async Task An_incomplete_or_zero_hardware_count_on_exit_zero_falls_back_to_ffprobe(string stdoutLiteral)
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ffmpeg = Tool(root, "ffmpeg", $"print('{stdoutLiteral}')");
            var ffprobe = Tool(root, "ffprobe", "print('34046')");
            var count = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(34046, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task A_hardware_count_is_used_when_the_gpu_decodes()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ffmpeg = Tool(root, "ffmpeg", "print('frame=42965\\nprogress=end')");
            var ffprobe = Tool(root, "ffprobe", "import sys; sys.exit(1)");
            var count = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(42965, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task A_stalled_hardware_count_is_killed_and_falls_back_to_ffprobe()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var pidFile = Path.Combine(root, "ffmpeg.pid");
            var finishedFile = Path.Combine(root, "ffmpeg.finished");
            var ffmpeg = Tool(root, "ffmpeg",
                "import os, sys, time\n" +
                $"with open({PyStr(pidFile)}, 'w') as f:\n" +
                "    f.write(str(os.getpid()))\n" +
                "sys.stdout.write('frame=0\\nprogress=continue\\n')\n" +
                "sys.stdout.flush()\n" +
                "time.sleep(10)\n" +
                $"open({PyStr(finishedFile)}, 'w').close()\n");
            var ffprobe = Tool(root, "ffprobe", "print('34046')");
            var check = new TimestampIntegrityCheck(ffprobe, ffmpeg, StallTimeout);

            var count = await check.CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);

            Assert.Equal(34046, count);
            Assert.True(File.Exists(pidFile));
            var pid = int.Parse(File.ReadAllText(pidFile).Trim());
            Assert.False(IsProcessAlive(pid), $"Stalled ffmpeg process {pid} should have been killed and reaped.");
            Assert.False(File.Exists(finishedFile), "The stalled ffmpeg ran to its own end instead of being killed.");
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task An_advancing_hardware_count_renews_the_stall_watchdog()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var ffmpeg = Tool(root, "ffmpeg",
                "import sys, time\n" +
                "for frame in (100, 200, 300, 400, 500):\n" +
                "    sys.stdout.write(f'frame={frame}\\nprogress=continue\\n')\n" +
                "    sys.stdout.flush()\n" +
                "    time.sleep(0.5)\n" +
                "sys.stdout.write('frame=500\\nprogress=end\\n')\n" +
                "sys.stdout.flush()\n");
            var ffprobe = Tool(root, "ffprobe", "import sys; sys.exit(1)");
            var check = new TimestampIntegrityCheck(ffprobe, ffmpeg, StallTimeout);

            var count = await check.CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);

            Assert.Equal(500, count);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task Cancelling_mid_hardware_count_throws_and_does_not_invoke_fallback_ffprobe()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var startedMarker = Path.Combine(root, "ffmpeg-started");
            var ffprobeMarker = Path.Combine(root, "ffprobe-ran");
            var ffmpeg = Tool(root, "ffmpeg",
                "import sys, time\n" +
                $"open({PyStr(startedMarker)}, 'w').write('started')\n" +
                "sys.stdout.write('frame=10\\nprogress=continue\\n')\n" +
                "sys.stdout.flush()\n" +
                "time.sleep(30)\n");
            var ffprobe = Tool(root, "ffprobe",
                $"open({PyStr(ffprobeMarker)}, 'w').write('ran')\n" +
                "print('34046')\n");
            var check = new TimestampIntegrityCheck(ffprobe, ffmpeg, TimeSpan.FromSeconds(30));

            using var cts = new CancellationTokenSource();
            var counting = check.CountCandidateDecodedFramesAsync("/work/a.mkv", VmafAcceleration.Qsv, cts.Token);

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!File.Exists(startedMarker) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
            Assert.True(File.Exists(startedMarker), "Fake ffmpeg did not start in time.");

            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => counting);
            Assert.False(File.Exists(ffprobeMarker), "Fallback ffprobe must not run when cancellation was requested.");
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task The_source_is_counted_on_the_cpu_even_when_the_job_decodes_on_the_gpu()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // A GPU that lost a picture during the encode loses it again while counting; only the CPU sees it.
            var ffmpeg = Tool(root, "ffmpeg",
                "import sys\n" +
                "assert '/work/a.mkv' in sys.argv and '/media/a.mkv' not in sys.argv, f'unexpected ffmpeg args: {sys.argv}'\n" +
                "print('frame=42964\\nprogress=end')\n");
            var ffprobe = Tool(root, "ffprobe",
                "import sys\n" +
                "assert '/media/a.mkv' in sys.argv and '/work/a.mkv' not in sys.argv, f'unexpected ffprobe args: {sys.argv}'\n" +
                "print('42965')\n");
            var (source, candidate) = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountSourceAndCandidateAsync("/media/a.mkv", "/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(42965, source);
            Assert.Equal(42964, candidate);
        }
        finally { Directory.Delete(root, true); }
    }

    [PosixFact]
    public async Task CountSourceAndCandidateAsync_with_no_acceleration_runs_sequentially()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-frame-count-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var eventsLog = Path.Combine(root, "events.log");
            var ffmpeg = Tool(root, "ffmpeg", "import sys; sys.exit(99)");
            var ffprobe = Tool(root, "ffprobe",
                "import sys, time\n" +
                "target = sys.argv[-1]\n" +
                $"with open({PyStr(eventsLog)}, 'a') as f: f.write(f'start:{{target}}\\n')\n" +
                "if target == '/media/a.mkv':\n" +
                "    time.sleep(0.15)\n" +
                $"with open({PyStr(eventsLog)}, 'a') as f: f.write(f'end:{{target}}\\n')\n" +
                "print('1000' if target == '/media/a.mkv' else '1000')\n");

            var (source, candidate) = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountSourceAndCandidateAsync("/media/a.mkv", "/work/a.mkv", VmafAcceleration.None, CancellationToken.None);

            Assert.Equal(1000, source);
            Assert.Equal(1000, candidate);
            Assert.Equal(
                ["start:/media/a.mkv", "end:/media/a.mkv", "start:/work/a.mkv", "end:/work/a.mkv"],
                File.ReadAllLines(eventsLog));
        }
        finally { Directory.Delete(root, true); }
    }

    private static string PyStr(string value) =>
        "'" + value.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var existing = System.Diagnostics.Process.GetProcessById(pid);
            return !existing.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string Tool(string root, string name, string script)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, TestPython.Shebang + script + "\n");
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }
}
