using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// What this machine will and will not run.
///
/// <para>The server decides what to encode; it does not get to name files here. This sidecar ran
/// whatever it was sent until now, as LocalSystem, while the macOS one has enforced this contract
/// since it was written.</para>
/// </summary>
public sealed class AssignmentCommandTests
{
    private static readonly string[] Ordinary =
    [
        "-y", "-progress", "pipe:1", "-nostats", "-fflags", "+genpts",
        "-i", "{{input}}", "-map", "0", "-c:v:0", "hevc_nvenc", "-cq", "24",
        "-c:a", "aac", "-c:s", "copy", "-metadata", "optimisarr=0.2.12", "{{output}}.mkv",
    ];

    private static CommandRefusal? Refuse(IReadOnlyList<string> arguments, string extension = "mkv") =>
        AssignmentCommand.Refuse(arguments, extension);

    [Theory]
    [InlineData("0.391", true)]
    [InlineData("0", true)]
    [InlineData("86400", true)]
    [InlineData("86401", false)]
    [InlineData("NaN", false)]
    [InlineData("Infinity", false)]
    [InlineData("-0.04", false)]
    public void Only_a_bounded_nonnegative_input_timestamp_shift_is_accepted(string mode, bool accepted)
    {
        var args = Ordinary[..^1].Concat(new[] { "-itsoffset", mode, Ordinary[^1] }).ToArray();
        Assert.Equal(accepted, Refuse(args) is null);
    }

    [Theory]
    [InlineData("tv", "mp4")]
    [InlineData("pc", "mp4")]
    [InlineData("tv", "mkv")]
    [InlineData("pc", "mkv")]
    public void Actual_server_H264_range_commands_fit_the_advertised_sidecar_contract(string range, string extension)
    {
        var spec = new Optimisarr.Core.Queue.TranscodeSpec("{{input}}", "{{output}}." + extension,
            "h264", 18, "p4", false) { SourceColorRange = range };
        var arguments = Optimisarr.Core.Queue.FfmpegCommandBuilder.Build(spec, videoEncoder: "h264_nvenc");

        Assert.Null(Refuse(arguments, extension));
        Assert.True(WorkerProtocol.Maximum >= Optimisarr.Core.Workers.WorkerProtocol.MinimumForEncodeCommand(arguments));
    }

    [Theory]
    [InlineData("tv", "0")]
    [InlineData("pc", "1")]
    public void Declared_primary_H264_range_options_are_accepted(string range, string flag)
    {
        Assert.Null(Refuse(["-i", "{{input}}", "-c:v:0", "h264_nvenc",
            "-color_range:v:0", range, "-bsf:v:0", "h264_metadata=video_full_range_flag=" + flag, "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("-color_range:v:0", "unknown")]
    [InlineData("-color_range:v:0", "tv:pc")]
    [InlineData("-bsf:v:0", "h264_metadata=video_full_range_flag=2")]
    [InlineData("-bsf:v:0", "h264_metadata=video_full_range_flag=0,trace_headers")]
    [InlineData("-bsf:v:0", "h264_metadata=sei_user_data=anything")]
    [InlineData("-bsf:v", "h264_metadata=video_full_range_flag=0")]
    public void Range_support_does_not_allow_other_bitstream_actions(string option, string value)
    {
        Assert.NotNull(Refuse(["-i", "{{input}}", option, value, "{{output}}.mkv"]));
    }

    [Fact]
    public void Indexed_subtitle_codec_overrides_are_accepted()
    {
        Assert.Null(Refuse(["-i", "{{input}}", "-c:s:0", "ass", "-c:s:12", "copy", "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("-c:s:-1")]
    [InlineData("-c:s:0/../../tmp")]
    [InlineData("-c:s:0?foo")]
    [InlineData("-c:s:9999999999999999")]
    public void Malformed_subtitle_stream_specifiers_are_refused(string token)
    {
        Assert.NotNull(Refuse(["-i", "{{input}}", token, "ass", "{{output}}.mkv"]));
    }

    [Fact]
    public void Per_soundtrack_bitrates_are_accepted()
    {
        Assert.Null(Refuse(["-i", "{{input}}", "-c:a", "aac", "-b:a:0", "96k", "-b:a:7", "160k", "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("-b:a:8", "96k")]
    [InlineData("-b:a:-1", "96k")]
    [InlineData("-b:a:01", "96k")]
    [InlineData("-b:a:0", "96")]
    [InlineData("-b:a:0", "0096k")]
    [InlineData("-b:a:0", "4k")]
    [InlineData("-b:a:0", "9000k")]
    [InlineData("-b:a:0", "96k/../x")]
    public void Malformed_soundtrack_bitrates_are_refused(string token, string value)
    {
        Assert.NotNull(Refuse(["-i", "{{input}}", "-c:a", "aac", token, value, "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("libx265")]
    [InlineData("hevc_nvenc")]
    [InlineData("hevc_qsv")]
    [InlineData("av1_qsv")]
    [InlineData("hevc_amf")]
    [InlineData("h264_amf")]
    public void A_server_command_with_a_keyframe_interval_fits_the_advertised_contract(string encoder)
    {
        var spec = new Optimisarr.Core.Queue.TranscodeSpec("{{input}}", "{{output}}.mkv", "hevc", 22, "medium", false)
            { KeyframeIntervalFrames = 240 };
        var arguments = Optimisarr.Core.Queue.FfmpegCommandBuilder.Build(spec, videoEncoder: encoder);

        Assert.Contains("-g", arguments);
        Assert.Null(Refuse(arguments));
        Assert.True(WorkerProtocol.Maximum >= Optimisarr.Core.Workers.WorkerProtocol.MinimumForEncodeCommand(arguments));
    }

    public static TheoryData<string, string> EveryEncoder() => new()
    {
        { "h264", "libx264" }, { "hevc", "libx265" }, { "av1", "libsvtav1" },
        { "h264", "h264_nvenc" }, { "hevc", "hevc_nvenc" }, { "av1", "av1_nvenc" },
        { "h264", "h264_qsv" }, { "hevc", "hevc_qsv" }, { "av1", "av1_qsv" },
        { "h264", "h264_amf" }, { "hevc", "hevc_amf" },
    };

    [Theory]
    [MemberData(nameof(EveryEncoder))]
    public void Every_tuning_the_server_can_set_fits_the_advertised_contract(string codec, string encoder)
    {
        foreach (var tune in Enum.GetValues<Optimisarr.Core.Queue.ContentTune>())
        {
            var spec = new Optimisarr.Core.Queue.TranscodeSpec("{{input}}", "{{output}}.mkv", codec, 24, null, false)
            {
                KeyframeIntervalFrames = 240,
                Tuning = new(tune, MaxBitrateKbps: 20_000, MinBitrateKbps: 500, StrongerAdaptiveQuantisation: true)
            };
            var arguments = Optimisarr.Core.Queue.FfmpegCommandBuilder.Build(spec, videoEncoder: encoder);

            Assert.Null(Refuse(arguments));
            Assert.True(WorkerProtocol.Maximum >= Optimisarr.Core.Workers.WorkerProtocol.MinimumForEncodeCommand(arguments));
        }
    }

    [Theory]
    [InlineData("enable-variance-boost=1:variance-boost-strength=3")]
    [InlineData("enable-variance-boost=1:variance-boost-strength=2:stats=out")]
    [InlineData("stats=out.log")]
    [InlineData("")]
    public void Only_the_SVT_AV1_parameters_the_server_sends_are_accepted(string parameters)
    {
        Assert.NotNull(Refuse(["-i", "{{input}}", "-c:v:0", "libsvtav1", "-svtav1-params", parameters, "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("240")]
    [InlineData("20000")]
    public void A_gop_length_within_the_server_bounds_is_accepted(string frames)
    {
        Assert.Null(Refuse(["-i", "{{input}}", "-c:v:0", "libx265", "-g", frames, "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("20001")]
    [InlineData("0240")]
    [InlineData("+240")]
    [InlineData("240.0")]
    [InlineData("1e3")]
    [InlineData("240/x")]
    public void A_gop_length_outside_the_server_bounds_is_refused(string frames)
    {
        Assert.NotNull(Refuse(["-i", "{{input}}", "-c:v:0", "libx265", "-g", frames, "{{output}}.mkv"]));
    }

    [Fact]
    public void The_command_the_server_actually_sends_is_accepted()
    {
        Assert.Null(Refuse(Ordinary));
    }

    [Fact]
    public void An_extension_written_with_a_dot_is_the_same_extension()
    {
        // The assignment carries "mkv" and the command carries ".mkv"; this machine sees both.
        Assert.Null(Refuse(Ordinary, ".mkv"));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\config\SAM")]
    [InlineData(@"\\fileserver\share\secrets.txt")]
    [InlineData("/etc/shadow")]
    [InlineData("~/.ssh/id_ed25519")]
    public void An_input_that_names_a_file_on_this_machine_is_refused(string path)
    {
        // The reason the contract exists. A server that asked for this would be reading whatever
        // LocalSystem can read, which on Windows is everything.
        string[] arguments = ["-i", path, "-c:v:0", "hevc_nvenc", "{{output}}.mkv"];

        var refusal = Refuse(arguments);

        Assert.NotNull(refusal);
        Assert.Contains("{{input}}", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_output_that_is_not_the_placeholder_is_refused()
    {
        // Writing over anything this machine can write. The output must be the token, last, with
        // the extension the server promised — the extension chooses the muxer and the subtitle
        // codec, so it is part of the contract rather than a worker's preference.
        string[] arguments = ["-i", "{{input}}", "-c:v:0", "hevc_nvenc", @"C:\Windows\System32\drivers\etc\hosts"];

        Assert.NotNull(Refuse(arguments));
    }

    [Fact]
    public void An_output_carrying_a_different_extension_than_promised_is_refused()
    {
        string[] arguments = ["-i", "{{input}}", "-c:v:0", "hevc_nvenc", "{{output}}.mp4"];

        var refusal = Refuse(arguments);

        Assert.NotNull(refusal);
        Assert.Contains("{{output}}.mkv", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_option_this_sidecar_does_not_know_is_refused_by_name()
    {
        // Rather than run it and find out. The token is named because the operator reading the log
        // needs to know what the server sent, not merely that something was refused — and because
        // an option the server legitimately starts emitting has to be added here deliberately.
        string[] arguments = ["-i", "{{input}}", "-vsync", "0", "{{output}}.mkv"];

        var refusal = Refuse(arguments);

        Assert.NotNull(refusal);
        Assert.Contains("-vsync", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_AMD_AMF_constant_quality_command_is_accepted()
    {
        // AMF exposes its constant-QP control as per-tier QP choices (-qp_i / -qp_p), distinct from
        // the single -qp / -cq of the other hardware encoders. The server emits them for the AMD
        // AMF encoder family; the sidecar has to agree before it will run the job.
        string[] arguments =
            ["-i", "{{input}}", "-c:v:0", "hevc_amf", "-rc", "cqp", "-qp_i", "24", "-qp_p", "24",
             "-c:a", "aac", "-c:s", "copy", "{{output}}.mkv"];

        Assert.Null(Refuse(arguments));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("24")]
    [InlineData("51")]
    public void An_AMD_AMF_quantiser_within_the_server_bounds_is_accepted(string qp)
    {
        Assert.Null(Refuse(["-i", "{{input}}", "-c:v:0", "hevc_amf", "-rc", "cqp", "-qp_i", qp, "-qp_p", qp, "{{output}}.mkv"]));
    }

    [Theory]
    [InlineData("-qp_i", "52")]
    [InlineData("-qp_p", "-1")]
    [InlineData("-qp_i", "024")]
    [InlineData("-qp_p", "+24")]
    [InlineData("-qp_i", "24.0")]
    [InlineData("-qp_p", "24:x")]
    public void An_AMD_AMF_quantiser_outside_the_server_bounds_is_refused(string option, string qp)
    {
        Assert.NotNull(Refuse(["-i", "{{input}}", "-c:v:0", "hevc_amf", "-rc", "cqp", option, qp, "{{output}}.mkv"]));
    }

    [Fact]
    public void The_AMD_AMF_command_the_server_builds_fits_the_advertised_contract()
    {
        var spec = new Optimisarr.Core.Queue.TranscodeSpec("{{input}}", "{{output}}.mkv", "hevc", 24, "quality", false);
        var arguments = Optimisarr.Core.Queue.FfmpegCommandBuilder.Build(spec, videoEncoder: "hevc_amf");

        Assert.Contains("-qp_i", arguments);
        Assert.Null(Refuse(arguments));
        Assert.True(WorkerProtocol.Maximum >= Optimisarr.Core.Workers.WorkerProtocol.MinimumForEncodeCommand(arguments));
    }

    [Fact]
    public void A_value_that_hides_a_windows_path_is_refused()
    {
        // The case this platform has and macOS does not: a backslash path is exactly what an
        // argument trying to name a file looks like here.
        string[] arguments =
            ["-i", "{{input}}", "-x265-params", @"stats=C:\Users\scott\pass.log", "{{output}}.mkv"];

        var refusal = Refuse(arguments);

        Assert.NotNull(refusal);
        Assert.Contains("names a path", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_filtergraph_escape_is_not_mistaken_for_a_path()
    {
        // The other half of that. A filter escapes a comma with a backslash, and the first real
        // capped encode on the other platform was refused wholesale for it.
        string[] arguments =
            ["-i", "{{input}}", "-filter:v:0", @"select=not(mod(round(t*60)\,2))", "{{output}}.mkv"];

        Assert.Null(Refuse(arguments));
    }

    [Theory]
    [InlineData(@"a\,b")]
    [InlineData(@"a\:b")]
    [InlineData(@"a\\b")]
    [InlineData(@"a\[b\]")]
    public void Every_character_a_filtergraph_escapes_stays_allowed(string value)
    {
        Assert.False(AssignmentCommand.HasPathLikeBackslash(value));
    }

    [Theory]
    [InlineData(@"C:\work")]
    [InlineData(@"..\..\secret")]
    [InlineData(@"ends with a trailing slash\")]
    public void Anything_else_after_a_backslash_reads_as_a_path(string value)
    {
        Assert.True(AssignmentCommand.HasPathLikeBackslash(value));
    }

    [Fact]
    public void A_hardware_decoder_this_platform_does_not_have_is_refused()
    {
        // The server names one only when this machine proved it. videotoolbox is the other
        // sidecar's, so a command carrying it was built for a different machine entirely.
        string[] arguments = ["-hwaccel", "videotoolbox", "-i", "{{input}}", "{{output}}.mkv"];

        var refusal = Refuse(arguments);

        Assert.NotNull(refusal);
        Assert.Contains("videotoolbox", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void The_decoders_this_platform_does_have_are_allowed()
    {
        foreach (var decoder in new[] { "cuda", "qsv", "d3d11va", "dxva2" })
        {
            Assert.Null(Refuse(["-hwaccel", decoder, "-i", "{{input}}", "{{output}}.mkv"]));
        }
    }

    [Fact]
    public void Two_inputs_are_refused_because_one_of_them_is_not_the_source()
    {
        string[] arguments = ["-i", "{{input}}", "-i", "{{input}}", "{{output}}.mkv"];

        var refusal = Refuse(arguments);

        Assert.NotNull(refusal);
        Assert.Contains("exactly one input", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void No_input_at_all_is_refused()
    {
        Assert.NotNull(Refuse(["-c:v:0", "hevc_nvenc", "{{output}}.mkv"]));
    }

    [Fact]
    public void An_option_left_without_its_value_is_refused()
    {
        // "-i {{output}}.mkv" would otherwise read the output as the input's value and pass.
        var refusal = Refuse(["-i", "{{input}}", "-cq", "{{output}}.mkv"]);

        Assert.NotNull(refusal);
        Assert.Contains("-cq", refusal!.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_command_is_refused_rather_than_run()
    {
        Assert.NotNull(Refuse([]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("mkv;rm -rf")]
    [InlineData(@"..\..\x")]
    [InlineData("averylongextension")]
    public void An_extension_that_is_not_a_plain_extension_is_refused(string extension)
    {
        Assert.NotNull(Refuse(Ordinary, extension));
    }
}
