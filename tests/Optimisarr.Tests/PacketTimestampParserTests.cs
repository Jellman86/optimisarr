using Optimisarr.Core.Verification;

namespace Optimisarr.Tests;

public sealed class PacketTimestampParserTests
{
    [Fact]
    public void Earlier_decode_span_does_not_extend_the_last_presented_picture()
    {
        const string csv = """
        1371.370000,1275.899625,95.470375
        1397.020625,1396.853792,0.041708
        1396.937208,1396.937208,0.041708
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(3, integrity.TimestampCount);
        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Equal(1397.062333, integrity.LastPresentationSeconds!.Value, precision: 6);
    }

    [Fact]
    public void A_genuinely_extended_final_picture_keeps_its_full_duration()
    {
        var integrity = PacketTimestampParser.Parse("0,0,1\n1,1,1\n2,2,5");

        Assert.Equal(7, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void Repeated_final_presentation_time_keeps_the_longest_final_duration()
    {
        var integrity = PacketTimestampParser.Parse("0,0,1\n2,1,0.01\n2,2,0.04\n1,3,9");

        Assert.Equal(2.04, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void Nonfinite_timestamps_are_not_successful_packet_evidence()
    {
        var integrity = PacketTimestampParser.Parse("NaN,Infinity,N/A\nInfinity,NaN,0.04");

        Assert.Equal(0, integrity.TimestampCount);
        Assert.Null(integrity.LastPresentationSeconds);
    }

    // ffprobe emits "pts_time,dts_time,duration_time" per packet at -of csv=p=0.
    [Fact]
    public void A_strictly_increasing_stream_has_no_regressions()
    {
        const string csv = """
        0.000000,0.000000
        0.041708,0.041708
        0.083417,0.083417
        0.125125,0.125125
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(4, integrity.TimestampCount);
        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Null(integrity.FirstRegressionDetail);
        Assert.Equal(0.125125, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void Equal_consecutive_decode_timestamps_are_not_a_regression()
    {
        // Decode timestamps may repeat; only a backward step is a real container fault.
        const string csv = """
        0.000000,0.000000
        0.041708,0.041708
        0.041708,0.041708
        0.083417,0.083417
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(0, integrity.NonMonotonicCount);
    }

    [Fact]
    public void Reordered_presentation_times_are_not_a_decode_regression()
    {
        // With B-frames the PTS column re-orders while DTS stays monotonic; only DTS
        // monotonicity is judged, and the latest PTS is tracked for the tail check.
        const string csv = """
        0.000000,0.000000
        0.125125,0.041708
        0.041708,0.083417
        0.083417,0.125125
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Equal(0.125125, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void A_backward_decode_step_is_counted_and_described()
    {
        const string csv = """
        0.000000,0.000000
        0.083417,0.083417
        0.041708,0.041708
        0.125125,0.125125
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(1, integrity.NonMonotonicCount);
        Assert.Contains("0.041708", integrity.FirstRegressionDetail);
        Assert.Contains("0.083417", integrity.FirstRegressionDetail);
    }

    [Fact]
    public void Several_regressions_are_all_counted_but_only_the_first_is_described()
    {
        const string csv = """
        0.000000,0.000000
        0.083417,0.083417
        0.041708,0.041708
        0.200000,0.200000
        0.150000,0.150000
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(2, integrity.NonMonotonicCount);
        Assert.Contains("0.041708", integrity.FirstRegressionDetail);
    }

    [Fact]
    public void Missing_decode_timestamps_are_skipped_without_breaking_monotonicity()
    {
        // An "N/A" DTS carries no decode order; it must not read as a jump back to zero,
        // and a present PTS on that packet still counts toward the latest presentation.
        const string csv = """
        0.000000,0.000000
        0.041708,0.041708
        0.083417,N/A
        0.125125,0.083417
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Equal(0.125125, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void Presentation_only_packets_still_provide_a_measured_timeline()
    {
        const string csv = """
        12.000000,N/A,0.020000
        12.020000,N/A,0.020000
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(2, integrity.TimestampCount);
        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Equal(12.04, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void Last_presentation_is_the_maximum_pts_not_the_final_line()
    {
        const string csv = """
        0.000000,0.000000
        0.200000,0.083417
        0.100000,0.125125
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(0.200000, integrity.LastPresentationSeconds);
    }

    [Fact]
    public void Last_presentation_includes_the_final_packets_duration()
    {
        const string csv = """
        0.000000,0.000000,0.041708
        0.041708,0.041708,0.041708
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(0.083416, integrity.LastPresentationSeconds);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Empty_input_is_a_clean_zero_count(string? csv)
    {
        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(0, integrity.TimestampCount);
        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Null(integrity.FirstRegressionDetail);
        Assert.Null(integrity.LastPresentationSeconds);
    }

    [Fact]
    public async Task Packet_stream_can_be_measured_incrementally_without_buffering_the_whole_file()
    {
        using var stream = new GeneratedPacketReader(100_000);
        var integrity = await PacketTimestampParser.ParseAsync(stream, CancellationToken.None);

        Assert.Equal(100_000, integrity.TimestampCount);
        Assert.Equal(0, integrity.NonMonotonicCount);
        Assert.Equal(4000.0, integrity.LastPresentationSeconds);
        Assert.Equal(100_000, stream.LinesRead);
    }

    [Fact]
    public void Incremental_scan_preserves_decode_order_across_read_boundaries()
    {
        var scan = new PacketTimestampAccumulator();
        scan.AddLine("0.000000,0.000000,0.040000");
        scan.AddLine("0.120000,0.040000,0.040000");
        scan.AddLine("0.040000,0.080000,0.040000");
        scan.AddLine("0.080000,0.060000,0.040000");

        var integrity = scan.Result;
        Assert.Equal(4, integrity.TimestampCount);
        Assert.Equal(1, integrity.NonMonotonicCount);
        Assert.Equal(0.16, integrity.LastPresentationSeconds);
        Assert.Equal(0.0, integrity.FirstPresentationSeconds);
        Assert.Contains("0.08", integrity.FirstRegressionDetail);
    }

    [Fact]
    public void Tracks_earliest_packet_timestamp_for_padded_decode_only_avi_streams()
    {
        const string csv = """
        N/A,2.200000,0.040000
        N/A,2.240000,0.040000
        N/A,2.280000,0.040000
        """;

        var integrity = PacketTimestampParser.Parse(csv);

        Assert.Equal(2.20, integrity.FirstPresentationSeconds!.Value, precision: 6);
        Assert.Equal(2.20, VerificationEvaluator.EffectiveSourceStreamStart(0.0, integrity.FirstPresentationSeconds)!.Value, precision: 6);
        // Normal files starting at 0.04s stay untouched.
        Assert.Equal(0.0, VerificationEvaluator.EffectiveSourceStreamStart(0.0, 0.04)!.Value, precision: 6);
        // Files whose header already carries a real non-zero start time keep the header value.
        Assert.Equal(0.5, VerificationEvaluator.EffectiveSourceStreamStart(0.5, 2.20)!.Value, precision: 6);
    }

    [Fact]
    public void Presentation_timestamps_are_sorted_when_collected_and_omitted_by_default()
    {
        const string csv = """
        0.042000,0.000000,0.042000
        0.167000,0.042000,0.042000
        0.083000,0.083000,0.042000
        0.125000,0.125000,0.042000
        """;

        Assert.Null(PacketTimestampParser.Parse(csv).SortedPresentationTimestamps);

        var collected = PacketTimestampParser.Parse(csv, collectPresentationTimestamps: true);
        Assert.Equal([0.042, 0.083, 0.125, 0.167], collected.SortedPresentationTimestamps);
        Assert.False(collected.HasMissingPresentationTimestamp);
    }

    [Fact]
    public void Any_missing_or_nonfinite_presentation_timestamp_discards_the_collected_list()
    {
        const string missingPts = """
        0.000000,0.000000,0.040000
        N/A,0.040000,0.040000
        0.080000,0.080000,0.040000
        """;
        const string nonFinitePts = """
        0.000000,0.000000,0.040000
        NaN,0.040000,0.040000
        """;

        var missing = PacketTimestampParser.Parse(missingPts, collectPresentationTimestamps: true);
        var nonFinite = PacketTimestampParser.Parse(nonFinitePts, collectPresentationTimestamps: true);
        Assert.Null(missing.SortedPresentationTimestamps);
        Assert.True(missing.HasMissingPresentationTimestamp);
        Assert.Null(nonFinite.SortedPresentationTimestamps);
        Assert.True(nonFinite.HasMissingPresentationTimestamp);
    }

    [PosixFact]
    public async Task Source_timestamp_collection_rejects_missing_stored_pts_hidden_by_genpts()
    {
        var root = Path.Combine(Path.GetTempPath(), "optimisarr-genpts-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "vfw.mkv");
            File.WriteAllText(source, "dummy");
            var logPath = Path.Combine(root, "calls.log");
            var ffprobe = Path.Combine(root, "ffprobe");
            File.WriteAllText(ffprobe, TestPython.Shebang + $"""
                import pathlib, sys
                args = sys.argv[1:]
                has_genpts = '+genpts' in args
                with pathlib.Path({System.Text.Json.JsonSerializer.Serialize(logPath)}).open('a') as f:
                    f.write('genpts\n' if has_genpts else 'raw\n')
                if has_genpts:
                    print('0.000000,0.000000,0.040000')
                    print('0.040000,0.040000,0.040000')
                else:
                    print('0.000000,0.000000,0.040000')
                    print('N/A,0.040000,0.040000')
                """);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(ffprobe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var result = await new TimestampIntegrityCheck(ffprobe)
                .CheckSourceAsync(source, collectPresentationTimestamps: true, CancellationToken.None);

            // Tail/sync checks still receive the +genpts timeline, while exact seeking is blocked.
            Assert.True(result.Measured);
            Assert.Equal(0.08, result.LastPresentationSeconds!.Value, precision: 6);
            Assert.Null(result.SortedPresentationTimestamps);
            Assert.Equal(["raw", "genpts"], File.ReadAllLines(logPath));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Packet_stream_stops_reading_when_cancelled()
    {
        using var stream = new GeneratedPacketReader(100_000);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await PacketTimestampParser.ParseAsync(stream, cancellation.Token));
        Assert.Equal(0, stream.LinesRead);
    }

    private sealed class GeneratedPacketReader(int count) : StringReader(string.Empty)
    {
        public int LinesRead { get; private set; }

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LinesRead >= count) return ValueTask.FromResult<string?>(null);
            var seconds = LinesRead++ * 0.04;
            var line = FormattableString.Invariant($"{seconds:0.000000},{seconds:0.000000},0.040000");
            return ValueTask.FromResult<string?>(line);
        }
    }
}
