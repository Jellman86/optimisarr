"""Write and read music tags without FFmpeg, so acceptance can build tags FFmpeg cannot write and
check the server's tag gate independently of it."""
from __future__ import annotations

import hashlib
import os
import struct
from pathlib import Path


def _replace(path, data):
    # A tool container may have written the file as another user; the directory is the run's own,
    # so the new bytes go in beside it and take its name.
    staged = path.with_name(path.name + ".tagged")
    staged.write_bytes(data)
    os.replace(staged, path)


def _syncsafe(value):
    return bytes(((value >> 21) & 0x7F, (value >> 14) & 0x7F, (value >> 7) & 0x7F, value & 0x7F))


def _unsyncsafe(data):
    return (data[0] << 21) | (data[1] << 14) | (data[2] << 7) | data[3]


def id3_text(frame_id, *values):
    """A text frame in UTF-8 (ID3v2.4) or, for v2.3, rewritten by id3_tag as UTF-16."""
    return frame_id, ("text", list(values))


def id3_frame(frame_id, payload):
    return frame_id, ("raw", payload)


def popm(email, rating, count):
    return id3_frame("POPM", email.encode("latin-1") + b"\0" + bytes([rating]) + struct.pack(">I", count))


def ufid(owner, identifier):
    return id3_frame("UFID", owner.encode("latin-1") + b"\0" + identifier.encode("ascii"))


def uslt(language, text, description=""):
    return id3_frame("USLT", b"\x03" + language.encode("ascii") + description.encode("utf-8") + b"\0" + text.encode("utf-8"))


def id3_tag(frames, version=4):
    body = bytearray()
    for frame_id, (kind, content) in frames:
        if kind == "text":
            if version == 4:
                payload = b"\x03" + "\0".join(content).encode("utf-8")
            else:
                payload = b"\x01" + "/".join(content).encode("utf-16")
        else:
            payload = content
        size = _syncsafe(len(payload)) if version == 4 else struct.pack(">I", len(payload))
        body += frame_id.encode("ascii") + size + b"\0\0" + payload
    return b"ID3" + bytes((version, 0, 0)) + _syncsafe(len(body)) + bytes(body)


def strip_id3(data):
    if data[:3] == b"ID3":
        return data[10 + _unsyncsafe(data[6:10]):]
    return data


def write_id3(path, frames, version=4):
    path = Path(path)
    _replace(path, id3_tag(frames, version) + strip_id3(path.read_bytes()))


def prepend_id3(path, frames, version=4):
    """Puts another ID3v2 tag in front of the file's own, as some taggers leave two in a row."""
    path = Path(path)
    _replace(path, id3_tag(frames, version) + path.read_bytes())


def append_id3v1(path, title, artist, track, genre):
    """Adds an ID3v1.1 tag after the audio; title and artist are raw bytes, as a code page leaves them."""
    tag = bytearray(128)
    tag[0:3] = b"TAG"
    tag[3:3 + len(title)] = title
    tag[33:33 + len(artist)] = artist
    tag[126], tag[127] = track, genre
    path = Path(path)
    _replace(path, path.read_bytes() + bytes(tag))


def id3v1(path):
    """The ID3v1 tag's 128 bytes, or None."""
    data = Path(path).read_bytes()
    return data[-128:] if len(data) >= 128 and data[-128:-125] == b"TAG" else None


def read_id3_frames(path):
    """Every frame of every ID3v2.3/2.4 tag at the start, in order, as (id, header and payload as stored)."""
    data = Path(path).read_bytes()
    start, frames = 0, []
    while data[start:start + 3] == b"ID3":
        version, flags = data[start + 3], data[start + 5]
        size = _unsyncsafe(data[start + 6:start + 10])
        body = data[start + 10:start + 10 + size]
        if flags & 0x80 and version == 3:
            body = body.replace(b"\xff\x00", b"\xff")
        position = 0
        while position + 10 <= len(body) and body[position] != 0:
            raw = body[position + 4:position + 8]
            frame_size = _unsyncsafe(raw) if version == 4 else struct.unpack(">I", raw)[0]
            frames.append((body[position:position + 4].decode("latin-1"), body[position:position + 10 + frame_size]))
            position += 10 + frame_size
        start += 10 + size + (10 if version == 4 and flags & 0x10 else 0)
    return frames


def read_id3(path):
    """Every frame of the ID3v2.3/2.4 tags at the start as (id, payload), in order."""
    return [(frame_id, stored[10:]) for frame_id, stored in read_id3_frames(path)]


def frame_ids(path):
    return [frame_id for frame_id, _ in read_id3(path)]


FLAC_BLOCK_NAMES = {0: "STREAMINFO", 1: "PADDING", 2: "APPLICATION", 3: "SEEKTABLE", 4: "VORBIS_COMMENT", 5: "CUESHEET", 6: "PICTURE"}


def _flac_blocks(data):
    if data[:4] != b"fLaC":
        raise ValueError("Not a FLAC file")
    position, blocks = 4, []
    while True:
        header = data[position]
        size = int.from_bytes(data[position + 1:position + 4], "big")
        blocks.append((header & 0x7F, data[position + 4:position + 4 + size]))
        position += 4 + size
        if header & 0x80:
            return blocks, data[position:]


def _vorbis_comment(vendor, comments):
    encoded = [f"{key}={value}".encode("utf-8") for key, value in comments]
    body = struct.pack("<I", len(vendor)) + vendor.encode("utf-8") + struct.pack("<I", len(encoded))
    for comment in encoded:
        body += struct.pack("<I", len(comment)) + comment
    return body


def _read_vorbis_comment(body):
    vendor_length = struct.unpack_from("<I", body, 0)[0]
    position = 4 + vendor_length
    count = struct.unpack_from("<I", body, position)[0]
    position += 4
    comments = []
    for _ in range(count):
        length = struct.unpack_from("<I", body, position)[0]
        key, _, value = body[position + 4:position + 4 + length].decode("utf-8").partition("=")
        comments.append((key.upper(), value))
        position += 4 + length
    return comments


def write_flac(path, comments, application=None):
    """Replaces a FLAC file's comments, keeping STREAMINFO and SEEKTABLE, and adds an APPLICATION block."""
    path = Path(path)
    blocks, audio = _flac_blocks(path.read_bytes())
    kept = [(kind, body) for kind, body in blocks if kind in (0, 3, 6)]
    kept.append((4, _vorbis_comment("acceptance", comments)))
    if application is not None:
        kept.append((2, application))
    out = bytearray(b"fLaC")
    for index, (kind, body) in enumerate(kept):
        out += bytes([kind | (0x80 if index == len(kept) - 1 else 0)]) + len(body).to_bytes(3, "big") + body
    _replace(path, bytes(out) + audio)


def read_flac(path):
    """The block names in order, and the comments as (FIELD, value) in order."""
    blocks, _ = _flac_blocks(Path(path).read_bytes())
    names = [FLAC_BLOCK_NAMES.get(kind, str(kind)) for kind, _ in blocks]
    comments = next((_read_vorbis_comment(body) for kind, body in blocks if kind == 4), [])
    return names, comments


def _text(encoding, data):
    codec = {0: "latin-1", 1: "utf-16", 2: "utf-16-be", 3: "utf-8"}[encoding]
    return data.decode(codec)


def _values(encoding, data):
    values = [value.lstrip("\ufeff") for value in _text(encoding, data).split("\0")]
    while len(values) > 1 and values[-1] == "":
        values.pop()
    return tuple(values)


def _split(encoding, data):
    width = 2 if encoding in (1, 2) else 1
    for index in range(0, len(data) - width + 1, width):
        if data[index:index + width] == b"\0" * width:
            return _text(encoding, data[:index]).lstrip("\ufeff"), data[index + width:]
    raise ValueError("Unterminated ID3 string")


def id3_entries(path):
    """Every ID3v2 frame as (key, values), text decoded, so encodings and versions compare equal."""
    entries = []
    for frame_id, payload in read_id3(path):
        if frame_id in ("TXXX", "COMM", "USLT"):
            offset = 1 if frame_id == "TXXX" else 4
            description, rest = _split(payload[0], payload[offset:])
            key = f"{frame_id}:{description}" if frame_id == "TXXX" else f"{frame_id}:{payload[1:4].decode('latin-1')}:{description}"
            entries.append((key, _values(payload[0], rest)))
        elif frame_id == "APIC":
            mime_end = payload.index(b"\0", 1)
            description, data = _split(payload[0], payload[mime_end + 2:])
            entries.append((f"APIC:{payload[mime_end + 1]}:{description}", (hashlib.sha256(data).hexdigest(),)))
        elif frame_id.startswith("T"):
            entries.append((frame_id, _values(payload[0], payload[1:])))
        else:
            entries.append((frame_id, (hashlib.sha256(payload).hexdigest(),)))
    return entries


def _ogg_packets(data, count):
    position, packets, packet = 0, [], b""
    while len(packets) < count:
        if data[position:position + 4] != b"OggS":
            raise ValueError("Not an Ogg page")
        segments = data[position + 26]
        table = data[position + 27:position + 27 + segments]
        body = position + 27 + segments
        for lacing in table:
            packet += data[body:body + lacing]
            body += lacing
            if lacing < 255:
                packets.append(packet)
                packet = b""
        position = body
    return packets[:count]


def comment_entries(path):
    """A FLAC or Opus file's comments as (FIELD, values in order), and FLAC's other kept blocks."""
    data = Path(path).read_bytes()
    if data[:4] == b"fLaC":
        blocks, _ = _flac_blocks(data)
        comments = next((_read_vorbis_comment(body) for kind, body in blocks if kind == 4), [])
        extra = [(FLAC_BLOCK_NAMES.get(kind, str(kind)), (hashlib.sha256(body).hexdigest(),))
                 for kind, body in blocks if kind not in (0, 1, 3, 4)]
    else:
        tags = _ogg_packets(data, 2)[1]
        if tags[:8] != b"OpusTags":
            raise ValueError("No Opus comment header")
        comments, extra = _read_vorbis_comment(tags[8:]), []
    fields = {}
    for key, value in comments:
        fields.setdefault(key, []).append(value)
    return [(key, tuple(values)) for key, values in fields.items()] + extra


# Written again for the trimmed file on purpose: the length and gapless figures of the untrimmed
# file, Optimisarr's marker, and the encoder name FFmpeg writes into a FLAC or Opus file. An MP3
# keeps its own encoder frame (TSSE).
REGENERATED = {"TLEN", "TXXX:iTunSMPB", "COMM:eng:iTunSMPB", "TXXX:optimisarr", "ENCODER", "OPTIMISARR"}


def left_out_of_trim(frame_id, stored):
    """Frames a trimmed MP3 leaves out of its source's tags: TLEN, iTunSMPB and an old marker."""
    if frame_id == "TLEN":
        return True
    if frame_id not in ("TXXX", "COMM"):
        return False
    payload = stored[10:]
    offset = 1 if frame_id == "TXXX" else 4
    description, _ = _split(payload[0], payload[offset:])
    return description.lower() in ("itunsmpb", "optimisarr")


def lost_or_changed(source_entries, output_entries):
    """The keys of source tags the output does not hold with exactly the same values, as often."""
    def grouped(entries):
        result = {}
        for key, values in entries:
            result.setdefault(key, []).append(values)
        return {key: sorted(values) for key, values in result.items()}
    source, output = grouped(source_entries), grouped(output_entries)
    return sorted(key for key, values in source.items() if key not in REGENERATED and output.get(key) != values)


def _mp4_boxes(data, start, end):
    position = start
    while position < end:
        size, kind = struct.unpack(">I4s", data[position:position + 8])
        header = 8
        if size == 1:
            size, header = struct.unpack(">Q", data[position + 8:position + 16])[0], 16
        elif size == 0:
            size = end - position
        if size < header or position + size > end:
            raise ValueError(f"MP4 box {kind!r} overruns its parent")
        yield kind.decode("latin-1"), position, size, header
        position += size


def _mp4_meta_children(data, position, header):
    body = position + header
    # An ISO meta box has a version and flags before its handler; a QuickTime one does not.
    return body if data[body + 4:body + 8] == b"hdlr" else body + 4


def _mp4_moov(data):
    moov = [(position, size, header) for kind, position, size, header in _mp4_boxes(data, 0, len(data)) if kind == "moov"]
    if len(moov) != 1:
        raise ValueError("Not exactly one moov box")
    return moov[0]


def mp4_tags(path):
    """("itunes" | "quicktime-keys" | "none", items) read box by box, without FFmpeg. Each item is
    (key, ((data type, payload), ...)); a freeform item's key is ----:mean:name."""
    data = Path(path).read_bytes()
    moov, size, header = _mp4_moov(data)
    layout, items = "none", []

    def meta(position, box_size, box_header):
        nonlocal layout
        children = list(_mp4_boxes(data, _mp4_meta_children(data, position, box_header), position + box_size))
        handlers = [data[p + h + 8:p + h + 12] for kind, p, _, h in children if kind == "hdlr"]
        if b"mdta" in handlers or any(kind == "keys" for kind, *_ in children):
            layout = "quicktime-keys"
            return
        for kind, p, s, h in children:
            if kind != "ilst":
                continue
            layout = "itunes" if layout == "none" else layout
            for item, ip, isz, ih in _mp4_boxes(data, p + h, p + s):
                parts, key = list(_mp4_boxes(data, ip + ih, ip + isz)), item
                if item == "----":
                    (_, mp, ms, mh), (_, np_, ns, nh) = parts[:2]
                    key = f"----:{data[mp + mh + 4:mp + ms].decode()}:{data[np_ + nh + 4:np_ + ns].decode()}"
                    parts = parts[2:]
                values = tuple((int.from_bytes(data[dp + dh + 1:dp + dh + 4], "big"), data[dp + dh + 8:dp + ds])
                               for kind_, dp, ds, dh in parts if kind_ == "data")
                items.append((key, values))

    for kind, position, box_size, box_header in _mp4_boxes(data, moov + header, moov + size):
        if kind == "meta":
            meta(position, box_size, box_header)
        elif kind == "udta":
            for inner, p, s, h in _mp4_boxes(data, position + box_header, position + box_size):
                if inner == "meta":
                    meta(p, s, h)
    return layout, (items if layout == "itunes" else [])


def _mp4_box(kind, body):
    return struct.pack(">I", 8 + len(body)) + kind.encode("latin-1") + body


def mp4_data_item(atom, data_type, payload):
    return _mp4_box(atom, _mp4_box("data", struct.pack(">I", data_type) + b"\0\0\0\0" + payload))


def mp4_text(atom, value):
    return mp4_data_item(atom, 1, value.encode("utf-8"))


def mp4_freeform(mean, name, value):
    return _mp4_box("----", _mp4_box("mean", b"\0\0\0\0" + mean.encode()) + _mp4_box("name", b"\0\0\0\0" + name.encode())
                    + _mp4_box("data", struct.pack(">I", 1) + b"\0\0\0\0" + value.encode("utf-8")))


def write_mp4_items(path, items):
    """Replaces the one iTunes tag list of an MP4 whose moov box is last, as FFmpeg writes one."""
    path = Path(path)
    data = path.read_bytes()
    moov, size, header = _mp4_moov(data)
    if moov + size != len(data):
        raise ValueError("The moov box is not last")
    chain = None
    for kind, position, box_size, box_header in _mp4_boxes(data, moov + header, moov + size):
        if kind != "udta":
            continue
        for inner, p, s, h in _mp4_boxes(data, position + box_header, position + box_size):
            if inner == "meta":
                for leaf, lp, ls, lh in _mp4_boxes(data, _mp4_meta_children(data, p, h), p + s):
                    if leaf == "ilst":
                        chain = [(moov, size), (position, box_size), (p, s), (lp, ls)]
    if chain is None:
        raise ValueError("No iTunes tag list")
    ilst, ilst_size = chain[-1]
    body = b"".join(items)
    growth = len(body) - (ilst_size - 8)
    out = bytearray(data[:ilst + 8] + body + data[ilst + ilst_size:])
    for position, box_size in chain:
        struct.pack_into(">I", out, position, box_size + growth)
    _replace(path, bytes(out))


__all__ = ["id3_text", "id3_frame", "popm", "ufid", "uslt", "write_id3", "prepend_id3", "append_id3v1", "id3v1",
           "read_id3", "read_id3_frames", "left_out_of_trim", "frame_ids",
           "write_flac", "read_flac", "id3_entries", "comment_entries", "lost_or_changed",
           "mp4_tags", "mp4_text", "mp4_freeform", "mp4_data_item", "write_mp4_items"]
