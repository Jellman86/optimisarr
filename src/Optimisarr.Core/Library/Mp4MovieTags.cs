using System.Buffers.Binary;
using System.Text;

namespace Optimisarr.Core.Library;

/// <summary>
/// A tag box copied into another file as it is: a QuickTime key list (a <c>meta</c> box with an
/// <c>mdta</c> handler, as Apple cameras write) or a QuickTime text atom such as <c>©xyz</c> in
/// <c>udta</c>. Two are the same when they sit in the same box and hold the same bytes.
/// </summary>
/// <param name="Parent">Where the box sits: <c>moov</c> or <c>moov/udta</c>.</param>
public sealed record Mp4TagBox(string Parent, string Type, string Sha256, ReadOnlyMemory<byte> Bytes)
{
    public bool Equals(Mp4TagBox? other) =>
        other is not null && Parent == other.Parent && Type == other.Type && Sha256 == other.Sha256;

    public override int GetHashCode() => HashCode.Combine(Parent, Type, Sha256);
}

/// <summary>
/// The tags of an MP4-family video's movie box: its iTunes items, and the QuickTime boxes kept whole.
/// The encoder's own QuickTime name (<c>©swr</c>), chapters and any other user data are not tags.
/// </summary>
/// <param name="Items">The iTunes items in file order.</param>
/// <param name="KeptBoxes">The QuickTime key lists and text atoms, in file order.</param>
public sealed record Mp4MovieTags(IReadOnlyList<Mp4TagItem> Items, IReadOnlyList<Mp4TagBox> KeptBoxes, long MoovOffset, bool MoovIsLast);

/// <summary>A video's tags, or why they cannot be read: unreadable tags cannot be proved kept.</summary>
public sealed record Mp4MovieTagRead(Mp4MovieTags? Tags, string? Problem)
{
    public static Mp4MovieTagRead Read(Mp4MovieTags tags) => new(tags, null);
    public static Mp4MovieTagRead Unreadable(string problem) => new(null, problem);
}

/// <summary>Reads an MP4-family video's tags from its movie box. A meta box it does not know makes them unreadable.</summary>
public static class Mp4MovieTagReader
{
    internal const string MovieParent = "moov";
    internal const string UserDataParent = "moov/udta";

    /// <summary>The encoder's QuickTime name, true only of the encode that wrote it.</summary>
    internal const string EncoderText = "©swr";

    public static Mp4MovieTagRead Read(IMusicTagBytes file)
    {
        try
        {
            var (moov, offset, isLast) = Mp4TagReader.ReadMovieBox(file);
            var items = new List<Mp4TagItem>();
            var kept = new List<Mp4TagBox>();
            var lists = 0;
            foreach (var child in Mp4Box.Children(moov, Mp4Box.Whole(moov, "moov")))
            {
                if (child.Type == "meta") lists += ReadMeta(moov, child, MovieParent, items, kept);
                if (child.Type != "udta") continue;
                foreach (var data in Mp4Box.Children(moov, child.Body))
                {
                    if (data.Type == "meta") lists += ReadMeta(moov, data, UserDataParent, items, kept);
                    else if (IsQuickTimeText(data.Type) && data.Type != EncoderText) kept.Add(Whole(moov, data, UserDataParent));
                }
            }
            if (lists > 1) throw new Mp4BoxException("more than one iTunes tag list");
            return Mp4MovieTagRead.Read(new Mp4MovieTags(items, kept, offset, isLast));
        }
        // As for music tags: whatever goes wrong inside a box, the caller sees unreadable tags.
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return Mp4MovieTagRead.Unreadable(error is Mp4BoxException ? error.Message : $"a box it cannot follow ({error.GetType().Name})");
        }
    }

    /// <summary>QuickTime's user-data text atoms are the ones named with a leading ©.</summary>
    internal static bool IsQuickTimeText(string type) => type.Length == 4 && type[0] == '©';

    /// <summary>Reads one meta box: QuickTime keys are kept whole, iTunes items are read. Returns the iTunes lists it held.</summary>
    private static int ReadMeta(byte[] moov, Mp4Box meta, string parent, List<Mp4TagItem> items, List<Mp4TagBox> kept)
    {
        var children = Mp4Box.Children(moov, Mp4Box.MetaChildren(moov, meta)).ToList();
        var handler = children.Where(box => box.Type == "hdlr").Select(box => Mp4Box.Handler(moov, box)).ToList();
        if (handler is ["mdta"])
        {
            kept.Add(Whole(moov, meta, parent));
            return 0;
        }
        if (handler is not ["mdir"] || children.Any(box => box.Type == "keys"))
            throw new Mp4BoxException($"a meta box with a {(handler.Count == 1 ? Mp4TagReader.Printable(handler[0]) : "missing")} handler");
        var lists = children.Where(box => box.Type == "ilst").ToList();
        foreach (var list in lists)
            items.AddRange(Mp4Box.Children(moov, list.Body).Select(item => Mp4TagReader.ReadItem(moov, item)));
        return lists.Count;
    }

    private static Mp4TagBox Whole(byte[] moov, Mp4Box box, string parent)
    {
        var bytes = moov.AsMemory(box.Start, box.Length);
        return new Mp4TagBox(parent, box.Type, MusicTagReader.Sha256(bytes.Span), bytes);
    }
}

/// <summary>
/// Puts a video's tags into the movie box FFmpeg wrote. FFmpeg's own tags are taken out (every meta
/// box, and all user data but its chapters and encoder name), and the given boxes and iTunes items go
/// in. Only the movie box and its user data change size; the track boxes, which record where the
/// samples are, keep every byte.
/// </summary>
public static class Mp4MovieTagWriter
{
    /// <summary>The user data FFmpeg writes that is not a tag: its chapter list and its name.</summary>
    private static readonly HashSet<string> FfmpegUserData = new(StringComparer.Ordinal) { "chpl", Mp4MovieTagReader.EncoderText };

    /// <summary>The rebuilt movie box, or null with the reason when <paramref name="moov"/> is not one whole movie box.</summary>
    public static byte[]? Rebuild(ReadOnlySpan<byte> moov, IReadOnlyList<Mp4TagBox> keptBoxes, IEnumerable<ReadOnlyMemory<byte>> items, out string? problem)
    {
        problem = null;
        var bytes = moov.ToArray();
        try
        {
            if (bytes.Length < 8 || BinaryPrimitives.ReadUInt32BigEndian(bytes) != bytes.Length)
                throw new Mp4BoxException("it is not one whole movie box");
            var children = Mp4Box.Children(bytes, Mp4Box.Whole(bytes, "moov")).ToList();
            if (children.Count(box => box.Type == "udta") > 1) throw new Mp4BoxException("it has more than one user data box");
            var userData = children.Where(box => box.Type == "udta").Select(box => (Mp4Box?)box).SingleOrDefault();
            if (userData is { HeaderLength: not 8 }) throw new Mp4BoxException("its user data box has a 64-bit size");

            IEnumerable<byte[]> keptUserData = userData is { } udta
                ? Mp4Box.Children(bytes, udta.Body).Where(box => FfmpegUserData.Contains(box.Type)).Select(box => Slice(bytes, box))
                : [];
            var newUserData = Box("udta",
            [
                .. keptUserData,
                .. keptBoxes.Where(box => box.Parent == Mp4MovieTagReader.UserDataParent).Select(box => box.Bytes.ToArray()),
                ItunesMeta(items),
            ]);
            var newChildren = new List<byte[]>();
            foreach (var child in children.Where(box => box.Type != "meta"))
                newChildren.Add(child.Type == "udta" ? newUserData : Slice(bytes, child));
            if (userData is null) newChildren.Add(newUserData);
            newChildren.AddRange(keptBoxes.Where(box => box.Parent == Mp4MovieTagReader.MovieParent).Select(box => box.Bytes.ToArray()));
            return Box("moov", [.. newChildren]);
        }
        catch (Exception error) when (error is Mp4BoxException or ArgumentOutOfRangeException or OverflowException)
        {
            problem = error is Mp4BoxException ? error.Message : "a box it cannot follow";
            return null;
        }
    }

    /// <summary>An iTunes meta box as FFmpeg and iTunes write it: version and flags, the mdir handler, the list.</summary>
    private static byte[] ItunesMeta(IEnumerable<ReadOnlyMemory<byte>> items) =>
        Box("meta", [0, 0, 0, 0], Box("hdlr", [0, 0, 0, 0, 0, 0, 0, 0, .. "mdirappl"u8, 0, 0, 0, 0, 0, 0, 0, 0, 0]),
            Box("ilst", [.. items.SelectMany(item => item.ToArray())]));

    private static byte[] Slice(byte[] bytes, Mp4Box box) => bytes.AsSpan(box.Start, box.Length).ToArray();

    private static byte[] Box(string type, params byte[][] children)
    {
        var length = checked(8L + children.Sum(child => (long)child.Length));
        if (length > uint.MaxValue) throw new Mp4BoxException("a movie box too large to write");
        var box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)length);
        Encoding.Latin1.GetBytes(type).CopyTo(box, 4);
        var position = 8;
        foreach (var child in children)
        {
            child.CopyTo(box, position);
            position += child.Length;
        }
        return box;
    }
}
