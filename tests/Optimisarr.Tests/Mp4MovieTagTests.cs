using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using static Optimisarr.Tests.Mp4TagFixtures;

namespace Optimisarr.Tests;

/// <summary>
/// A video's tags read and written as the boxes they are, so an MP4 or MOV keeps its iTunes items,
/// cover art and QuickTime keys exactly through an encode (#598).
/// </summary>
public sealed class Mp4MovieTagTests
{
    private static Mp4MovieTags Tags(byte[] file) =>
        Mp4MovieTagReader.Read(new MusicTagBytes(file)) is { Tags: { } tags } ? tags
            : throw new Xunit.Sdk.XunitException(Mp4MovieTagReader.Read(new MusicTagBytes(file)).Problem);

    private static readonly byte[] CameraKeys = AppleKeysMeta(
        ("com.apple.quicktime.make", 1, "Apple"u8.ToArray()),
        ("com.apple.quicktime.full-frame-rate-playback-intent", 21, [1]));

    private static readonly byte[][] TaggedItems =
    [
        Text("©nam", "Film"), Text("ldes", "A long description"), Box("tvsn", DataBox(21, [0, 0, 0, 2])), Box("stik", DataBox(21, [10])),
        Box("covr", DataBox(13, Jpeg), DataBox(14, Png)), Freeform("com.apple.iTunes", "iTunEXTC", "mpaa|PG-13|300|"),
        Text("©too", "HandBrake 1.7"),
    ];

    /// <summary>A source as a tagger leaves it: iTunes items and QuickTime text in udta, camera keys in the movie box.</summary>
    private static byte[] Source() => Video(Box("udta", QuickTimeText("©xyz", "+51.5-000.1/"), ItunesMeta(TaggedItems), QuickTimeText("©swr", "Old encoder")), CameraKeys);

    private static byte[] Rebuild(byte[] output, byte[] source, string marker = "1.2.3")
    {
        var written = Tags(output);
        var items = Mp4MovieTagCarryOver.Plan(written, Tags(source), marker);
        var moov = Mp4MovieTagWriter.Rebuild(output.AsSpan((int)written.MoovOffset), Tags(source).KeptBoxes, items, out var problem);
        Assert.True(moov is not null, problem);
        return [.. output.AsSpan(0, (int)written.MoovOffset), .. moov];
    }

    [Fact]
    public void Reads_itunes_items_and_keeps_quicktime_keys_and_text_as_whole_boxes()
    {
        var tags = Tags(Source());

        Assert.Equal(["©nam", "ldes", "tvsn", "stik", "covr", "----:com.apple.iTunes:iTunEXTC", "©too"], tags.Items.Select(item => item.Key));
        // The encoder's own ©swr is written again for the new file, like ©too.
        Assert.Equal([("moov/udta", "©xyz"), ("moov", "meta")], tags.KeptBoxes.Select(box => (box.Parent, box.Type)));
        Assert.Equal(CameraKeys, tags.KeptBoxes[1].Bytes.ToArray());
        Assert.True(tags.MoovIsLast);
    }

    [Fact]
    public void A_file_without_tags_has_none()
    {
        var tags = Tags(Video());

        Assert.Empty(tags.Items);
        Assert.Empty(tags.KeptBoxes);
    }

    [Fact]
    public void A_meta_box_it_does_not_know_makes_the_tags_unreadable()
    {
        var read = Mp4MovieTagReader.Read(new MusicTagBytes(Video(FullBox("meta", Handler("ID32")))));

        Assert.Null(read.Tags);
        Assert.Contains("ID32", read.Problem);
    }

    [Fact]
    public void Quicktime_boxes_are_the_same_only_with_the_same_place_and_bytes()
    {
        var keys = Tags(Video(CameraKeys)).KeptBoxes.Single();

        Assert.Equal(keys, Tags(Video(CameraKeys)).KeptBoxes.Single());
        Assert.NotEqual(keys, Tags(Video(Box("udta", CameraKeys))).KeptBoxes.Single());
        Assert.NotEqual(keys, Tags(Video(AppleKeysMeta(("com.apple.quicktime.make", 1, "Other"u8.ToArray())))).KeptBoxes.Single());
    }

    [Fact]
    public void The_plan_keeps_the_sources_items_with_the_new_encoder_and_the_marker()
    {
        var output = Video(Box("udta", ItunesMeta(Text("©nam", "Film"), Text("©too", "Lavf61.7.103"), Box("covr", DataBox(13, Jpeg))), Chapters));

        var items = Mp4MovieTagCarryOver.Plan(Tags(output), Tags(Source()), "1.2.3");

        Assert.Equal([.. TaggedItems[..^1], Text("©too", "Lavf61.7.103"), Freeform("com.optimisarr", "optimisarr", "1.2.3")],
            items.Select(item => item.ToArray()));
    }

    [Fact]
    public void An_mp4_gets_the_sources_tags_in_place_of_ffmpegs_and_nothing_else_moves()
    {
        // FFmpeg's MP4 muxer writes the iTunes atoms it knows, drops the rest, and keeps its chapters in udta.
        var output = Video(Box("udta", ItunesMeta(Text("©nam", "Film"), Text("©too", "Lavf61.7.103")), Chapters));
        var before = Tags(output);

        var rebuilt = Rebuild(output, Source());

        var after = Tags(rebuilt);
        Assert.Equal(output.AsSpan(0, (int)before.MoovOffset).ToArray(), rebuilt.AsSpan(0, (int)after.MoovOffset).ToArray());
        // The movie header and track, which hold the sample offsets, are the same bytes.
        var tracks = Moov().Length - 8;
        Assert.Equal(output.AsSpan((int)before.MoovOffset + 8, tracks).ToArray(), rebuilt.AsSpan((int)after.MoovOffset + 8, tracks).ToArray());
        Assert.Equal([.. Tags(Source()).Items.Where(item => item.Key != "©too").Select(item => item.Key), "©too", "----:com.optimisarr:optimisarr"],
            after.Items.Select(item => item.Key));
        Assert.Equal(Tags(Source()).KeptBoxes, after.KeptBoxes);
        Assert.Contains(Chapters, Children(rebuilt, "udta"), ByteArrays);
    }

    [Fact]
    public void A_mov_loses_ffmpegs_quicktime_text_but_keeps_its_encoder_name()
    {
        // FFmpeg's MOV muxer writes no iTunes list: only QuickTime text for the tags it knows.
        var output = Video(Box("udta", QuickTimeText("©nam", "Film"), QuickTimeText("©swr", "Lavf61.7.103")));

        var rebuilt = Rebuild(output, Source());

        var udta = Children(rebuilt, "udta");
        Assert.Contains(QuickTimeText("©swr", "Lavf61.7.103"), udta, ByteArrays);
        Assert.DoesNotContain(QuickTimeText("©nam", "Film"), udta, ByteArrays);
        Assert.DoesNotContain(QuickTimeText("©swr", "Old encoder"), udta, ByteArrays);
        Assert.Equal(Tags(Source()).KeptBoxes, Tags(rebuilt).KeptBoxes);
        Assert.Equal(["©nam", "ldes", "tvsn", "stik", "covr", "----:com.apple.iTunes:iTunEXTC", "----:com.optimisarr:optimisarr"],
            Tags(rebuilt).Items.Select(item => item.Key));
    }

    [Fact]
    public void A_movie_box_without_user_data_gets_one()
    {
        var rebuilt = Rebuild(Video(), Video(Box("udta", ItunesMeta(Text("©nam", "Film")))));

        Assert.Equal(["©nam", "----:com.optimisarr:optimisarr"], Tags(rebuilt).Items.Select(item => item.Key));
    }

    [Fact]
    public void Rebuilding_a_rebuilt_file_changes_nothing()
    {
        var output = Video(Box("udta", ItunesMeta(Text("©too", "Lavf61.7.103")), Chapters));

        var once = Rebuild(output, Source());

        Assert.Equal(once, Rebuild(once, Source()));
    }

    [Fact]
    public void Only_one_whole_movie_box_is_rebuilt()
    {
        var moov = Moov();

        Assert.Null(Mp4MovieTagWriter.Rebuild(moov.AsSpan(0, moov.Length - 1), [], [], out var problem));
        Assert.NotNull(problem);
    }

    private static Mp4MovieTagRead Read(byte[] file) => Mp4MovieTagReader.Read(new MusicTagBytes(file));

    [Fact]
    public void A_rebuilt_file_holds_the_sources_tags()
    {
        var rebuilt = Rebuild(Video(Box("udta", QuickTimeText("©nam", "Film"), QuickTimeText("©swr", "Lavf61.7.103"))), Source());

        Assert.Null(Mp4MovieTagCarryOver.Problem(Read(Source()), Read(rebuilt)));
    }

    [Fact]
    public void Ffmpegs_own_tags_are_not_the_sources()
    {
        // As FFmpeg 7.1 writes the tagged source into an MP4 without use_metadata_tags.
        var ffmpeg = Video(Box("udta", ItunesMeta(Text("©nam", "Film"), Text("ldes", "A long description"),
            Box("tvsn", DataBox(21, [0, 0, 0, 2])), Box("stik", DataBox(21, [10])), Box("covr", DataBox(13, Jpeg), DataBox(14, Png)),
            Text("©too", "Lavf61.7.103"))));

        var problem = Mp4MovieTagCarryOver.Problem(Read(Source()), Read(ffmpeg));

        Assert.Equal("The file's tags lost ----:com.apple.iTunes:iTunEXTC, ©xyz, QuickTime keys in moov.", problem);
    }

    [Fact]
    public void A_changed_cover_or_quicktime_key_is_named()
    {
        var changed = Video(Box("udta", QuickTimeText("©xyz", "+51.5-000.1/"),
                ItunesMeta([.. TaggedItems.Select(item => item.AsSpan(4, 4).SequenceEqual("covr"u8) ? Box("covr", DataBox(13, Jpeg)) : item)])),
            AppleKeysMeta(("com.apple.quicktime.make", 1, "Apple"u8.ToArray())));

        Assert.Equal("The file's tags changed covr, QuickTime keys in moov.", Mp4MovieTagCarryOver.Problem(Read(Source()), Read(changed)));
    }

    [Fact]
    public void Unreadable_tags_cannot_be_proved_kept()
    {
        Assert.StartsWith("The new file's tags could not be read", Mp4MovieTagCarryOver.Problem(Read(Source()), Read([1, 2, 3])));
        Assert.StartsWith("The original's tags could not be read", Mp4MovieTagCarryOver.Problem(null, Read(Source())));
    }

    private static readonly IEqualityComparer<byte[]> ByteArrays =
        EqualityComparer<byte[]>.Create((a, b) => a!.AsSpan().SequenceEqual(b), bytes => bytes.Length);

    /// <summary>The whole child boxes of the movie box's first box of this type.</summary>
    private static List<byte[]> Children(byte[] file, string type)
    {
        var moov = (int)Tags(file).MoovOffset;
        var position = moov + 8;
        while (System.Text.Encoding.Latin1.GetString(file, position + 4, 4) != type)
            position += (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
        var end = position + (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(position));
        var children = new List<byte[]>();
        for (var child = position + 8; child < end;)
        {
            var size = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(child));
            children.Add(file[child..(child + size)]);
            child += size;
        }
        return children;
    }
}
