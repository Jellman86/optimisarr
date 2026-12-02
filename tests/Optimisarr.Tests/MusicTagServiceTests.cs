using Optimisarr.Api.Library;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using static Optimisarr.Tests.MusicTagFixtures;

namespace Optimisarr.Tests;

public sealed class MusicTagServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("optimisarr-tags-").FullName;

    [Fact]
    public async Task A_file_is_read_where_the_reader_asks_including_its_end()
    {
        var path = Path.Combine(_root, "Track.mp3");
        await File.WriteAllBytesAsync(path, [.. Id3v2(3, Text(3, "TIT2", "Title")), .. new byte[200_000], .. Id3v1("Title", "Artist", 4, 17)]);

        var read = await new MusicTagService().ReadAsync(path, default);

        Assert.NotNull(read.Tags);
        Assert.Equal(3, read.Tags.Id3Version);
        Assert.Contains(new MusicTag("TIT2", ["Title"]), read.Tags.Tags);
        Assert.Contains(new MusicTag("ID3V1:ARTIST", ["Artist"]), read.Tags.Tags);
    }

    [Fact]
    public async Task A_file_that_cannot_be_opened_is_unreadable_rather_than_an_error()
    {
        var read = await new MusicTagService().ReadAsync(Path.Combine(_root, "missing.flac"), default);

        Assert.Null(read.Tags);
        Assert.StartsWith("the file could not be read", read.Problem);
    }

    [Fact]
    public async Task A_trimmed_mp3_gets_its_sources_tags_back_around_its_audio_and_the_source_is_untouched()
    {
        var sourcePath = Path.Combine(_root, "Track.mp3");
        var outputPath = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "work")).FullName, "Track.mp3");
        var id3v1 = Id3v1("Title", "Artist", 4, 17);
        byte[] source = [.. Id3v2(3, Text(3, "TIT2", "Title"), Text(3, "TLEN", "9000")), .. AudioFrames, .. id3v1];
        byte[] audio = [0xFF, 0xFB, 0x90, 0x64, .. Enumerable.Range(0, 300_000).Select(index => (byte)index)];
        await File.WriteAllBytesAsync(sourcePath, source);
        await File.WriteAllBytesAsync(outputPath, audio);

        var problem = await new MusicTagService().SpliceId3TagsAsync(sourcePath, outputPath, "v1", default);

        Assert.Null(problem);
        var head = Id3TagSplice.Plan(new MusicTagBytes(source), "v1").Splice!.Head;
        byte[] expected = [.. head, .. audio, .. id3v1];
        Assert.Equal(expected, await File.ReadAllBytesAsync(outputPath));
        Assert.Equal(source, await File.ReadAllBytesAsync(sourcePath));
        Assert.Equal(["Track.mp3"], Directory.GetFiles(Path.GetDirectoryName(outputPath)!).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_trimmed_mp3_that_already_has_tags_is_left_as_it_is_with_the_reason()
    {
        var sourcePath = Path.Combine(_root, "Track.mp3");
        var outputPath = Path.Combine(_root, "Trimmed.mp3");
        byte[] tagged = [.. Id3v2(4, Text(4, "TSSE", "Lavf")), .. AudioFrames];
        await File.WriteAllBytesAsync(sourcePath, [.. Id3v2(3, Text(3, "TIT2", "Title")), .. AudioFrames]);
        await File.WriteAllBytesAsync(outputPath, tagged);

        var problem = await new MusicTagService().SpliceId3TagsAsync(sourcePath, outputPath, "v1", default);

        Assert.Equal("the trimmed audio already has tags of its own", problem);
        Assert.Equal(tagged, await File.ReadAllBytesAsync(outputPath));
    }

    [Fact]
    public async Task A_source_whose_tags_cannot_be_kept_leaves_the_trimmed_mp3_as_it_is()
    {
        var sourcePath = Path.Combine(_root, "Track.mp3");
        var outputPath = Path.Combine(_root, "Trimmed.mp3");
        await File.WriteAllBytesAsync(sourcePath, [.. Id3v2(3, Frame("SYLT", [0, .. "eng"u8.ToArray(), 2, 1, 0])), .. AudioFrames]);
        await File.WriteAllBytesAsync(outputPath, AudioFrames);

        var problem = await new MusicTagService().SpliceId3TagsAsync(sourcePath, outputPath, "v1", default);

        Assert.Contains("SYLT", problem);
        Assert.Equal(AudioFrames, await File.ReadAllBytesAsync(outputPath));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
