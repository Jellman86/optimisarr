using Optimisarr.Core.Library;

namespace Optimisarr.Core.Queue;

/// <summary>Whether a trimmed file's tags are the source's own, and if not, what was lost or changed.</summary>
public sealed record TagComparison(bool Kept, string Detail);

/// <summary>
/// A file trimmed without converting keeps its tags exactly. An MP3 has its source's own ID3 tags put
/// back byte for byte (see <see cref="Id3TagSplice"/>), apart from the frames that describe the
/// untrimmed length. Other formats have FFmpeg read the source's tags into its own key list and write
/// them again, and some do not come back the same: with FFmpeg 7.1, a FLAC or Opus file has repeated
/// fields joined into one, COMMENT renamed DESCRIPTION, chapters dropped, and APPLICATION and CUESHEET
/// blocks lost, and every picture's MIME type is rewritten in FFmpeg's own spelling; a WAV file keeps
/// only its LIST INFO entries. <see cref="Refusal"/> leaves such a file alone before any work;
/// <see cref="Compare"/> is the verification that refuses any loss or addition it did not foresee.
/// </summary>
public static class TrimOnlyTags
{
    // The MIME types FFmpeg writes a picture with (ff_id3v2_mime_tags): it reads any other spelling
    // as one of these, image/jpg as image/jpeg, or drops the picture.
    private static readonly HashSet<string> PictureMimeTypes = ["image/gif", "image/jpeg", "image/png", "image/tiff", "image/bmp", "image/webp"];

    // ID3v2 frames that point at moments or byte positions in the audio: timed lyrics, event timing,
    // tempo codes, an MPEG lookup table, a position marker, chapters and their table of contents, a
    // seek point index, and offsets to a later tag. Cutting the start moves everything they point at,
    // and they are kept as they are, so a file with any of them is left alone.
    private static readonly HashSet<string> TimedFrames =
        ["SYLT", "ETCO", "SYTC", "MLLT", "POSS", "CHAP", "CTOC", "ASPI", "SEEK", "RBUF"];

    /// <summary>
    /// Written again for the new file, so their old values are not expected to survive: for an MP3,
    /// the frames <see cref="Id3TagSplice.LeavesOut"/>; elsewhere, the encoder name FFmpeg writes and
    /// Optimisarr's own marker.
    /// </summary>
    private static bool Regenerated(MusicTagLayout layout, string key) => layout switch
    {
        MusicTagLayout.Id3 => Id3TagSplice.LeavesOut(key),
        MusicTagLayout.Wav => key is "INFO:ISFT",
        _ => key is "ENCODER" || key.Equals(OptimisationMarker.MetadataKey, StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>The longest refusal stored with a file.</summary>
    public const int MaximumRefusalLength = 512;

    // A tag's name in a refusal or a verification detail; six or eight of them stay well inside a refusal.
    private const int MaximumNameLength = 40;

    /// <summary>Why the file is left alone, or null when every tag it has is known to come back unchanged.</summary>
    /// <remarks>An MP3's own tags go back as they are, so only what cannot is refused: tags that cannot be read or written back exactly, and frames tied to places in the audio.</remarks>
    public static string? Refusal(MusicTagRead read)
    {
        if (read.Tags is not { } tags)
        {
            var problem = read.Problem ?? "no detail";
            if (problem.Length > 200) problem = problem[..200] + "…";
            return $"Its tags could not be read in full ({problem}), so it is not trimmed without converting it.";
        }

        if (tags.Layout == MusicTagLayout.Id3)
        {
            if (tags.Id3RewriteProblem is { } rewrite)
                return $"Its ID3v2 tag cannot be written back exactly ({rewrite}), so it is not trimmed without converting it.";
            return Named(tags.Tags.Where(tag => TimedFrames.Contains(tag.Key))) is { } timed
                ? $"Some of its tags point at moments or places in the audio ({timed}), which a trim would move, so it is left alone."
                : null;
        }

        // FFmpeg keeps one value per key, and its keys ignore case, so a second WAV entry of the same kind is lost.
        var repeated = tags.Layout == MusicTagLayout.Wav
            ? tags.Tags.GroupBy(tag => tag.Key, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        var lost = Named(tags.Tags.Where(tag => repeated.Contains(tag.Key) || (!Regenerated(tags.Layout, tag.Key) && !RoundTrips(tags, tag))));
        return lost is null ? null : $"Trimming it without converting would lose or change some of its tags ({lost}), so it is left alone.";
    }

    private static string? Named(IEnumerable<MusicTag> tags)
    {
        var names = tags.Select(Describe).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count == 0) return null;
        return string.Join(", ", names.Take(6)) + (names.Count > 6 ? $" and {names.Count - 6} more" : "");
    }

    private static bool RoundTrips(MusicTagSet tags, MusicTag tag) => tags.Layout switch
    {
        // RIFF INFO entries come back as they were, except ITRK, which FFmpeg writes as IPRT.
        MusicTagLayout.Wav => tag.Key.StartsWith("INFO:", StringComparison.Ordinal) && tag.Key != "INFO:ITRK",
        // Vorbis comments: one value per field, under a name FFmpeg neither renames nor consumes.
        _ when tag.Key.StartsWith("PICTURE:", StringComparison.Ordinal) =>
            tags.Layout == MusicTagLayout.Flac && PictureMimeTypes.Contains(MimeType(tag.Key)),
        _ => tag.Values.Count == 1
            && !tag.Key.Contains(':', StringComparison.Ordinal)
            && tag.Key is not ("COMMENT" or "WAVEFORMATEXTENSIBLE_CHANNEL_MASK" or "METADATA_BLOCK_PICTURE" or "CUESHEET")
            && !tag.Key.StartsWith("CHAPTER", StringComparison.Ordinal),
    };

    // A picture's key is its kind, type, MIME type and description, in that order (see MusicTagReader).
    private static string MimeType(string pictureKey) => pictureKey.Split(':') is [_, _, var mime, ..] ? mime : "";

    private static string Describe(MusicTag tag)
    {
        var name = Shorten(tag.Key.Split(':')[0]);
        return tag.Values.Count > 1 ? $"{name} ×{tag.Values.Count}" : name;
    }

    private static string Shorten(string name) => name.Length > MaximumNameLength ? name[..MaximumNameLength] + "…" : name;

    /// <summary>
    /// Kept only when every source tag is in the output with exactly the same values, as many times
    /// as the source has it, and the output has no tag the source lacks, apart from the few written
    /// again for the new file (see <see cref="Regenerated"/>). An MP3 keeps its ID3v2 version and its
    /// ID3v1 tag.
    /// </summary>
    public static TagComparison Compare(MusicTagSet source, MusicTagSet output)
    {
        if (source.Layout != output.Layout)
            return new(false, $"The tags changed layout from {source.Layout} to {output.Layout}.");
        if (source.Layout == MusicTagLayout.Id3)
        {
            // A file without an ID3v2 tag is given one for the marker; one it has keeps its version.
            if (source.Id3Version is { } version && output.Id3Version != version)
                return new(false, output.Id3Version is { } written
                    ? $"The ID3v2 tag changed from version 2.{version} to 2.{written}."
                    : "The ID3v2 tag was lost.");
            if (source.HasId3v1 != output.HasId3v1)
                return new(false, source.HasId3v1 ? "The ID3v1 tag was lost." : "An ID3v1 tag was added.");
        }

        var sourceByKey = Group(source);
        var outputByKey = Group(output);
        var lost = new List<string>();
        var changed = new List<string>();
        foreach (var (key, entries) in sourceByKey)
        {
            if (Regenerated(source.Layout, key)) continue;
            if (!outputByKey.TryGetValue(key, out var kept)) lost.Add(key);
            else if (!SameEntries(entries, kept)) changed.Add(key);
        }
        var gained = outputByKey
            .Where(pair => !sourceByKey.ContainsKey(pair.Key) && !Regenerated(output.Layout, pair.Key))
            .Select(pair => pair.Key)
            .ToList();

        if (lost.Count == 0 && changed.Count == 0 && gained.Count == 0)
            return new(true, $"All {sourceByKey.Keys.Count(key => !Regenerated(source.Layout, key))} source tag(s) are unchanged.");
        var parts = new List<string>();
        if (lost.Count > 0) parts.Add($"lost {string.Join(", ", lost.Take(8).Select(Shorten))}");
        if (changed.Count > 0) parts.Add($"changed {string.Join(", ", changed.Take(8).Select(Shorten))}");
        if (gained.Count > 0) parts.Add($"gained {string.Join(", ", gained.Take(8).Select(Shorten))}");
        return new(false, $"The tags {string.Join(" and ", parts)}.");
    }

    private static Dictionary<string, List<MusicTag>> Group(MusicTagSet tags) =>
        tags.Tags.GroupBy(tag => tag.Key, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

    private static bool SameEntries(List<MusicTag> source, List<MusicTag> output)
    {
        if (source.Count != output.Count) return false;
        var remaining = output.ToList();
        foreach (var entry in source)
        {
            var match = remaining.IndexOf(entry);
            if (match < 0) return false;
            remaining.RemoveAt(match);
        }
        return true;
    }
}
