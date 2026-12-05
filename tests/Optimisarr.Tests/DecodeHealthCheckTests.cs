using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class DecodeHealthCheckTests
{
    [Fact]
    public void Decode_preserves_demuxer_clock_and_every_picture_without_repairing_input_timestamps()
    {
        var arguments = DecodeHealthCheck.BuildArguments("candidate ' [字幕].mkv");
        Assert.Contains("candidate ' [字幕].mkv", arguments);
        Assert.Contains("-map", arguments);
        Assert.Contains("0:V?", arguments);
        Assert.Contains("0:a?", arguments);
        var fps = Array.IndexOf(arguments, "-fps_mode:v");
        Assert.True(fps >= 0);
        Assert.Equal("passthrough", arguments[fps + 1]);
        var clock = Array.IndexOf(arguments, "-enc_time_base:v");
        Assert.True(clock >= 0);
        Assert.Equal("demux", arguments[clock + 1]);
        Assert.DoesNotContain("-r", arguments);
        Assert.DoesNotContain("-fflags", arguments);
        Assert.DoesNotContain("-err_detect", arguments);
        Assert.DoesNotContain("-ss", arguments);
        Assert.DoesNotContain("-t", arguments);
        Assert.Equal(new[] { "-f", "null", "-" }, arguments[^3..]);
    }

    [Fact]
    public void Decode_flushes_null_muxer_immediately_instead_of_buffering_interleave_delta()
    {
        var arguments = DecodeHealthCheck.BuildArguments("movie.mkv");
        var delta = Array.IndexOf(arguments, "-max_interleave_delta");
        var format = Array.IndexOf(arguments, "-f");
        Assert.True(delta >= 0 && delta < format, "max_interleave_delta must precede -f null");
        Assert.Equal("1", arguments[delta + 1]);
    }

    [Fact]
    public void Progress_tracker_counts_advancing_frames_even_when_out_time_is_pinned()
    {
        var tracker = new DecodeProgressTracker();

        Assert.True(tracker.Observe("out_time=00:00:00.000000"));
        Assert.False(tracker.Observe("out_time=00:00:00.000000"));
        Assert.False(tracker.Observe("frame=0"));
        Assert.True(tracker.Observe("frame=1"));
        Assert.False(tracker.Observe("frame=1"));
        Assert.False(tracker.Observe("frame=-1"));
        Assert.False(tracker.Observe("frame=N/A"));
        Assert.True(tracker.Observe("frame=  42"));
        Assert.True(tracker.Observe("frame=512"));
        Assert.False(tracker.Observe("out_time=N/A"));
        Assert.True(tracker.Observe("frame=1024"));
    }

    [Fact]
    public void Progress_tracker_still_tracks_out_time_for_audio_without_frames()
    {
        var tracker = new DecodeProgressTracker();

        Assert.True(tracker.Observe("out_time=00:00:01.500000"));
        Assert.False(tracker.Observe("out_time=00:00:01.500000"));
        Assert.True(tracker.Observe("out_time=00:00:03.000000"));
    }
}
