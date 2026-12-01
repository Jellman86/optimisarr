using System.Text;
using Optimisarr.Core.Library;

namespace Optimisarr.Core.Queue;

/// <param name="Head">The ID3v2 tag or tags that go before the trimmed audio.</param>
/// <param name="Tail">The ID3v1 tag that goes after it, or nothing.</param>
public sealed record Id3Splice(byte[] Head, byte[] Tail);

/// <summary>The tags to put around a trimmed MP3's audio, or why they cannot be.</summary>
public sealed record Id3SplicePlan(Id3Splice? Splice, string? Problem);

/// <summary>
/// A trim-only MP3 keeps its source's own ID3 tags (#595). FFmpeg reads a tag into its own key list
/// and writes it again, which loses or rewrites many everyday frames, so it writes the trimmed audio
/// with no tags at all and the source's tags are put back around it: each ID3v2 tag in front, in its
/// own version, and the ID3v1 tag behind, byte for byte. Only the frames that describe the untrimmed
/// file are left out, and Optimisarr's marker is written again.
/// </summary>
public static class Id3TagSplice
{
    /// <summary>
    /// Left out of the trimmed file: its length (TLEN) and iTunes' gapless figures (iTunSMPB, kept as
    /// a comment or a TXXX frame), which are true only of the untrimmed file, and a marker of
    /// Optimisarr's own, which is written again.
    /// </summary>
    public static bool LeavesOut(string key) =>
        key == "TLEN"
        || key.Equals("TXXX:iTunSMPB", StringComparison.OrdinalIgnoreCase)
        || key.Split(':') is ["COMM", _, var description] && description.Equals("iTunSMPB", StringComparison.OrdinalIgnoreCase)
        || key.Equals("TXXX:" + OptimisationMarker.MetadataKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The source's tags as they go around the trimmed audio, with the marker in the first ID3v2 tag;
    /// a source without one is given a tag holding only the marker. Anything the trim refuses to
    /// keep (see <see cref="TrimOnlyTags.Refusal"/>) is refused here too.
    /// </summary>
    public static Id3SplicePlan Plan(IMusicTagBytes source, string marker)
    {
        var read = MusicTagReader.ReadMp3(source, out var leading);
        if (TrimOnlyTags.Refusal(read) is { } refusal) return new(null, refusal);

        IReadOnlyList<Id3v2Tag> tags = leading.Count > 0 ? leading : [Id3v2Tag.Empty()];
        var head = new List<byte>();
        for (var index = 0; index < tags.Count; index++)
        {
            var tag = tags[index];
            // Every frame decoded when the tags were read, or the trim would have been refused.
            var kept = tag.Frames.Where(frame => !LeavesOut(Id3v2.Decode(frame.Id, frame.Content)!.Key));
            head.AddRange(tag.Write(index == 0 ? [.. kept, tag.NewFrame("TXXX", MarkerFrame(tag.Version, marker))] : kept));
        }
        byte[] tail = read.Tags!.HasId3v1 ? source.Read(source.Length - 128, 128) : [];
        return new(new([.. head], tail), null);
    }

    /// <summary>
    /// A TXXX frame's content holding the marker: plain ISO-8859-1 when it is ASCII, as FFmpeg writes
    /// such text, otherwise the version's Unicode (UTF-8 in 2.4, UTF-16 with a byte order mark in 2.3).
    /// </summary>
    private static byte[] MarkerFrame(int version, string marker)
    {
        var text = $"{OptimisationMarker.MetadataKey}\0{marker}";
        if (Ascii.IsValid(text)) return [0, .. Encoding.ASCII.GetBytes(text)];
        if (version == 4) return [3, .. Encoding.UTF8.GetBytes(text)];
        byte[] Utf16(string value) => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(value)];
        return [1, .. Utf16(OptimisationMarker.MetadataKey), 0, 0, .. Utf16(marker)];
    }
}
