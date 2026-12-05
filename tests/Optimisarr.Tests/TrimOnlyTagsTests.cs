using Optimisarr.Core.Library;
using Optimisarr.Core.Queue;
using static Optimisarr.Tests.MusicTagFixtures;

namespace Optimisarr.Tests;

/// <summary>
/// The tags a trim must keep. The FLAC and Opus fields here are the ones FFmpeg 7.1 was measured to
/// lose or rewrite when it copies a file (see TrimOnlyTags); an MP3 has its own tags put back byte
/// for byte instead (#595), so only what that cannot keep is refused.
/// </summary>
public sealed class TrimOnlyTagsTests
{
    private static MusicTagRead Mp3(int version, params (string Id, byte[] Payload)[] frames) =>
        MusicTagReader.Read(".mp3", new MusicTagBytes([.. Id3v2(version, frames), .. AudioFrames]));

    private static MusicTagRead FlacWith(params (string Field, string Value)[] comments) =>
        MusicTagReader.Read(".flac", new MusicTagBytes(Flac(FlacBlock(0, new byte[34]), FlacBlock(4, VorbisComment("Lavf", comments), last: true))));

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Ordinary_text_frames_and_cover_art_are_known_to_come_back_unchanged(int version)
    {
        var read = Mp3(version, Text(version, "TIT2", "Title"), Text(version, "TPE1", "Artist"), Text(version, "TALB", "Album"),
            Text(version, "TRCK", "3/12"), Text(version, version == 3 ? "TYER" : "TDRC", "2001"), Text(version, "TCON", "Rock"),
            Frame("TXXX", [3, .. "MusicBrainz Album Id\0abc"u8.ToArray()]),
            Frame("APIC", [0, .. "image/jpeg\0"u8.ToArray(), 3, 0, 0xFF, 0xD8]),
            Frame("PRIV", "owner\0x"u8.ToArray()),
            // Written again for the new file on purpose.
            Text(version, "TLEN", "183000"), Text(version, "TSSE", "LAME"), Frame("TXXX", [3, .. "iTunSMPB\0 0 1"u8.ToArray()]));

        Assert.Null(TrimOnlyTags.Refusal(read));
    }

    [Fact]
    public void An_mp3_with_both_an_id3v2_and_an_id3v1_tag_keeps_both()
    {
        var both = MusicTagReader.Read(".mp3", new MusicTagBytes([.. Id3v2(3, Text(3, "TIT2", "Title")), .. AudioFrames, .. Id3v1("Title", "Artist", 1, 17)]));

        Assert.Null(TrimOnlyTags.Refusal(both));
    }

    [Fact]
    public void Mp3_frames_ffmpeg_would_lose_or_rewrite_are_kept_byte_for_byte()
    {
        var read = Mp3(4, Text(4, "TIT2", "Title"),
            Frame("POPM", [.. "x@y\0"u8.ToArray(), 196, 0, 0, 0, 5]),
            Frame("UFID", "http://musicbrainz.org\01234"u8.ToArray()),
            Frame("USLT", [3, .. "eng\0la la"u8.ToArray()]),
            Frame("COMM", [0, .. "eng\0A comment"u8.ToArray()]),
            Frame("PCNT", [0, 0, 0, 7]),
            Latin1Frame("WOAR", "http://artist.example"),
            Frame("APIC", [0, .. "image/jpg\0"u8.ToArray(), 3, 0, 0xFF, 0xD8]));

        Assert.Null(TrimOnlyTags.Refusal(read));
    }

    [Fact]
    public void Mp3_values_ffmpeg_would_rewrite_and_repeated_frames_are_kept()
    {
        Assert.Null(TrimOnlyTags.Refusal(Mp3(3, Text(3, "TCON", "(17)"), Text(3, "TCMP", "1"), Text(3, "TSOP", "Sort"))));
        Assert.Null(TrimOnlyTags.Refusal(Mp3(4, Text(4, "TPE1", "A", "B"), Text(4, "TDRL", "2001"), Text(4, "TIT2", "A"), Text(4, "TIT2", "B"))));
        Assert.Null(TrimOnlyTags.Refusal(Mp3(4, Frame("TXXX", [3, .. "Foo\0a"u8.ToArray()]), Frame("TXXX", [3, .. "foo\0b"u8.ToArray()]))));
    }

    [Fact]
    public void Mp3_frames_tied_to_moments_or_positions_in_the_audio_leave_the_file_alone()
    {
        // Timed lyrics, event and tempo codes, a seek table and chapters would point at the wrong
        // moment or byte once the start is cut, and they are not rewritten.
        var read = Mp3(4, Text(4, "TIT2", "Title"),
            Frame("SYLT", [0, .. "eng"u8.ToArray(), 2, 1, 0]),
            Frame("ETCO", [2, 1, 0, 0, 0, 5]),
            Frame("MLLT", new byte[10]),
            Frame("CHAP", [.. "ch1\0"u8.ToArray(), .. new byte[16]]));

        Assert.Equal("Some of its tags point at moments or places in the audio (SYLT, ETCO, MLLT, CHAP), which a trim would move, so it is left alone.",
            TrimOnlyTags.Refusal(read));
    }

    [Fact]
    public void An_mp3_tag_that_cannot_be_written_back_exactly_leaves_the_file_alone()
    {
        // A 2.4 extended header with a checksum of the frames, which leaving out TLEN would break.
        byte[] extended = [0, 0, 0, 12, 1, 0x20, 5, 1, 2, 3, 4, 5];
        var plain = Id3v2(4, 0, 0, Text(4, "TIT2", "Title"));
        byte[] body = [.. extended, .. plain[10..]];
        var read = MusicTagReader.Read(".mp3", new MusicTagBytes([.. "ID3"u8.ToArray(), 4, 0, 0x40, .. Syncsafe(body.Length), .. body, .. AudioFrames]));

        Assert.Equal("Its ID3v2 tag cannot be written back exactly (an extended header with a checksum), so it is not trimmed without converting it.",
            TrimOnlyTags.Refusal(read));
    }

    [Fact]
    public void Flac_fields_ffmpeg_joins_renames_or_drops_leave_the_file_alone()
    {
        Assert.Contains("ARTIST ×2", TrimOnlyTags.Refusal(FlacWith(("ARTIST", "A"), ("ARTIST", "B"))));
        Assert.Contains("COMMENT", TrimOnlyTags.Refusal(FlacWith(("COMMENT", "c"))));
        Assert.Contains("CHAPTER001", TrimOnlyTags.Refusal(FlacWith(("CHAPTER001", "00:00:01.000"))));
        Assert.Null(TrimOnlyTags.Refusal(FlacWith(("TITLE", "T"), ("ARTIST", "A"), ("DESCRIPTION", "d"), ("REPLAYGAIN_TRACK_GAIN", "-3 dB"), ("ENCODER", "x"))));

        var application = MusicTagReader.Read(".flac", new MusicTagBytes(Flac(FlacBlock(0, new byte[34]), FlacBlock(2, [.. "TEST"u8.ToArray(), 1], last: true))));
        Assert.Contains("APPLICATION", TrimOnlyTags.Refusal(application));
    }

    [Fact]
    public void Wav_info_entries_are_kept_but_other_chunks_and_itrk_are_not()
    {
        MusicTagRead Wave(params byte[][] chunks) => MusicTagReader.Read(".wav", new MusicTagBytes(Wav(chunks)));

        Assert.Null(TrimOnlyTags.Refusal(Wave(InfoList(("INAM", "T"), ("IART", "A"), ("ISFT", "Lavf")), RiffChunk("data", new byte[8]))));
        Assert.Contains("CHUNK", TrimOnlyTags.Refusal(Wave(RiffChunk("bext", new byte[8]), RiffChunk("data", new byte[8]))));
        Assert.Contains("INFO", TrimOnlyTags.Refusal(Wave(InfoList(("ITRK", "5")), RiffChunk("data", new byte[8]))));
    }

    [Fact]
    public void Tags_that_cannot_be_read_leave_the_file_alone_with_the_reason()
    {
        var refusal = TrimOnlyTags.Refusal(MusicTagRead.Unreadable("an APE tag"));

        Assert.Equal("Its tags could not be read in full (an APE tag), so it is not trimmed without converting it.", refusal);
    }

    private static MusicTagSet Set(MusicTagLayout layout, params MusicTag[] tags) => new(layout, tags);

    [Fact]
    public void Tags_are_kept_when_every_source_tag_is_in_the_output_with_its_values()
    {
        var source = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["T"]), new MusicTag("TPE1", ["A"]), new MusicTag("TLEN", ["183000"]), new MusicTag("TSSE", ["LAME"]),
            new MusicTag("TXXX:iTunSMPB", [" 0 1"]), new MusicTag("COMM:eng:iTunSMPB", [" 0 2"]));
        // Optimisarr adds its marker; TLEN and iTunSMPB describe the untrimmed file and are left out on purpose.
        var output = Set(MusicTagLayout.Id3, new MusicTag("TPE1", ["A"]), new MusicTag("TIT2", ["T"]), new MusicTag("TSSE", ["LAME"]), new MusicTag("TXXX:optimisarr", ["v1"]));

        var comparison = TrimOnlyTags.Compare(source, output);

        Assert.True(comparison.Kept, comparison.Detail);
        Assert.Equal("All 3 source tag(s) are unchanged.", comparison.Detail);
        // An MP3's encoder frame is its own, so a rewritten one is a change.
        Assert.Equal("The tags changed TSSE.", TrimOnlyTags.Compare(source, output with { Tags = [.. output.Tags.Where(tag => tag.Key != "TSSE"), new MusicTag("TSSE", ["Lavf61"])] }).Detail);
    }

    [Fact]
    public void A_lost_frame_fails_and_is_named()
    {
        var source = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["T"]), new MusicTag("POPM", ["abc"]), new MusicTag("UFID", ["def"]));
        var output = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["T"]), new MusicTag("TXXX:lyrics-eng", ["la"]));

        var comparison = TrimOnlyTags.Compare(source, output);

        Assert.False(comparison.Kept);
        Assert.Equal("The tags lost POPM, UFID and gained TXXX:lyrics-eng.", comparison.Detail);
    }

    [Fact]
    public void Values_joined_into_one_or_a_frame_written_twice_fail_as_changed()
    {
        var joined = TrimOnlyTags.Compare(
            Set(MusicTagLayout.Flac, new MusicTag("ARTIST", ["A", "B"])), Set(MusicTagLayout.Flac, new MusicTag("ARTIST", ["A;B"])));
        var doubled = TrimOnlyTags.Compare(
            Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["T"])), Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["T"]), new MusicTag("TIT2", ["T"])));

        Assert.Equal("The tags changed ARTIST.", joined.Detail);
        Assert.False(doubled.Kept);
    }

    [Fact]
    public void Tags_in_another_layout_fail()
    {
        Assert.False(TrimOnlyTags.Compare(Set(MusicTagLayout.Flac), Set(MusicTagLayout.OggOpus)).Kept);
    }

    [Fact]
    public void Text_written_in_another_unicode_encoding_still_compares_equal()
    {
        var source = Mp3(3, Text(3, "TIT2", "Café"), Text(3, "TPE1", "Artist")).Tags!;
        var output = Mp3(3, Frame("TIT2", [1, 0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("Café\0")]), Frame("TPE1", "\0Artist\0"u8.ToArray()),
            Frame("TXXX", "\0optimisarr\0v1\0"u8.ToArray())).Tags!;

        Assert.True(TrimOnlyTags.Compare(source, output).Kept);
    }

    [Fact]
    public void Text_in_a_legacy_character_set_is_kept_as_its_own_bytes()
    {
        // FFmpeg would read CP1251 bytes as ISO-8859-1 and write them again as Unicode; the bytes go back as they are instead.
        var read = Mp3(3, Frame("TIT2", [0, 0xCA, 0xE8, 0xED, 0xEE]), Frame("TPE1", "\0Artist"u8.ToArray()));

        Assert.Null(TrimOnlyTags.Refusal(read));
    }

    [Fact]
    public void Text_moved_out_of_a_legacy_character_set_fails_as_changed()
    {
        var source = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["Êèíî"], LegacyText: true));
        var output = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["Êèíî"]));

        Assert.Equal("The tags changed TIT2.", TrimOnlyTags.Compare(source, output).Detail);
    }

    [Fact]
    public void A_tag_the_output_gains_fails_unless_it_is_written_again_on_purpose()
    {
        var source = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["Song"]));
        var output = Set(MusicTagLayout.Id3, new MusicTag("TIT2", ["Song"]), new MusicTag("TPE1", ["Artist"]), new MusicTag("TXXX:lyrics-eng", ["la"]),
            new MusicTag("TXXX:optimisarr", ["v1"]));
        var flac = TrimOnlyTags.Compare(Set(MusicTagLayout.Flac, new MusicTag("TITLE", ["T"])),
            Set(MusicTagLayout.Flac, new MusicTag("TITLE", ["T"]), new MusicTag("ENCODER", ["Lavf"]), new MusicTag("OPTIMISARR", ["v1"]), new MusicTag("ARTIST", ["A"])));

        Assert.Equal("The tags gained TPE1, TXXX:lyrics-eng.", TrimOnlyTags.Compare(source, output).Detail);
        Assert.Equal("The tags gained ARTIST.", flac.Detail);
    }

    private static MusicTagSet Id3v1Only => new(MusicTagLayout.Id3, [
        new("ID3V1:TITLE", ["Title"]), new("ID3V1:ARTIST", ["Artist"]), new("ID3V1:ALBUM", ["Album"]), new("ID3V1:YEAR", ["1999"]),
        new("ID3V1:COMMENT", ["Comment"]), new("ID3V1:TRACK", ["5"]), new("ID3V1:GENRE", ["17"])], Id3Version: null, HasId3v1: true);

    [Fact]
    public void An_id3v1_only_file_gains_an_id3v2_tag_holding_only_the_marker()
    {
        var marked = new MusicTagSet(MusicTagLayout.Id3, [new("TXXX:optimisarr", ["v1"]), .. Id3v1Only.Tags], 4, true);
        // FFmpeg would have copied the ID3v1 fields into ID3v2 frames; nothing does that any more.
        var mirrored = marked with { Tags = [new("TIT2", ["Title"]), .. marked.Tags] };

        var comparison = TrimOnlyTags.Compare(Id3v1Only, marked);

        Assert.True(comparison.Kept, comparison.Detail);
        Assert.Equal("The tags gained TIT2.", TrimOnlyTags.Compare(Id3v1Only, mirrored).Detail);
    }

    [Fact]
    public void A_changed_id3_version_or_a_lost_id3v1_tag_fails()
    {
        var tags = new MusicTag[] { new("TIT2", ["T"]) };
        var v23 = new MusicTagSet(MusicTagLayout.Id3, tags, 3, false);

        Assert.Equal("The ID3v2 tag changed from version 2.3 to 2.4.", TrimOnlyTags.Compare(v23, v23 with { Id3Version = 4 }).Detail);
        Assert.Equal("The ID3v1 tag was lost.", TrimOnlyTags.Compare(v23 with { HasId3v1 = true }, v23).Detail);
        Assert.Equal("An ID3v1 tag was added.", TrimOnlyTags.Compare(v23, v23 with { HasId3v1 = true }).Detail);
        // A file without an ID3v2 tag is given FFmpeg's own 2.4 tag.
        Assert.True(TrimOnlyTags.Compare(v23 with { Tags = [], Id3Version = null }, v23 with { Tags = [], Id3Version = 4 }).Kept);
    }

    [Theory]
    [InlineData("80s Rock")]
    [InlineData("(Rock)")]
    [InlineData("17")]
    [InlineData(" (17)")]
    public void A_genre_ffmpeg_might_read_as_a_number_is_kept_as_written(string genre)
    {
        Assert.Null(TrimOnlyTags.Refusal(Mp3(4, Text(4, "TCON", genre))));
    }

    [Fact]
    public void A_flac_picture_whose_mime_type_ffmpeg_rewrites_leaves_the_file_alone()
    {
        var flac = MusicTagReader.Read(".flac", new MusicTagBytes(Flac(FlacBlock(0, new byte[34]), FlacBlock(6, FlacPicture(3, "", [0xFF, 0xD8], "image/jpg"), last: true))));

        Assert.Contains("PICTURE", TrimOnlyTags.Refusal(flac));
    }

    [Fact]
    public void Long_tag_names_are_shortened_so_the_refusal_fits()
    {
        var names = Enumerable.Range(0, 10).Select(index => (new string((char)('A' + index), 900), "a")).Concat(Enumerable.Range(0, 10).Select(index => (new string((char)('A' + index), 900), "b")));

        var refusal = TrimOnlyTags.Refusal(FlacWith([.. names]));

        Assert.NotNull(refusal);
        Assert.True(refusal.Length <= TrimOnlyTags.MaximumRefusalLength, refusal);
    }

    [Theory]
    [InlineData(17)]
    [InlineData(192)]
    [InlineData(254)]
    public void An_id3v1_tag_is_kept_whatever_genre_number_it_holds(byte genre)
    {
        // FFmpeg would write any number it has no name for back as 255; the tag goes back as it is instead.
        var read = MusicTagReader.Read(".mp3", new MusicTagBytes([.. AudioFrames, .. Id3v1("Title", "Artist", 1, genre)]));

        Assert.Null(TrimOnlyTags.Refusal(read));
    }
}
