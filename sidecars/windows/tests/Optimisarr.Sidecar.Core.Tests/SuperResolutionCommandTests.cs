using Optimisarr.Core.Domain;
using Optimisarr.Core.Queue;
using Optimisarr.Core.SuperResolution;
using Optimisarr.Core.Workers;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// Everything the server's builders can produce must run here, and nothing else may. A stage that names
/// a file, adds an output or carries an unknown option is refused before any process starts.
/// </summary>
public sealed class SuperResolutionCommandTests
{
    private static string? Refusal(RemoteSuperResolutionAssignment work, string encoder = "libx265", string extension = ".mkv") =>
        SuperResolutionCommand.Refuse(work, encoder, extension)?.Reason;

    public static TheoryData<string, string> Encoders()
    {
        var data = new TheoryData<string, string>();
        foreach (var encoder in new[] { "libx264", "libx265", "libsvtav1", "h264_nvenc", "hevc_nvenc", "av1_nvenc" })
            foreach (var extension in new[] { ".mkv", ".mp4" })
                data.Add(encoder, extension);
        return data;
    }

    [Theory]
    [MemberData(nameof(Encoders))]
    public void Every_command_the_server_builds_is_accepted(string encoder, string extension)
    {
        SuperResolutionColour[] colours =
        [
            SuperResolutionWork.Bt709,
            new("bt601", "tv", null, null, null),
            new("fcc", "pc", "bt470m", "iec61966-2-1", "fcc", RangeTagged: true),
            new("smpte240m", "tv", "smpte240m", "smpte240m", "smpte240m"),
        ];
        EncoderTuning[] tunings =
        [
            EncoderTuning.None,
            new(ContentTune.Animation, MaxBitrateKbps: 20_000, MinBitrateKbps: 500, StrongerAdaptiveQuantisation: true),
            new(ContentTune.Grain),
        ];

        foreach (var colour in colours)
        foreach (var tuning in tunings)
        foreach (var bitDepth in new[] { 8, 10 })
        foreach (var attachments in new[] { 0, 3 })
        foreach (var (start, shape, keyframes) in new (double, SampleAspectRatio?, int?)[] { (0, null, null), (-0.021, new(64, 45), 240), (1.5, new(1, 1), 1) })
        {
            var work = SuperResolutionWork.Plan(encoder, extension, attachments, start, bitDepth, colour, shape, tuning, keyframes, removeAudio: [1, 12]);
            Assert.Null(Refusal(work, encoder, extension));
        }
    }

    [Fact]
    public void Only_the_shared_decoder_may_read_the_source()
    {
        var work = SuperResolutionWork.Plan();
        IReadOnlyList<string> With(string from, string to) => [.. work.DecoderArguments.Select(argument => argument == from ? to : argument)];

        Assert.NotNull(Refusal(work with { DecoderArguments = With("{{input}}", "/etc/passwd") }));
        Assert.NotNull(Refusal(work with { DecoderArguments = With("-", "/tmp/frames.png") }));
        Assert.NotNull(Refusal(work with { DecoderArguments = [.. work.DecoderArguments, "/tmp/second-output.png"] }));
        Assert.NotNull(Refusal(work with { DecoderArguments = ["-report", .. work.DecoderArguments] }));
    }

    [Theory]
    [InlineData("-vf", "movie=/etc/passwd")]
    [InlineData("-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p,metadata=print:file=/tmp/x")]
    [InlineData("-vf", "scale=out_color_matrix=bt709:out_range=tv,format=yuv420p\n")]
    [InlineData("-x265-params", "stats=/tmp/x265.log")]
    [InlineData("-map", "0:v:1")]
    [InlineData("-c:a", "aac")]
    [InlineData("-metadata", "optimisarr=a\nb")]
    [InlineData("-metadata", "title=other")]
    [InlineData("-metadata", "optimisarr={{input}}")]
    [InlineData("-movflags", "faststart")]
    [InlineData("-dump_attachment:t", "fonts")]
    [InlineData("-passlogfile", "x")]
    [InlineData("-i", "/etc/passwd")]
    [InlineData("-f", "tee")]
    [InlineData("-g", "0")]
    [InlineData("-crf", "020")]
    public void The_encoder_accepts_only_known_options_with_known_values(string option, string value)
    {
        var work = SuperResolutionWork.Plan();
        // Replaces the option where the builder sent it, so the value is judged and not the repeat.
        var arguments = work.EncoderArguments.ToList();
        var at = arguments.LastIndexOf(option);
        if (at > arguments.IndexOf("-c:v:0")) arguments[at + 1] = value;
        else arguments.InsertRange(arguments.Count - 1, [option, value]);

        Assert.NotNull(Refusal(work with { EncoderArguments = arguments }));
    }

    [Fact]
    public void The_encoder_must_read_the_pictures_and_the_original_and_write_the_one_promised_file()
    {
        var work = SuperResolutionWork.Plan();
        var arguments = work.EncoderArguments;
        RemoteSuperResolutionAssignment With(params string[] changed) => work with { EncoderArguments = changed };

        Assert.NotNull(Refusal(With([.. arguments.Select(argument => argument == "{{input}}" ? "https://example.com/a" : argument)])));
        Assert.NotNull(Refusal(With([.. arguments.Select(argument => argument == "-" ? "/dev/video0" : argument)])));
        Assert.NotNull(Refusal(With([.. arguments.SkipLast(1), "/tmp/anywhere.mkv"])));
        Assert.NotNull(Refusal(With([.. arguments.SkipLast(1), "{{output}}.exe"])));
        Assert.NotNull(Refusal(With([.. arguments.SkipLast(1), "{{output}}/../x.mkv"])));
        Assert.NotNull(Refusal(With([.. arguments, "-y"])));
        Assert.NotNull(Refusal(With([.. arguments.SkipLast(1)])));
        Assert.NotNull(Refusal(With([.. arguments.SkipLast(1), "-crf", "20", arguments[^1]])));
        Assert.NotNull(Refusal(With("-hide_banner")));
        Assert.NotNull(Refusal(With("-hide_banner", "-nostdin", "-y", "-threads", "0", "-itsoffset")));
        Assert.NotNull(Refusal(With("-hide_banner", "-nostdin", "-y", "-threads", "0", "-f", "image2pipe", "-framerate")));
        Assert.NotNull(Refusal(work with { FrameRate = 25 }));
        Assert.NotNull(Refusal(work, encoder: "libx264"));
        Assert.NotNull(Refusal(work, encoder: "hevc_vaapi"));
        Assert.NotNull(Refusal(work, extension: ".mp4"));
        Assert.NotNull(Refusal(work, extension: "../mkv"));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("1e12")]
    [InlineData("soon")]
    public void A_start_time_outside_the_range_is_refused(string offset)
    {
        var work = SuperResolutionWork.Plan(videoStart: 1.5);
        Assert.Null(Refusal(work));
        Assert.NotNull(Refusal(work with { EncoderArguments = [.. work.EncoderArguments.Select(argument => argument == "1.5" ? offset : argument)] }));
    }

    [Fact]
    public void The_attachment_copy_is_exactly_the_shared_one()
    {
        var work = SuperResolutionWork.Plan(attachments: 2);
        Assert.Null(Refusal(work));

        var finish = work.Finish!;
        Assert.NotNull(Refusal(work with { Finish = finish with { Arguments = [.. finish.Arguments.SkipLast(1), "/tmp/other.mkv"] } }));
        Assert.NotNull(Refusal(work with { Finish = finish with { Arguments = [.. finish.Arguments.Take(3), "-i", "/etc/passwd", .. finish.Arguments.Skip(5)] } }));
        // The encoder writes the video pass only when a copy follows it.
        Assert.NotNull(Refusal(work with { Finish = null }));
    }

    [Fact]
    public void A_super_resolution_assignment_is_accepted_only_as_a_whole()
    {
        var assignment = SuperResolutionWork.Assignment();
        Assert.Null(assignment.RefuseMediaContract());

        Assert.NotNull((assignment with { VideoEncoder = "hevc_qsv" }).RefuseMediaContract());
        Assert.NotNull((assignment with { SourceBytes = 14 }).RefuseMediaContract());
        Assert.NotNull((assignment with { RequiredScratchBytes = 1 }).RefuseMediaContract());
        Assert.NotNull((assignment with { RequiredScratchBytes = null }).RefuseMediaContract());
        Assert.NotNull((assignment with { Quality = assignment.Quality with { Measure = true } }).RefuseMediaContract());
        Assert.NotNull((assignment with { Search = new(20, [], assignment.Quality) }).RefuseMediaContract());
        Assert.NotNull((assignment with { SuperResolution = assignment.SuperResolution! with { Scale = 4 } }).RefuseMediaContract());
        Assert.NotNull((assignment with { SuperResolution = assignment.SuperResolution! with { Model = "../../models" } }).RefuseMediaContract());
    }
}
