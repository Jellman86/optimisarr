using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Core.Tests;

/// <summary>
/// A path inside an FFmpeg filter option value is unescaped twice (once by the filtergraph parser
/// and again by the filter option parser), so special characters must survive both passes.
/// </summary>
public sealed class FilterPathTests
{
    [Fact]
    public void A_windows_path_survives_the_filter_parser()
    {
        // Forward slashes replace Windows backslashes, and two backslashes precede the drive colon
        // so pass 1 leaves \: and pass 2 leaves a literal :.
        Assert.Equal(
            @"C\\:/OptimisarrWork/job-1/sample-vmaf-q20-0.json",
            FilterPath.ForFilterOption(@"C:\OptimisarrWork\job-1\sample-vmaf-q20-0.json"));
    }

    [Fact]
    public void Nothing_is_left_that_the_parser_reads_as_an_escape_or_a_separator()
    {
        var escaped = FilterPath.ForFilterOption(@"C:\Optimisarr Work\job-1\vmaf.json");

        Assert.DoesNotContain(@"\O", escaped, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\j", escaped, StringComparison.Ordinal);
        Assert.DoesNotContain(@"\v", escaped, StringComparison.Ordinal);
        Assert.Equal(1, escaped.Split(':').Length - 1);
        Assert.Contains(@"\\:", escaped, StringComparison.Ordinal);
        // Interior spaces need no escaping: the graph is one argv element and av_get_token keeps them.
        Assert.Contains("Optimisarr Work", escaped, StringComparison.Ordinal);
    }

    [Fact]
    public void A_posix_path_is_left_exactly_as_it_is()
    {
        const string path = "/var/lib/optimisarr/job-1/vmaf.json";
        Assert.Equal(path, FilterPath.ForFilterOption(path));
    }

    [Fact]
    public void An_apostrophe_in_a_folder_name_survives_both_filter_parser_passes()
    {
        // Three backslashes before the quote: pass 1 turns \\ into \ and \' into ' (yielding \'),
        // then pass 2 turns \' into a literal apostrophe. Two backslashes fail in real FFmpeg
        // because pass 1 consumes the apostrophe as an opening quote.
        Assert.Equal(
            @"C\\:/Users/Scott\\\'s Work/vmaf.json",
            FilterPath.ForFilterOption(@"C:\Users\Scott's Work\vmaf.json"));
    }

    [Fact]
    public void Filtergraph_delimiters_are_escaped()
    {
        Assert.Equal(
            @"/work/O\\\'Brien \[vol\\:1\]\,a\;b/vmaf.json",
            FilterPath.ForFilterOption("/work/O'Brien [vol:1],a;b/vmaf.json"));
    }

    [Fact]
    public void Only_the_log_is_escaped_because_only_the_log_is_inside_the_filter()
    {
        var resolved = MeasurementPlaceholders.Resolve(
            ["-i", "{{distorted}}", "-i", "{{reference}}", "-lavfi", "[a][b]libvmaf=log_path={{log}}:shortest=1"],
            @"C:\work\O'Brien [1]\candidate.mkv",
            @"C:\work\O'Brien [1]\source.mkv",
            @"C:\work\O'Brien [1]\vmaf.json");

        Assert.Equal(@"C:\work\O'Brien [1]\candidate.mkv", resolved[1]);
        Assert.Equal(@"C:\work\O'Brien [1]\source.mkv", resolved[3]);
        Assert.Equal(@"[a][b]libvmaf=log_path=C\\:/work/O\\\'Brien \[1\]/vmaf.json:shortest=1", resolved[5]);
    }
}
