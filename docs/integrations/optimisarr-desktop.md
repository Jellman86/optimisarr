# Optimisarr Desktop for Windows, macOS and Linux

Optimisarr Desktop applies the same scan, encode, verify and quarantine rules as
the Optimisarr server, but runs as one desktop window on your own computer: no
Docker, no web server, no browser tab.

It is a separate, community-built app kept in
[gnolnos/optimisarr-desktop](https://github.com/gnolnos/optimisarr-desktop). The
Optimisarr maintainers do not support it, and it is not a replacement for the
server in this repository. Keep the server when you need remote workers, the REST
API, the web UI, or per-library schedules.

## Download and start

1. Open the [releases page](https://github.com/gnolnos/optimisarr-desktop/releases/latest)
   and download the archive for your computer.

   | Your computer | Archive | Start it with |
   |---|---|---|
   | Windows 10 or 11, 64-bit | `optimisarr-desktop-windows-x64.zip` | `optimisarr-desktop.exe` |
   | macOS 11 or newer, Intel or Apple Silicon | `optimisarr-desktop-macos-universal.zip` | `Optimisarr Desktop.app` |
   | Linux, 64-bit (Ubuntu 22.04, Fedora, Nobara and similar) | `optimisarr-desktop-linux-x64.tar.gz` | `./optimisarr-desktop` |

2. Unpack the archive anywhere. Nothing is installed and no administrator rights
   are needed.
3. Make sure FFmpeg is available: either put `ffmpeg` and `ffprobe` on your
   `PATH`, or type their full paths into **Settings → Engine**. The status bar
   reads *FFmpeg ready* once the app can find them. Until then it refuses to
   encode rather than write a broken file.
4. Open **Libraries → Add library**, choose the folder, pick a quality profile,
   and press **Scan now**.

You should see every file from the folder under **Inventory**, each with a
reason: `h264 -> hevc`, `Already hevc (no expected saving)`, or
`Below minimum size (200.0 MB)`. Files that pass every rule move to **Queue**
when you press **Optimise all**.

## Safety boundary

The desktop app uses the same promise as the server: an original is not touched
until the output passes verification.

- Verification checks that the output decodes from first frame to last, that its
  duration is within 1 % of the original, that audio tracks are still present,
  that the picture size is unchanged, that the stream is in the chosen format,
  and that the file is smaller than the original. A photo also has to reach an
  SSIM of 0.95, which measures how much the picture changed.
- A failed check deletes the output and leaves the original where it was.
- A passing output replaces the file in place and the original moves to
  **Quarantine**, where you can put it back.
- Quarantine is not a backup. Nothing in the desktop app empties it on a timer;
  it stays until you clear it, and clearing it removes your rollback.
- **Rehearsal mode** runs the whole pipeline and reports what it would have
  saved without replacing a single file. Use it on one folder before you trust a
  profile with a real library.

## Quality values it follows

The profiles, minimum sizes and encoder presets come from this project, not from
guesswork. The desktop repository records each value with the function it was
read from in its `MECHANICS.md` file:

| Profile | Stream | Container | Quality |
|---|---|---|---|
| Conservative HEVC | HEVC | MP4 | CRF 24, audio AAC 160 kbps, HDR files skipped |
| Compatibility H.264 | H.264 | MP4 | CRF 20, 8-bit sources only |
| Efficiency AV1 | AV1 | MKV | CRF 30, HDR kept, audio copied |
| Remux / cleanup | copied | MKV | no re-encode, no minimum size |
| Scott's settings | HEVC | MP4 | CRF 24, stereo, audio AAC 96 kbps |

The HEVC and H.264 profiles write MP4; when a film carries picture subtitles, such as the ones on
a Blu-ray, the desktop app writes MKV instead so those subtitles are not lost, as the server does.

Shared rules: a video needs to be at least 200 MB before a re-encode is worth
it; audio is re-encoded only when it is lossless or at least 25 % of its bitrate
would go; photos are written as JPEG at quality 80 and must be at least 200 KiB.
In **Auto** the app asks a graphics card first and the processor last — NVENC,
AMF, Quick Sync, VAAPI, VideoToolbox, then x264/x265/SVT-AV1 — the same order as
the server's encoder choice.

## What it does not have

| Server feature | Desktop app |
|---|---|
| Remote workers and sidecars | Not available. The app encodes on the computer it runs on. |
| REST API and web UI | Not available. Use the server for automation. |
| Per-library auto-enqueue windows | One queue-wide working-hours window instead, off by default. |
| VMAF quality gate | Present, but only runs when your FFmpeg includes `libvmaf`; otherwise it reports that the score could not be checked. |
| AV1 encoding | Needs an FFmpeg built with SVT-AV1. |
| Automatic quarantine purge | Not available, by design: originals stay until you clear them. |

Two platform notes:

- The macOS build is signed ad-hoc, not with an Apple Developer ID. On first
  launch, right-click the app and choose **Open**, or allow it under
  **System Settings → Privacy & Security**.
- The Windows and Linux archives are unpacked and run directly; there is no
  installer and no service.

## Report a problem

Bugs and questions about the desktop app belong in
[its own issue tracker](https://github.com/gnolnos/optimisarr-desktop/issues),
not in this repository. Report a problem with the server, its API or its web UI
in this repository as usual.
