using System.Buffers.Binary;
using System.Text;

namespace Optimisarr.Core.Library;

/// <summary>One frame of an ID3v2 tag.</summary>
/// <param name="Stored">
/// Its header and data as the tag holds them: in a 2.3 tag with unsynchronisation, as they read once
/// that is undone, because 2.3 applies it to the whole tag rather than to each frame.
/// </param>
/// <param name="Content">Its data, with any 2.4 frame unsynchronisation and data length indicator taken off.</param>
internal sealed record Id3v2Frame(string Id, byte[] Stored, byte[] Content);

/// <summary>
/// An ID3v2.3 or 2.4 tag taken apart into its frames, so that it can be written again with some
/// frames left out or added while every other frame keeps its bytes, the tag keeps its version, flags
/// and extended header, and its padding changes so its size stays the same where it can (#595).
/// </summary>
internal sealed class Id3v2Tag
{
    private const byte Unsynchronised = 0x80;
    private const byte Extended = 0x40;
    private const byte Experimental = 0x20;
    private const byte Footer = 0x10;

    private Id3v2Tag(int version, byte revision, byte flags, byte[] extendedHeader, IReadOnlyList<Id3v2Frame> frames, int storedSize, string? rewriteProblem)
    {
        Version = version;
        _revision = revision;
        Flags = flags;
        _extendedHeader = extendedHeader;
        Frames = frames;
        _storedSize = storedSize;
        RewriteProblem = rewriteProblem;
    }

    private readonly byte _revision;

    // As the tag holds it: after undoing a 2.3 tag's unsynchronisation, as stored in 2.4.
    private readonly byte[] _extendedHeader;

    // The header's size: what the tag takes up after its header, before any footer.
    private readonly int _storedSize;

    /// <summary>3 or 4.</summary>
    public int Version { get; }

    public byte Flags { get; }

    public IReadOnlyList<Id3v2Frame> Frames { get; }

    /// <summary>Why the tag cannot be written again unchanged in meaning, or null when it can.</summary>
    public string? RewriteProblem { get; }

    private bool HasFooter => Version == 4 && (Flags & Footer) != 0;

    private bool TagUnsynchronised => (Flags & Unsynchronised) != 0;

    /// <summary>The bytes it takes up in the file: header, body and any footer.</summary>
    public int Length => 10 + _storedSize + (HasFooter ? 10 : 0);

    /// <summary>A new tag in ID3v2.4, as FFmpeg would write for a file that has none.</summary>
    public static Id3v2Tag Empty() => new(4, 0, 0, [], [], 0, null);

    /// <summary>
    /// Reads a whole tag from its header on (a footer after it may be left off). Null with the
    /// problem when it holds anything not understood completely: it is never guessed at.
    /// </summary>
    public static Id3v2Tag? Parse(byte[] tag, out string? problem)
    {
        problem = null;
        if (tag.Length < 10 || !tag.AsSpan(0, 3).SequenceEqual("ID3"u8)) return Fail("an ID3v2 tag it cannot find", out problem);
        int version = tag[3];
        if (version is not (3 or 4)) return Fail($"an ID3v2.{version} tag", out problem);
        var flags = tag[5];
        // An experimental tag, or flags this reader does not know, is not guessed at.
        if ((flags & Experimental) != 0 || (version == 3 ? flags & 0x1F : flags & 0x0F) != 0)
            return Fail("ID3v2 tag flags it does not know", out problem);
        if (!TrySyncsafe(tag.AsSpan(6, 4), out var size) || size > tag.Length - 10)
            return Fail("an ID3v2 tag with an invalid size", out problem);

        var tagUnsynchronised = (flags & Unsynchronised) != 0;
        var body = tag.AsSpan(10, (int)size).ToArray();
        // In 2.3 unsynchronisation covers the whole tag; in 2.4 the flag means every frame is.
        if (version == 3 && tagUnsynchronised) body = Resynchronise(body);

        byte[] extended = [];
        string? rewriteProblem = null;
        if ((flags & Extended) != 0)
        {
            if (body.Length < 4) return Fail("a truncated extended header", out problem);
            var extendedLength = version == 3
                ? (long)BinaryPrimitives.ReadUInt32BigEndian(body) + 4
                : TrySyncsafe(body.AsSpan(0, 4), out var syncsafe) ? syncsafe : -1;
            if (extendedLength < 6 || extendedLength > body.Length) return Fail("an invalid extended header", out problem);
            extended = body[..(int)extendedLength];
            rewriteProblem = ExtendedHeaderProblem(version, extended);
        }

        var frames = new List<Id3v2Frame>();
        var position = extended.Length;
        while (position + 10 <= body.Length && body[position] != 0)
        {
            var id = Encoding.ASCII.GetString(body, position, 4);
            if (!id.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9')) return Fail("an ID3v2 frame it cannot read", out problem);
            var frameSize = version == 3
                ? (long)BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(position + 4))
                : TrySyncsafe(body.AsSpan(position + 4, 4), out var syncsafe) ? syncsafe : -1;
            if (frameSize < 0 || frameSize > body.Length - position - 10) return Fail($"a truncated {id} frame", out problem);
            var format = body[position + 9];
            var stored = body.AsSpan(position, 10 + (int)frameSize).ToArray();
            var content = stored[10..];
            position += stored.Length;

            if (version == 3 && (format & 0xE0) != 0 || version == 4 && (format & 0x4C) != 0)
                return Fail($"a compressed, encrypted or grouped {id} frame", out problem);
            if (version == 4)
            {
                if ((format & 0x02) != 0 || tagUnsynchronised) content = Resynchronise(content);
                if ((format & 0x01) != 0)
                {
                    if (content.Length < 4) return Fail($"a truncated {id} frame", out problem);
                    content = content[4..];
                }
            }
            frames.Add(new(id, stored, content));
        }

        // Whatever follows the last frame must be padding.
        for (; position < body.Length; position++)
            if (body[position] != 0) return Fail("data after the ID3v2 padding", out problem);
        return new(version, tag[4], flags, extended, frames, (int)size, rewriteProblem);
    }

    /// <summary>
    /// A frame for this tag, in its version's layout. In a 2.4 tag unsynchronised throughout it is
    /// unsynchronised and marked so too.
    /// </summary>
    public Id3v2Frame NewFrame(string id, byte[] content)
    {
        var data = content;
        byte format = 0;
        if (Version == 4 && TagUnsynchronised)
        {
            data = Unsynchronise(content);
            format = 0x02;
        }
        var size = new byte[4];
        if (Version == 4) WriteSyncsafe(size, data.Length);
        else BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
        return new(id, [.. Encoding.ASCII.GetBytes(id), .. size, 0, format, .. data], content);
    }

    /// <summary>
    /// The tag again with these frames, in this order, each as it is stored. Padding makes up the
    /// difference so the tag keeps its size where its padding allows; a tag with a footer has none.
    /// </summary>
    public byte[] Write(IEnumerable<Id3v2Frame> frames)
    {
        byte[] stored = [.. frames.SelectMany(frame => frame.Stored)];
        byte[] body;
        if (HasFooter)
        {
            body = Body(stored, 0);
        }
        else
        {
            // Unsynchronising a 2.3 tag can add a byte where the padding meets the last frame, or
            // inside the padding size its extended header records, so the closest fit is searched for.
            var padding = Math.Max(0, _storedSize - Body(stored, 0).Length);
            body = Body(stored, padding);
            for (var fewer = padding - 1; body.Length > _storedSize && fewer >= Math.Max(0, padding - 8); fewer--)
                body = Body(stored, fewer);
        }

        // A 2.4 footer repeats the header under its own identifier.
        return HasFooter ? [.. Header("ID3"u8, body.Length), .. body, .. Header("3DI"u8, body.Length)] : [.. Header("ID3"u8, body.Length), .. body];
    }

    private byte[] Header(ReadOnlySpan<byte> identifier, int size)
    {
        var header = new byte[10];
        identifier.CopyTo(header);
        header[3] = (byte)Version;
        header[4] = _revision;
        header[5] = Flags;
        WriteSyncsafe(header.AsSpan(6), size);
        return header;
    }

    private byte[] Body(byte[] frames, int padding)
    {
        var extended = _extendedHeader;
        // A 2.3 extended header records the padding's size.
        if (Version == 3 && extended.Length >= 10)
        {
            extended = [.. extended];
            BinaryPrimitives.WriteInt32BigEndian(extended.AsSpan(6), padding);
        }
        byte[] body = [.. extended, .. frames, .. new byte[padding]];
        return Version == 3 && TagUnsynchronised ? Unsynchronise(body) : body;
    }

    /// <summary>
    /// A checksum of the frames would be wrong once one is left out, and restrictions might not
    /// allow a frame that is added; neither is worked out again, so such a tag is not written again.
    /// </summary>
    private static string? ExtendedHeaderProblem(int version, byte[] extended)
    {
        if (version == 3)
        {
            if (extended.Length < 10) return "an extended header it cannot write again";
            return (extended[4] & 0x80) != 0 ? "an extended header with a checksum" : null;
        }
        if (extended[4] != 1) return "an extended header it cannot write again";
        var flags = extended[5];
        if ((flags & 0x20) != 0) return "an extended header with a checksum";
        if ((flags & 0x10) != 0) return "an extended header with tag restrictions";
        return (flags & ~0x40) != 0 ? "an extended header it cannot write again" : null;
    }

    private static Id3v2Tag? Fail(string why, out string? problem)
    {
        problem = why;
        return null;
    }

    /// <summary>Undoes unsynchronisation: the 0x00 after each 0xFF is taken out.</summary>
    internal static byte[] Resynchronise(byte[] bytes)
    {
        var result = new List<byte>(bytes.Length);
        for (var index = 0; index < bytes.Length; index++)
        {
            result.Add(bytes[index]);
            if (bytes[index] == 0xFF && index + 1 < bytes.Length && bytes[index + 1] == 0x00) index++;
        }
        return [.. result];
    }

    /// <summary>
    /// A 0x00 after every 0xFF that a 0x00, a byte from 0xE0 up, or the end follows, so nothing in
    /// the tag, or where it meets the audio, reads as the start of an MPEG frame.
    /// </summary>
    internal static byte[] Unsynchronise(byte[] bytes)
    {
        var result = new List<byte>(bytes.Length);
        for (var index = 0; index < bytes.Length; index++)
        {
            result.Add(bytes[index]);
            if (bytes[index] == 0xFF && (index + 1 == bytes.Length || bytes[index + 1] is 0 or >= 0xE0)) result.Add(0);
        }
        return [.. result];
    }

    public static bool TrySyncsafe(ReadOnlySpan<byte> bytes, out long value)
    {
        value = 0;
        foreach (var b in bytes)
        {
            if ((b & 0x80) != 0) return false;
            value = (value << 7) | b;
        }
        return true;
    }

    private static void WriteSyncsafe(Span<byte> destination, int value)
    {
        if (value >= 1 << 28) throw new InvalidOperationException("An ID3v2 tag cannot be this large.");
        for (var index = 0; index < 4; index++) destination[index] = (byte)((value >> (7 * (3 - index))) & 0x7F);
    }
}
