using Optimisarr.Core.Library;

namespace Optimisarr.Core.Queue;

/// <summary>
/// The iTunes items an MP4-family video keeps. FFmpeg 7.1 writes an MP4 video's tags as the iTunes
/// atoms it knows and drops the rest, its marker and freeform items included; a MOV gets only a few
/// QuickTime text atoms and no cover art; and <c>use_metadata_tags</c> turns every tag into a
/// QuickTime key and drops the cover art. So FFmpeg's tags are replaced with the source's own,
/// measured in #598.
/// </summary>
public static class Mp4MovieTagCarryOver
{
    /// <summary>
    /// The source's items exactly, apart from those <see cref="Mp4TagCarryOver.Regenerated"/>, then
    /// the encoder name FFmpeg wrote, if any, and Optimisarr's marker.
    /// </summary>
    /// <param name="output">The tags FFmpeg wrote.</param>
    public static IReadOnlyList<ReadOnlyMemory<byte>> Plan(Mp4MovieTags output, Mp4MovieTags source, string marker) =>
    [
        .. source.Items.Where(item => !Mp4TagCarryOver.Regenerated(item.Key)).Select(item => item.Atom),
        .. output.Items.Where(item => item.Key == "©too").Select(item => item.Atom),
        Mp4TagWriter.Freeform(Mp4TagCarryOver.MarkerMean, OptimisationMarker.MetadataKey, marker),
    ];

    /// <summary>
    /// Why the source's tags cannot be copied into a new file, or null: tags that cannot be read
    /// exactly, pictures ffprobe marks as cover art that are not in the tags (such as a chapter
    /// track of pictures, which an encode leaves out), or cover art stored ahead of the video, which
    /// FFmpeg reads as the first video stream. Decided before any work, so the job never starts.
    /// </summary>
    /// <param name="probedPictures">The pictures ffprobe marks as cover art.</param>
    public static string? Refusal(Mp4MovieTagRead source, int probedPictures)
    {
        if (source.Tags is not { } tags)
            return $"its tags can't be read exactly ({(source.Problem is { Length: > 300 } problem ? problem[..300] + "…" : source.Problem)})";
        if (probedPictures > tags.Pictures)
            return $"it has {probedPictures} pictures marked as cover art but only {tags.Pictures} in its tags, such as chapter pictures, and only those can be kept";
        if (tags.PicturesBeforeTracks)
            return "its cover art is stored ahead of its video, so the checks would compare the picture instead of the film";
        return null;
    }

    /// <summary>
    /// Why the output does not hold the source's tags, or null: the source's items apart from those
    /// written again, unchanged and with none gained, and the source's QuickTime boxes byte for byte.
    /// </summary>
    public static string? Problem(Mp4MovieTagRead? source, Mp4MovieTagRead? output)
    {
        if (source?.Tags is not { } original) return $"The original's tags could not be read: {source?.Problem ?? "not measured"}.";
        if (output?.Tags is not { } written) return $"The new file's tags could not be read: {output?.Problem ?? "not measured"}.";

        var sourceItems = original.Items.Where(item => !Mp4TagCarryOver.Regenerated(item.Key)).ToList();
        var outputItems = written.Items.Where(item => !Mp4TagCarryOver.Regenerated(item.Key)).ToList();
        var sourceKeys = sourceItems.Select(item => item.Key).Concat(original.KeptBoxes.Select(Name)).ToHashSet(StringComparer.Ordinal);
        var outputKeys = outputItems.Select(item => item.Key).Concat(written.KeptBoxes.Select(Name)).ToHashSet(StringComparer.Ordinal);
        var lost = sourceKeys.Where(key => !outputKeys.Contains(key)).ToList();
        var gained = outputKeys.Where(key => !sourceKeys.Contains(key)).ToList();
        var changed = sourceKeys.Where(key => outputKeys.Contains(key)
            && !(Same(sourceItems.Where(item => item.Key == key), outputItems.Where(item => item.Key == key))
                && Same(original.KeptBoxes.Where(box => Name(box) == key), written.KeptBoxes.Where(box => Name(box) == key)))).ToList();
        if (lost.Count == 0 && gained.Count == 0 && changed.Count == 0) return null;
        var parts = new List<string>();
        if (lost.Count > 0) parts.Add($"lost {Names(lost)}");
        if (changed.Count > 0) parts.Add($"changed {Names(changed)}");
        if (gained.Count > 0) parts.Add($"gained {Names(gained)}");
        return $"The file's tags {string.Join(" and ", parts)}.";

        static string Names(List<string> keys) =>
            string.Join(", ", keys.Take(8).Select(key => key.Length > 40 ? key[..40] + "…" : key)) + (keys.Count > 8 ? $" and {keys.Count - 8} more" : "");
    }

    private static string Name(Mp4TagBox box) => box.Type == "meta" ? $"QuickTime keys in {box.Parent}" : Mp4TagReader.Printable(box.Type);

    private static bool Same<T>(IEnumerable<T> source, IEnumerable<T> output)
    {
        var remaining = output.ToList();
        foreach (var item in source)
        {
            if (!remaining.Remove(item)) return false;
        }
        return remaining.Count == 0;
    }
}
