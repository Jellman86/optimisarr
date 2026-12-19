using Optimisarr.Api.Logging;
using Optimisarr.Core.Logging;

namespace Optimisarr.Tests.Logging;

public sealed class LogReaderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-reader-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Write(string name, params string[] texts)
    {
        var path = Path.Combine(_root, name);
        File.AppendAllLines(path, texts.Select(text => JobLogFormat.Serialize(new(DateTimeOffset.UnixEpoch, 1, "Server",
            text.StartsWith('!') ? JobLogLevel.Error : JobLogLevel.Info, JobLogKind.Step, "x", text))));
        return path;
    }

    private static string[] Texts(LogPage page) => page.Entries.Select(entry => entry.Text).ToArray();

    [Fact]
    public void Pages_walk_back_to_the_start_without_gaps_or_repeats()
    {
        var file = Write("job-1.jsonl", "a", "b", "c", "d", "e");
        var last = LogReader.Read([file], new(Limit: 2));
        var middle = LogReader.Read([file], new(Before: last.Start, Limit: 2));
        var first = LogReader.Read([file], new(Before: middle.Start, Limit: 2));

        Assert.Equal(["d", "e"], Texts(last));
        Assert.Equal(true, last.HasEarlier);
        Assert.Equal(["b", "c"], Texts(middle));
        Assert.Equal(true, middle.HasEarlier);
        Assert.Equal(["a"], Texts(first));
        Assert.Equal(false, first.HasEarlier);
    }

    [Fact]
    public void Following_returns_only_new_complete_lines()
    {
        var file = Write("job-1.jsonl", "a");
        var page = LogReader.Read([file], new());
        Assert.Empty(LogReader.Read([file], new(After: page.End)).Entries);

        Write("job-1.jsonl", "b");
        File.AppendAllText(file, "{\"half");
        var next = LogReader.Read([file], new(After: page.End));
        Assert.Equal(["b"], Texts(next));
        Assert.Empty(LogReader.Read([file], new(After: next.End)).Entries);
    }

    [Fact]
    public void Problems_and_search_filter_while_the_count_stays_whole()
    {
        var file = Write("job-1.jsonl", "a", "!broken pipe", "Pipe ready", "!other");
        Assert.Equal(["!broken pipe", "!other"], Texts(LogReader.Read([file], new(ProblemsOnly: true))));
        var found = LogReader.Read([file], new(Search: " PIPE "));
        Assert.Equal(["!broken pipe", "Pipe ready"], Texts(found));
        Assert.Equal(2, found.Problems);
    }

    [Fact]
    public void A_position_that_no_longer_exists_starts_again()
    {
        var file = Write("job-1.jsonl", "a");
        foreach (var cursor in new[] { "job-1.jsonl@99999", "gone.jsonl@0", "nonsense", "@", "job-1.jsonl@-4" })
        {
            var page = LogReader.Read([file], new(After: cursor));
            Assert.True(page.Restarted);
            Assert.Equal(["a"], Texts(page));
        }
    }

    [Fact]
    public void Several_files_read_as_one_log()
    {
        var files = new[] { Write("server-1.jsonl", "a", "b"), Write("server-2.jsonl", "c") };
        var page = LogReader.Read(files, new(Limit: 2));
        Assert.Equal(["b", "c"], Texts(page));
        Assert.Equal(["a"], Texts(LogReader.Read(files, new(Before: page.Start))));
        Write("server-2.jsonl", "d");
        Assert.Equal(["d"], Texts(LogReader.Read(files, new(After: page.End))));
    }

    [Fact]
    public void A_missing_file_is_an_empty_log() => Assert.Empty(LogReader.Read([Path.Combine(_root, "none.jsonl")], new()).Entries);
}
