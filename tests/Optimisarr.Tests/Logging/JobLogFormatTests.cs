using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class JobLogFormatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 14, 12, 5, 123, TimeSpan.Zero);

    [Theory]
    [InlineData("plain")]
    [InlineData("Movies/It's \"quoted\" [2014] <b>bold</b> & more.mkv")]
    [InlineData("first\nsecond\r\nthird\u2028fourth")]
    [InlineData("日本語 – café 🎬")]
    public void An_entry_is_one_line_and_comes_back_unchanged(string text)
    {
        var entry = new JobLogEntry(Now, 3, "PICARD", JobLogLevel.Warning, JobLogKind.Output, "tool.output", text,
            new Dictionary<string, string> { ["encoder"] = "hevc_nvenc" }, "lease", 41);

        var line = JobLogFormat.Serialize(entry);

        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.True(JobLogFormat.TryParse(line, out var read));
        Assert.Equal(entry with { Values = null }, read! with { Values = null });
        Assert.Equal("hevc_nvenc", read.Values!["encoder"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"t\":\"2026-12-19T14:12:05Z\",\"a\":1,\"s\":\"ser")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"v\":1,\"job\":4}")]
    public void A_torn_or_foreign_line_is_not_an_entry(string line) => Assert.False(JobLogFormat.TryParse(line, out _));

    [Fact]
    public void The_header_identifies_the_job()
    {
        var line = JobLogFormat.Header(6432, Now);
        Assert.True(JobLogFormat.TryParseHeader(line, out var header));
        Assert.Equal(6432, header!.JobId);
        Assert.Equal(Now.ToUnixTimeMilliseconds(), header.EnqueuedAtMilliseconds);
        Assert.False(JobLogFormat.TryParse(line, out _));
        Assert.True(JobLogFormat.TryParseHeader(JobLogFormat.Header(6432, null), out var unknown));
        Assert.Null(unknown!.EnqueuedAtMilliseconds);
    }

    [Fact]
    public void Text_names_each_attempt_once_and_indents_output()
    {
        var text = JobLogFormat.ToText(
        [
            new(Now, 1, "Server", JobLogLevel.Info, JobLogKind.Step, "encode.started", "Encoding started"),
            new(Now, 1, "Server", JobLogLevel.Info, JobLogKind.Output, "tool.output", "Stream #0:0\nStream #0:1"),
            new(Now, 2, "PICARD", JobLogLevel.Error, JobLogKind.Step, "job.failed", "Failed"),
        ]);

        Assert.Equal("""
            === Attempt 1 ===
            2026-12-19 14:12:05.123Z  INFO   Server  Encoding started
            2026-12-19 14:12:05.123Z  INFO   Server  output
                Stream #0:0
                Stream #0:1

            === Attempt 2 ===
            2026-12-19 14:12:05.123Z  ERROR  PICARD  Failed

            """.ReplaceLineEndings("\n"), text);
    }

    [Theory]
    [InlineData(JobLogLevel.Info, false)]
    [InlineData(JobLogLevel.Warning, true)]
    [InlineData(JobLogLevel.Error, true)]
    public void Warnings_and_errors_are_problems(JobLogLevel level, bool problem) =>
        Assert.Equal(problem, new JobLogEntry(Now, 1, "Server", level, JobLogKind.Step, "x", "x").IsProblem);
}
