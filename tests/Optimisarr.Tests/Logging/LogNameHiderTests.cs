using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class LogNameHiderTests
{
    private const string Path = "/data/Films/It's [4K] \"Odd\" (2014)/It's [4K] \"Odd\" (2014).mkv";
    private readonly LogNameHider _hider = new([Path, "/work/12/It's [4K] \"Odd\" (2014).mkv", "/data/Films", "Films at home"]);

    private string Hide(string text) =>
        _hider.Hide(new JobLogEntry(DateTimeOffset.UnixEpoch, 1, "Server", JobLogLevel.Info, JobLogKind.Step, "x", text,
            new Dictionary<string, string> { ["path"] = text }))!.Text;

    [Theory]
    [InlineData("Receiving " + Path)]
    [InlineData("Title It's [4K] \"Odd\" (2014) is done")]
    [InlineData("subtitle /data/Films/It's [4K] \"Odd\" (2014)/It's [4K] \"Odd\" (2014).en.srt missing")]
    [InlineData("IT'S [4k] \"ODD\" (2014).MKV")]
    [InlineData("from Films at home")]
    public void The_jobs_own_names_are_removed(string text)
    {
        var hidden = Hide(text);
        Assert.DoesNotContain("Odd", hidden, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Films", hidden, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_rest_of_the_line_and_the_extension_stay() =>
        Assert.Equal("ffmpeg -i [file].mkv -cq 29 [file].mkv", Hide($"ffmpeg -i {Path} -cq 29 /work/12/It's [4K] \"Odd\" (2014).mkv"));

    [Fact]
    public void Values_are_hidden_with_the_text()
    {
        var entry = _hider.Hide(new(DateTimeOffset.UnixEpoch, 1, "S", JobLogLevel.Info, JobLogKind.Step, "x", "x",
            new Dictionary<string, string> { ["path"] = Path }));
        Assert.Equal("[file].mkv", entry.Values!["path"]);
    }

    [Fact]
    public void FFmpeg_tag_lines_are_left_out_of_output()
    {
        var entry = _hider.Hide(new(DateTimeOffset.UnixEpoch, 1, "S", JobLogLevel.Info, JobLogKind.Output, "x",
            "  Metadata:\n    title           : Another Name\n    comment         : Secret line 1\n                    : Secret continuation line 2\n    ENCODER         : Lavf61\n  Duration: 02:02:52\n      handler_name    : Someone"));
        Assert.Equal("  Metadata:\n    ENCODER         : Lavf61\n  Duration: 02:02:52", entry.Text);
    }

    [Fact]
    public void Shell_escaped_apostrophes_and_json_escaped_quotes_are_hidden()
    {
        var hider = new LogNameHider(["/data/Films/Ocean's Eleven (2001)/Ocean's Eleven (2001).mkv", "Ocean's Eleven (2001)"]);
        var command = "ffmpeg -i '/data/Films/Ocean'\\''s Eleven (2001)/Ocean'\\''s Eleven (2001).mkv' -c:v libx265";
        var hidden = hider.Hide(new(DateTimeOffset.UnixEpoch, 1, "S", JobLogLevel.Info, JobLogKind.Command, "tool.started", command)).Text;
        Assert.DoesNotContain("Ocean", hidden, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Eleven", hidden, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[file].mkv", hidden);
    }

    [Fact]
    public void Ffprobe_json_titles_and_filenames_are_left_out_of_output()
    {
        var entry = _hider.Hide(new(DateTimeOffset.UnixEpoch, 1, "S", JobLogLevel.Info, JobLogKind.Output, "tool.result",
            """
            {
                "format": {
                    "filename": "/data/Films/Hidden Secret.mkv",
                    "duration": "123.45",
                    "tags": {
                        "title": "Hidden Secret Title",
                        "comment": "Director commentary",
                        "encoder": "Lavf61"
                    }
                }
            }
            """));
        Assert.DoesNotContain("Hidden Secret", entry.Text);
        Assert.DoesNotContain("Director commentary", entry.Text);
        Assert.Contains("\"duration\": \"123.45\"", entry.Text);
        Assert.Contains("\"encoder\": \"Lavf61\"", entry.Text);

        var compact = _hider.Hide(new(DateTimeOffset.UnixEpoch, 1, "S", JobLogLevel.Info, JobLogKind.Output, "tool.result",
            "{\"tags\":{\"title\":\"Secret Compact\",\"encoder\":\"Lavf61\"}}"));
        Assert.DoesNotContain("Secret Compact", compact.Text);
        Assert.Contains("\"encoder\":\"Lavf61\"", compact.Text);
    }

    [Fact]
    public void Very_short_names_do_not_shred_the_log()
    {
        var hider = new LogNameHider(["/data/Up/Up.mkv"]);
        var entry = new JobLogEntry(DateTimeOffset.UnixEpoch, 1, "S", JobLogLevel.Info, JobLogKind.Step, "x", "Cleaning up /data/Up/Up.mkv");
        Assert.Equal("Cleaning up [file].mkv", hider.Hide(entry).Text);
    }
}
