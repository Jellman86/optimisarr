using System.Buffers.Binary;
using System.Text;
using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using static Optimisarr.Tests.MusicTagFixtures;

namespace Optimisarr.Tests;

/// <summary>
/// A trimmed MP3 gets its source's own ID3 tags back around FFmpeg's untagged audio, byte for byte,
/// apart from the frames that describe the untrimmed length and Optimisarr's marker (#595).
/// </summary>
public sealed class Id3TagSpliceTests
{
    private const string Marker = "0.2.29.0";

    // CP1251 "Кино" as ISO-8859-1 text, as old taggers wrote it.
    private static readonly (string Id, byte[] Payload) LegacyTitle = Frame("TIT2", [0, 0xCA, 0xE8, 0xED, 0xEE]);
    private static readonly (string Id, byte[] Payload) Comment = Frame("COMM", [0, .. "eng\0A comment"u8.ToArray()]);
    private static readonly (string Id, byte[] Payload) Gapless = Frame("COMM", [0, .. "engiTunSMPB\0 00000000 00000210 000007B4"u8.ToArray()]);
    private static readonly (string Id, byte[] Payload) Lyrics = Frame("USLT", [1, .. "eng"u8.ToArray(), 0xFF, 0xFE, 0, 0, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("la la")]);
    private static readonly (string Id, byte[] Payload) Rating = Frame("POPM", [.. "a@b\0"u8.ToArray(), 196, 0, 0, 0, 5]);
    private static readonly (string Id, byte[] Payload) Identifier = Frame("UFID", "http://musicbrainz.org\0b0b0b0b0"u8.ToArray());
    private static readonly (string Id, byte[] Payload) NumericGenre = Frame("TCON", "\0(17)"u8.ToArray());
    private static readonly (string Id, byte[] Payload) Length = Frame("TLEN", "\0183000"u8.ToArray());

    private static Id3SplicePlan Plan(byte[] file) => Id3TagSplice.Plan(new MusicTagBytes(file), Marker);

    /// <summary>The frames of the ID3v2 tag at <paramref name="offset"/> exactly as stored, and the tag's length.</summary>
    private static (List<byte[]> Frames, int Length) StoredFrames(byte[] file, int offset)
    {
        var version = file[offset + 3];
        var size = (file[offset + 6] << 21) | (file[offset + 7] << 14) | (file[offset + 8] << 7) | file[offset + 9];
        var frames = new List<byte[]>();
        var position = offset + 10;
        while (position + 10 <= offset + 10 + size && file[position] != 0)
        {
            var frameSize = version == 4
                ? (file[position + 4] << 21) | (file[position + 5] << 14) | (file[position + 6] << 7) | file[position + 7]
                : BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(position + 4));
            frames.Add(file[position..(position + 10 + frameSize)]);
            position += 10 + frameSize;
        }
        return (frames, 10 + size + (version == 4 && (file[offset + 5] & 0x10) != 0 ? 10 : 0));
    }

    private static byte[] Stored(int version, (string Id, byte[] Payload) frame) => Id3v2(version, 0, 0, frame)[10..];

    [Fact]
    public void An_mp3s_everyday_tags_come_back_byte_for_byte_apart_from_its_length_frames()
    {
        var first = Id3v2(3, 0, 256, LegacyTitle, Comment, Length, Gapless, Lyrics, Rating, NumericGenre);
        // Some taggers leave a second tag straight after the first.
        var second = Id3v2(4, 0, 0, Identifier, Frame("TXXX", [3, .. "iTunSMPB\0 0 1"u8.ToArray()]), Text(4, "TPE1", "Artist"));
        var id3v1 = Id3v1([0xCA, 0xE8, 0xED, 0xEE], "Artist"u8.ToArray(), 3, 17);
        byte[] source = [.. first, .. second, .. AudioFrames, .. id3v1];

        var plan = Plan(source);

        Assert.Null(plan.Problem);
        var splice = plan.Splice!;
        Assert.Equal(id3v1, splice.Tail);
        var (firstFrames, firstLength) = StoredFrames(splice.Head, 0);
        Assert.Equal(first.Length, firstLength);
        Assert.Equal(first[..6], splice.Head[..6]);
        Assert.Equal(
            [.. new[] { LegacyTitle, Comment, Lyrics, Rating, NumericGenre }.Select(frame => Stored(3, frame)),
                Stored(3, Frame("TXXX", [0, .. "optimisarr\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(Marker)]))],
            firstFrames);
        var (secondFrames, secondLength) = StoredFrames(splice.Head, firstLength);
        Assert.Equal(splice.Head.Length, firstLength + secondLength);
        Assert.Equal(second[..6], splice.Head[firstLength..(firstLength + 6)]);
        Assert.Equal([Stored(4, Identifier), Stored(4, Text(4, "TPE1", "Artist"))], secondFrames);

        // Verification reads both files natively and finds nothing lost, changed or gained.
        var sourceTags = MusicTagReader.Read(".mp3", new MusicTagBytes(source)).Tags!;
        var output = MusicTagReader.Read(".mp3", new MusicTagBytes([.. splice.Head, .. AudioFrames, .. splice.Tail])).Tags!;
        Assert.Contains(new MusicTag("TXXX:optimisarr", [Marker]), output.Tags);
        var comparison = TrimOnlyTags.Compare(sourceTags, output);
        Assert.True(comparison.Kept, comparison.Detail);
    }

    [Fact]
    public void A_source_marker_is_replaced_rather_than_kept_twice()
    {
        var source = Id3v2(4, 0, 50, Text(4, "TIT2", "Title"), Frame("TXXX", [3, .. "OPTIMISARR\00.2.1.0"u8.ToArray()]));

        var head = Plan([.. source, .. AudioFrames]).Splice!.Head;

        Assert.Equal([Stored(4, Text(4, "TIT2", "Title")), Stored(4, Frame("TXXX", [0, .. "optimisarr\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(Marker)]))],
            StoredFrames(head, 0).Frames);
        Assert.Equal(source.Length, head.Length);
    }

    [Fact]
    public void A_source_without_an_id3v2_tag_is_given_one_holding_only_the_marker()
    {
        var id3v1 = Id3v1("Title", "Artist", 1, 17);

        var splice = Plan([.. AudioFrames, .. id3v1]).Splice!;

        Assert.Equal(Id3v2(4, 0, 0, Frame("TXXX", [0, .. "optimisarr\0"u8.ToArray(), .. Encoding.ASCII.GetBytes(Marker)])), splice.Head);
        Assert.Equal(id3v1, splice.Tail);
        Assert.Empty(Plan(AudioFrames).Splice!.Tail);
    }

    [Fact]
    public void A_marker_outside_ascii_is_written_as_unicode_in_the_tags_own_version()
    {
        var v23 = Id3TagSplice.Plan(new MusicTagBytes([.. Id3v2(3, Text(3, "TIT2", "T")), .. AudioFrames]), "é");
        var v24 = Id3TagSplice.Plan(new MusicTagBytes([.. Id3v2(4, Text(4, "TIT2", "T")), .. AudioFrames]), "é");

        Assert.Contains(new MusicTag("TXXX:optimisarr", ["é"]), MusicTagReader.Read(".mp3", new MusicTagBytes([.. v23.Splice!.Head, .. AudioFrames])).Tags!.Tags);
        Assert.Contains(new MusicTag("TXXX:optimisarr", ["é"]), MusicTagReader.Read(".mp3", new MusicTagBytes([.. v24.Splice!.Head, .. AudioFrames])).Tags!.Tags);
    }

    [Fact]
    public void A_source_the_trim_refuses_is_not_spliced()
    {
        var timed = Plan([.. Id3v2(3, Frame("SYLT", [0, .. "eng"u8.ToArray(), 2, 1, 0])), .. AudioFrames]);
        var unreadable = Plan([.. Id3v2(3, Text(3, "TIT2", "T")), .. "APETAGEX"u8.ToArray(), .. AudioFrames]);

        Assert.Null(timed.Splice);
        Assert.Contains("SYLT", timed.Problem);
        Assert.Contains("APE", unreadable.Problem);
    }
}
