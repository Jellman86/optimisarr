using Optimisarr.Core.Library;
using static Optimisarr.Tests.MusicTagFixtures;

namespace Optimisarr.Tests;

/// <summary>
/// An ID3v2 tag written again with some frames left out or added keeps every other frame's bytes,
/// its version, and its size where its padding allows (#595).
/// </summary>
public sealed class Id3v2TagTests
{
    private static Id3v2Tag Parse(byte[] tag) =>
        Id3v2Tag.Parse(tag, out var problem) ?? throw new Xunit.Sdk.XunitException(problem);

    private static Id3v2Tag Reparse(byte[] written) => Parse(written);

    private static readonly (string Id, byte[] Payload) Popm = Frame("POPM", [.. "a@b\0"u8.ToArray(), 196, 0, 0, 0, 5]);
    private static readonly (string Id, byte[] Payload) Comm = Frame("COMM", [0, .. "eng\0A comment"u8.ToArray()]);

    // ISO-8859-1, so it has no 0xFF for unsynchronisation to change.
    private static readonly (string Id, byte[] Payload) Tlen = Frame("TLEN", "\01000"u8.ToArray());

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void A_tag_written_again_with_all_its_frames_is_byte_for_byte_the_same(int version)
    {
        var original = Id3v2(version, 0, 100, Text(version, "TIT2", "Title"), Popm, Comm, Text(version, "TLEN", "183000"));

        var tag = Parse(original);

        Assert.Equal(version, tag.Version);
        Assert.Equal(["TIT2", "POPM", "COMM", "TLEN"], tag.Frames.Select(frame => frame.Id));
        Assert.Equal(original, tag.Write(tag.Frames));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void A_frame_left_out_becomes_padding_so_the_tag_keeps_its_size(int version)
    {
        var original = Id3v2(version, 0, 100, Text(version, "TIT2", "Title"), Text(version, "TLEN", "183000"), Popm);
        var tag = Parse(original);

        var written = tag.Write(tag.Frames.Where(frame => frame.Id != "TLEN"));

        Assert.Equal(original.Length, written.Length);
        Assert.Equal(Id3v2(version, 0, 100 + 10 + Text(version, "TLEN", "183000").Payload.Length, Text(version, "TIT2", "Title"), Popm), written);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void An_added_frame_takes_its_room_from_the_padding_or_grows_a_tag_without_enough(int version)
    {
        var padded = Parse(Id3v2(version, 0, 100, Text(version, "TIT2", "Title")));
        var tight = Parse(Id3v2(version, 0, 0, Text(version, "TIT2", "Title")));
        byte[] marker = [0, .. "optimisarr\0v1"u8.ToArray()];

        var fitted = padded.Write([.. padded.Frames, padded.NewFrame("TXXX", marker)]);
        var grown = tight.Write([.. tight.Frames, tight.NewFrame("TXXX", marker)]);

        Assert.Equal(Id3v2(version, 0, 100 - 10 - marker.Length, Text(version, "TIT2", "Title"), Frame("TXXX", marker)), fitted);
        Assert.Equal(Id3v2(version, 0, 0, Text(version, "TIT2", "Title"), Frame("TXXX", marker)), grown);
    }

    [Fact]
    public void A_2_3_tag_with_unsynchronisation_is_written_unsynchronised_again()
    {
        // Each 0xFF followed by 0x00 or 0xE0 and above has a 0x00 inserted after it across the whole tag.
        var priv = Frame("PRIV", [.. "owner\0"u8.ToArray(), 0xFF, 0xE0, 0xFF, 0x00, 0xFF, 0x41]);
        var plain = Id3v2(3, 0, 20, priv, Tlen, Popm);
        byte[] body = Unsynchronise(plain[10..]);
        byte[] original = [.. "ID3"u8.ToArray(), 3, 0, 0x80, .. Syncsafe(body.Length), .. body];
        var tag = Parse(original);

        Assert.Equal(original, tag.Write(tag.Frames));

        var written = tag.Write(tag.Frames.Where(frame => frame.Id != "TLEN"));
        var expected = Id3v2(3, 0, 20 + 10 + Tlen.Payload.Length, priv, Popm);
        Assert.Equal(original.Length, written.Length);
        Assert.Equal([.. "ID3"u8.ToArray(), 3, 0, 0x80, .. Syncsafe(body.Length), .. Unsynchronise(expected[10..])], written);
        Assert.Equal(["PRIV", "POPM"], Reparse(written).Frames.Select(frame => frame.Id));
        Assert.Equal(priv.Payload, Reparse(written).Frames[0].Content);
    }

    [Fact]
    public void A_2_3_tag_ending_on_0xFF_has_a_zero_after_it_so_it_cannot_be_read_as_the_audios_sync()
    {
        var ending = Frame("PRIV", [.. "owner\0"u8.ToArray(), 0xFF]);
        byte[] body = Unsynchronise(Id3v2(3, 0, 0, ending)[10..]);
        byte[] original = [.. "ID3"u8.ToArray(), 3, 0, 0x80, .. Syncsafe(body.Length), .. body];

        Assert.Equal(0, body[^1]);
        Assert.Equal(original, Parse(original).Write(Parse(original).Frames));
    }

    [Fact]
    public void A_2_3_extended_header_records_the_new_padding()
    {
        // Size 6 (after its own four bytes), no flags, then the padding size.
        byte[] Tag(int padding, params (string Id, byte[] Payload)[] frames)
        {
            var plain = Id3v2(3, 0, padding, frames);
            byte[] body = [0, 0, 0, 6, 0, 0, (byte)(padding >> 24), (byte)(padding >> 16), (byte)(padding >> 8), (byte)padding, .. plain[10..]];
            return [.. "ID3"u8.ToArray(), 3, 0, 0x40, .. Syncsafe(body.Length), .. body];
        }
        var tag = Parse(Tag(30, Popm, Tlen));

        var written = tag.Write(tag.Frames.Where(frame => frame.Id != "TLEN"));

        Assert.Equal(Tag(30 + 10 + Tlen.Payload.Length, Popm), written);
    }

    [Fact]
    public void A_2_4_extended_header_marking_an_update_is_kept()
    {
        // Size 7, one flag byte, "is an update", whose data is its zero length.
        byte[] extended = [0, 0, 0, 7, 1, 0x40, 0];
        var plain = Id3v2(4, 0, 20, Popm, Text(4, "TLEN", "1000"));
        byte[] body = [.. extended, .. plain[10..]];
        byte[] original = [.. "ID3"u8.ToArray(), 4, 0, 0x40, .. Syncsafe(body.Length), .. body];
        var tag = Parse(original);

        var written = tag.Write(tag.Frames.Where(frame => frame.Id != "TLEN"));

        Assert.Equal(original.Length, written.Length);
        Assert.Equal(extended, written[10..17]);
        Assert.Equal(["POPM"], Reparse(written).Frames.Select(frame => frame.Id));
    }

    [Fact]
    public void A_2_4_footer_is_written_again_with_the_new_size_and_no_padding()
    {
        static byte[] Footed(params (string Id, byte[] Payload)[] frames)
        {
            var tag = Id3v2(4, 0x10, 0, frames);
            return [.. tag, .. "3DI"u8.ToArray(), .. tag[3..10]];
        }
        var original = Footed(Popm, Text(4, "TLEN", "1000"));
        var tag = Parse(original);

        Assert.Equal(original.Length, tag.Length);
        Assert.Equal(original, tag.Write(tag.Frames));
        Assert.Equal(Footed(Popm), tag.Write(tag.Frames.Where(frame => frame.Id != "TLEN")));
    }

    [Fact]
    public void A_frame_added_to_a_2_4_tag_unsynchronised_throughout_is_marked_unsynchronised()
    {
        var original = Id3v2(4, 0x80, 0, Popm);
        var tag = Parse(original);

        var added = Reparse(tag.Write([.. tag.Frames, tag.NewFrame("TXXX", [0, .. "optimisarr\0v1"u8.ToArray()])])).Frames[1];

        Assert.Equal(0x02, added.Stored[9]);
        Assert.Equal([0, .. "optimisarr\0v1"u8.ToArray()], added.Content);
    }

    [Fact]
    public void A_2_4_frame_with_its_own_unsynchronisation_and_data_length_keeps_its_bytes()
    {
        byte[] content = [.. "owner\0"u8.ToArray(), 0xFF, 0xE0];
        var original = Id3v2(4, 0, 10, Frame("PRIV", [.. Syncsafe(content.Length), .. "owner\0"u8.ToArray(), 0xFF, 0x00, 0xE0]), Text(4, "TLEN", "1"));
        original[10 + 9] = 0x03;
        var tag = Parse(original);

        var written = tag.Write(tag.Frames.Where(frame => frame.Id != "TLEN"));

        Assert.Equal(content, tag.Frames[0].Content);
        Assert.Equal(original[10..(10 + 10 + 4 + content.Length + 1)], written[10..(10 + 10 + 4 + content.Length + 1)]);
    }

    [Theory]
    [InlineData(3, new byte[] { 0, 0, 0, 10, 0x80, 0, 0, 0, 0, 0, 1, 2, 3, 4 }, "checksum")]
    [InlineData(4, new byte[] { 0, 0, 0, 12, 1, 0x20, 5, 1, 2, 3, 4, 5 }, "checksum")]
    [InlineData(4, new byte[] { 0, 0, 0, 8, 1, 0x10, 1, 0x23 }, "restrictions")]
    public void A_tag_whose_extended_header_would_no_longer_hold_cannot_be_written_again(int version, byte[] extended, string named)
    {
        var plain = Id3v2(version, 0, 0, Popm);
        byte[] body = [.. extended, .. plain[10..]];
        var tag = Parse([.. "ID3"u8.ToArray(), (byte)version, 0, 0x40, .. Syncsafe(body.Length), .. body]);

        Assert.Contains(named, tag.RewriteProblem);
        Assert.Null(Parse(Id3v2(version, Popm)).RewriteProblem);
    }
}
