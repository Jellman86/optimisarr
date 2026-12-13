using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public class FramePairingTests
{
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
            ["-nostdin", "-v", "error", "-hwaccel", "qsv", "-hwaccel_output_format", "qsv", "-i", "/media/a.mkv",
             "-map", "0:V:0", "-fps_mode", "passthrough", "-f", "null", "-progress", "pipe:1", "-nostats", "-"],
            FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.Qsv));
        Assert.Equal(["-hwaccel", "cuda", "-hwaccel_output_format", "cuda"],
            FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.Cuda)!.Skip(3).Take(4));
        Assert.Equal(["-hwaccel", "vaapi", "-hwaccel_device", "/dev/dri/renderD128", "-hwaccel_output_format", "vaapi"],
            FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.Vaapi)!.Skip(3).Take(6));
    }

    [Fact]
    public void A_job_without_a_gpu_path_has_no_hardware_count()
    {
        Assert.Null(FramePairing.HardwareCountArguments("/media/a.mkv", VmafAcceleration.None));
    }

    [Theory]
    [InlineData("frame=120\nprogress=continue\nframe=34046\nprogress=end\n", 34046)]
    [InlineData("frame=120\nprogress=continue\n", null)]
    [InlineData("progress=end\n", null)]
    [InlineData("frame=N/A\nprogress=end\n", null)]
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
                .CountDecodedFramesAsync("/media/a.mkv", CancellationToken.None, VmafAcceleration.Qsv);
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
                .CountDecodedFramesAsync("/media/a.mkv", CancellationToken.None, VmafAcceleration.Qsv);
            Assert.Equal(42965, count);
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
            var ffmpeg = Tool(root, "ffmpeg", "print('frame=42964\\nprogress=end')");
            var ffprobe = Tool(root, "ffprobe", "print('42965')");
            var (source, candidate) = await new TimestampIntegrityCheck(ffprobe, ffmpeg)
                .CountSourceAndCandidateAsync("/media/a.mkv", "/work/a.mkv", VmafAcceleration.Qsv, CancellationToken.None);
            Assert.Equal(42965, source);
            Assert.Equal(42964, candidate);
        }
        finally { Directory.Delete(root, true); }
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
