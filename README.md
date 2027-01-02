<p align="center">
  <picture>
    <source media="(prefers-reduced-motion: reduce) and (prefers-color-scheme: light)" srcset="web/public/brand/pulse/light-steady.webp">
    <source media="(prefers-reduced-motion: reduce)" srcset="web/public/brand/pulse/dark-steady.webp">
    <source media="(prefers-color-scheme: light)" srcset="docs/images/optimisarr-pulse-working-light.gif">
    <img src="docs/images/optimisarr-pulse-working-dark.gif" alt="Optimisarr Pulse icon" width="192" height="192">
  </picture>
</p>
<h1 align="center">Optimisarr</h1>
<p align="center"><strong>Safety-first, self-hosted FFmpeg media library optimiser for video, audio, and photos.</strong></p>
<p align="center">
  <a href="https://github.com/Jellman86/optimisarr/releases"><img src="https://img.shields.io/github/v/release/Jellman86/optimisarr?display_name=tag&style=flat-square&color=7C3AED" alt="Latest GitHub release"></a>
  <a href="https://github.com/Jellman86/optimisarr/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/Jellman86/optimisarr/ci.yml?branch=main&style=flat-square&label=CI" alt="CI status on main"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Jellman86/optimisarr?style=flat-square&color=2563EB" alt="GPL-3.0 license"></a>
  <a href="https://github.com/Jellman86/optimisarr/pkgs/container/optimisarr"><img src="https://img.shields.io/badge/GHCR-optimisarr%3Alatest-0EA5E9?style=flat-square&logo=docker&logoColor=white" alt="Docker image on GHCR"></a>
  <img src="https://img.shields.io/badge/platforms-Docker%20%C2%B7%20Unraid%20%C2%B7%20macOS%20%C2%B7%20Windows%20%C2%B7%20Linux-475569?style=flat-square" alt="Supported platforms: Docker, Unraid, macOS, Windows, Linux">
</p>
<p align="center">
  <a href="#quick-start-docker-compose-and-unraid">Quick Start</a> •
  <a href="#hardware-acceleration-gpu">GPU Transcoding</a> •
  <a href="#remote-workers-macos-windows-and-linux-sidecars">Remote Workers</a> •
  <a href="#documentation">Docs</a> •
  <a href="#frequently-asked-questions">FAQ</a>
</p>
<p align="center">
  <a href="https://github.com/Jellman86/optimisarr" target="_blank" rel="noopener noreferrer">
    <img src="https://img.shields.io/badge/%E2%AD%90%20Enjoying%20Optimisarr%3F-Star%20the%20project-F4C430?style=for-the-badge&labelColor=F4C430&color=D4A017&logo=github&logoColor=000000" alt="Star Optimisarr on GitHub">
  </a>
</p>
<p align="center"><sub>If Optimisarr saves you space, starring the repo helps other homelab and media-server users find it.</sub></p>

**Optimisarr is a self-hosted Docker media library optimizer built around FFmpeg.** It scans video, music, and photo libraries, re-encodes or cleans up eligible files to reclaim disk space, verifies every output against configurable quality and integrity gates, and quarantines originals for rollback instead of deleting them in place.

Built for **Plex**, **Jellyfin**, **Emby**, **Sonarr**, **Radarr**, and **Immich** libraries, Optimisarr transcodes to **HEVC (H.265)**, **AV1**, **H.264**, **AAC/MP3/Opus**, and **WebP/JPEG** using **CPU**, **NVIDIA NVENC**, **Intel Quick Sync (QSV)**, **AMD AMF**, **VA-API**, or **Apple Silicon VideoToolbox** on paired Mac, Windows, and Linux sidecars.

## Why Optimisarr?

- **No blind replacements.** Every output must pass configured decode, frame-count, timing, stream-retention, size-saving, and perceptual quality checks (VMAF for video, Zimtohrli for audio and soundtracks, SSIM and SSIMULACRA2 for still images) before the original is touched.
- **Quarantine and rollback by default.** Fresh installations start with **Lock replacing (dry-run)** on. When replacement runs, Optimisarr moves the original into Quarantine first so you can compare and roll back, or optionally write optimised copies to a separate folder without touching the library at all.
- **Automatic per-title quality tuning.** Adaptive VMAF tests bounded early, middle, and late samples before the full encode to pick the smallest encoder setting that still meets your visual target, rather than guessing one fixed CRF or CQ for every title.
- **Playback-aware and import-aware.** Processing pauses automatically while Plex, Jellyfin, or Emby has active streams (showing who is watching what), and respects active Sonarr and Radarr imports.
- **One coordinator, optional multi-OS workers.** Run everything inside one Docker or Unraid container, or pair native macOS, Windows, and Linux sidecars to offload encoding and strict verification to idle desktops and GPUs without sharing your media folders.

<p align="center">
  <img src="docs/images/optimisarr-dashboard-dark.png" alt="Optimisarr dashboard in dark mode showing total space saved, fleet CPU and GPU meters, an in-flight transcode, daily savings, and recent results" width="100%">
</p>
<p align="center">
  <img src="docs/images/optimisarr-queue-dark.png" alt="Optimisarr queue in dark mode showing active GPU transcoding, encoder telemetry, and verification controls" width="100%">
</p>
<p align="center"><sub>All media shown in screenshots is fabricated test data created for documentation; no copyrighted material is used.</sub></p>

## Key capabilities

### Video, audio, and photo optimisation

- **Multiple libraries and presets.** Configure separate Film, TV, Music, Photo, and Other libraries with their own presets (**Compatibility H.264**, **Balanced HEVC**, **Efficiency AV1**, **Remux**, **Track cleanup**, or **Scott's Settings** for HEVC + SDR tone mapping + stereo AAC), or tune every setting individually after setup.
- **Adaptive per-title VMAF for video.** New video re-encode libraries default to **Smallest file that meets the target** (adaptive per-title VMAF), with fixed-CRF/CQ modes one click away. Model selection (HDTV/4K), frame alignment, and HDR-to-SDR reference tone mapping are handled automatically.
- **Music and soundtrack compression.** Optimise standalone audio libraries (FLAC, WAV, ALAC, and optional lossy re-encodes) to AAC, MP3 (preserving embedded cover art), or Opus, with loudness drift, clipping, and Zimtohrli perceptual audio quality checks.
- **Photo libraries and iPhone HEIC/HEIF support.** Optimise JPEG, PNG, WebP, and tiled HEIC/HEIF photos (including EXIF orientations 1 to 8, Display P3 ICC profiles, and up to 26 MP stills) with SSIM and SSIMULACRA2 perceptual quality gates, suited to self-hosted photo stores such as Immich.
- **Preview and Personal quality check.** Try resolved library settings on a single file before queueing (60-second frame-aligned preview for long video; full preview for audio and images), or run a blind side-by-side **Personal quality check** on your own screen or speakers to pick the smallest setting you cannot tell from the original.
- **Exact-copy inspection.** Scan a library for bit-for-bit duplicate files and review them before taking action.

### Safety, verification, and logs

- **Fail-closed verification pipeline.** Video checks cover full decode, resolution, bit depth, chroma sampling, encoder profile, duration tolerance, stream retention, HDR/colour metadata, size reduction, and VMAF. Files that fail size savings or fail after one higher-quality VMAF retry are automatically excluded (reversibly, per library) instead of looping forever.
- **Per-library automation with explicit guardrails.** Set per-library auto-optimise windows, keep manual replacement review, opt in to **Replace the original automatically** (still quarantining the original first), or use **Save optimised files in another folder** with a side-by-side **Compare files** view on **Job details**.
- **Readable logs everywhere.** Every job writes its own readable log across server and sidecar attempts, and paired sidecars stream their operational logs to the server. Filter to problems, search, follow live, copy, or download as text or JSON with **Hide file names** applied consistently.

### Dashboard, integrations, and localisation

- **Operational Svelte 5 UI.** Track lifetime space saved (**Originals** vs **Now**, 7- and 30-day velocity, per-library breakdown), **Fleet** CPU/GPU meters and worker issues, live **In flight** progress with unprivileged CPU/GPU telemetry, **Saved per day**, **Recent results**, and **Needs you** decisions.
- **Synced themes and 11 languages.** Switch between **Pulse**, **Green**, and **Blue** colour schemes in **Settings → System → Appearance** (synced across browsers and all three sidecars in light and dark mode, with per-browser **Colour-blind mode**). Available in 11 languages (`en`, `de`, `es`, `fr`, `it`, `ja`, `pl`, `pt`, `ru`, `vi`, `zh`) with a searchable flag picker and automatic browser locale detection.
- **Media-server and \*arr integrations.** Pause on active Plex, Jellyfin, or Emby playback, trigger library rescans after replacement, honour Sonarr and Radarr active imports, send webhook/Discord/Telegram/ntfy/Apprise notifications, and back up or restore configuration.

## Remote workers (macOS, Windows, and Linux sidecars)

Keep the Docker container as the coordinator and pair workers on other machines to offload encoding and optional strict verification. Pairing is always explicit via a one-time code, workers never mount your media folders, and replacement stays strictly on the server. Each library chooses **Server only**, **Prefer a worker**, or **Workers only**.

- **[macOS menu-bar app](sidecars/macos/README.md):** native Apple Silicon app with VideoToolbox hardware encoding, optional RAM-disk scratch for adaptive quality search, live job progress, pause controls, and synced themes. Signed, notarised, and stapled with Apple Developer ID.
- **[Windows tray app](sidecars/windows/README.md):** native tray monitor and Windows service supporting NVIDIA NVENC, Intel QSV, AMD AMF, and CPU encoding with configurable work folder and 1 to 4 concurrent jobs. Distributed as an **unsigned Windows preview** MSI and updater ZIP (clearly labelled in each release).
- **[Linux container sidecar](docs/setup/linux-sidecar.md):** Docker and Unraid container (`ghcr.io/jellman86/optimisarr-sidecar:latest`) with a localised web UI in all 11 languages, browser pairing, CPU/Intel QSV/VA-API/NVIDIA NVENC support, and bounded tmpfs scratch.

| Mac menu bar | Windows tray |
|---|---|
| <img src="docs/images/optimisarr-sidecar-macos-encoding.png" width="330" alt="Optimisarr macOS menu-bar monitor showing active VideoToolbox encoding, elapsed time, and resource readings"> | <img src="docs/images/optimisarr-sidecar-windows-encoding.png" width="330" alt="Optimisarr Windows tray monitor showing active encoding stage, elapsed time, and resource readings"> |

See [worker setup and placement](docs/setup/remote-workers.md), the [screenshot gallery](docs/usage/screenshots.md), and [GitHub Releases](https://github.com/Jellman86/optimisarr/releases) for downloads, checksums, and corresponding GPL media-tool source archives.

## Quick start (Docker, Compose, and Unraid)

### Prerequisites

- Docker Engine with the Compose plugin (`docker compose`), or an Unraid server using the shipped Community Applications templates ([Unraid setup guide](docs/setup/unraid.md)).
- Read and write access to the media folders you mount into the container.
- One host storage root mounted at `/data` (with media, work, and quarantine beneath it) so replacements use atomic moves instead of cross-filesystem copies.
- A real backup of media you cannot replace. Quarantine and rollback protect against bad encodes, not disk failure.

### Run with Docker

Stable releases publish to `ghcr.io/jellman86/optimisarr:latest` (and pinned `:X.Y.Z` tags). Development builds publish to `:dev`.

```bash
mkdir -p ./optimisarr-config /path/to/storage/{media,.optimisarr/work,.optimisarr/trash}
sudo chown -R 1000:1000 ./optimisarr-config /path/to/storage
```

```bash
docker run -d --name optimisarr \
  -p 8787:8787 \
  -e PUID=1000 -e PGID=1000 -e TZ=Europe/London \
  -e OPTIMISARR_ADMIN_TOKEN='change-this-long-random-token' \
  -e OPTIMISARR_WORK_DIR=/data/.optimisarr/work \
  -e OPTIMISARR_TRASH_DIR=/data/.optimisarr/trash \
  -v ./optimisarr-config:/config \
  -v /path/to/storage:/data \
  ghcr.io/jellman86/optimisarr:latest
```

Wait for readiness, then open `http://localhost:8787`:

```bash
curl -fsS http://localhost:8787/api/ready
```

A fresh installation opens a resumable five-step setup that verifies mounted paths, free space, filesystem boundaries, permissions, and media tools, starts with **Lock replacing (dry-run)** on, and finishes with **Try one file** so you can inspect a result before anything enters the queue. Completing setup never starts a job.

Ready-to-edit Compose files are included for every runtime:

- [CPU only](compose.cpu.example.yml)
- [NVIDIA NVENC](compose.nvidia.example.yml)
- [Intel QSV](compose.intel-qsv.example.yml)
- [Intel or AMD VA-API](compose.vaapi.example.yml)
- [Combined reference Compose file](compose.example.yml)
- [Linux sidecar Compose file](compose.sidecar.example.yml)

Do not expose port `8787` directly to the internet; place Optimisarr behind an authenticated reverse proxy ([reverse proxy guide](docs/setup/reverse-proxy.md)). `OPTIMISARR_ADMIN_TOKEN` adds a built-in bearer-token backstop for the UI and API.

## Hardware acceleration (GPU)

The container ships with bundled **jellyfin-ffmpeg** (NVENC, VA-API, and Intel iHD/oneVPL userspace drivers) plus a pinned static FFmpeg with **libvmaf** for perceptual video verification. Choose your policy under **Settings → Encoding → Queue → What does the encoding** (**Automatic** by default). **Settings → System → Tools** confirms every GPU encoder with a real test encode rather than guessing from device files, and hardware decoding (**NVDEC**, **QSV**, **VA-API**) is enabled by default with automatic CPU-decode fallback. Live GPU usage in the Queue detail view uses unprivileged reads (`nvidia-smi` or per-process DRM `fdinfo`), so no extra container capabilities are required.

- **NVIDIA (NVENC / NVDEC):** install the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/install-guide.html), pass `--gpus all`, and set `NVIDIA_DRIVER_CAPABILITIES=compute,video,utility` (`video` exposes NVENC/NVDEC; without it FFmpeg fails to load `libnvidia-encode.so.1`).
- **Intel (QSV / VA-API) and AMD (VA-API):** map `/dev/dri` and add the container to the host `render` group:

  ```bash
  docker run -d --name optimisarr \
    --device /dev/dri:/dev/dri \
    --group-add "$(getent group render | cut -d: -f3)" \
    ... ghcr.io/jellman86/optimisarr:latest
  ```

See the [hardware acceleration guide](docs/setup/hardware-acceleration.md) and the maintained [hardware validation matrix](docs/setup/hardware-validation-matrix.md) for what has been tested on physical GPUs (Intel QSV encode/decode and NVIDIA NVENC are hardware-validated; AMD VA-API, NVIDIA NVDEC, and AMD AMF project-side testing remain tracked on the matrix).

## Frequently asked questions

**Does Optimisarr delete my original files?**
No. Fresh installs start with **Lock replacing (dry-run)** on. Even after you unlock replacing, Optimisarr verifies the new file first and moves the original into Quarantine so you can compare and roll back until you approve purge or your configured retention window expires. You can also save optimised files to a separate folder and leave your library untouched.

**How is Optimisarr different from a typical FFmpeg batch transcoder?**
Optimisarr treats verification and rollback as the default path, not an optional plugin. It probes real encoder support before advertising GPUs, runs adaptive per-title VMAF search so complex titles are not crushed by a blind fixed CRF, checks audio loudness/clipping/Zimtohrli and image SSIM/SSIMULACRA2, pauses when someone is watching Plex/Jellyfin/Emby, and lets you pair Mac, Windows, and Linux sidecars without mounting your media share on worker machines.

**Can I run Optimisarr on Unraid, Synology, TrueNAS, or a Linux homelab?**
Yes. Any Linux host running Docker Engine works, and Unraid templates (`unraid/optimisarr.xml` and `unraid/optimisarr-sidecar.xml`) are maintained and checked in CI. See [getting started](docs/setup/getting-started.md) and the [Unraid guide](docs/setup/unraid.md).

**Does it work with Plex, Jellyfin, Emby, Sonarr, Radarr, and Immich?**
Optimisarr integrates directly with Plex, Jellyfin, and Emby (playback-aware pauses and library rescans) and Sonarr and Radarr (import-aware exclusions and webhook support). For photo libraries such as Immich, Optimisarr optimises HEIC/HEIF, JPEG, PNG, and WebP folders with EXIF orientation preservation and SSIM/SSIMULACRA2 quality verification.

## Project status

Optimisarr is early-stage software maintained in spare time, with no support SLA or fixed release schedule. Test it on a small sample library first and keep backups of media you cannot replace.

## Documentation

Start with the [documentation index](docs/index.md):

- **Setup:** [getting started](docs/setup/getting-started.md), [Unraid](docs/setup/unraid.md), [configuration](docs/setup/configuration.md), [hardware acceleration](docs/setup/hardware-acceleration.md), [remote workers](docs/setup/remote-workers.md), [Linux sidecar](docs/setup/linux-sidecar.md), [reverse proxy](docs/setup/reverse-proxy.md)
- **Usage & safety:** [user workflow](docs/usage/workflow.md), [personal quality check](docs/usage/personal-quality-check.md), [exact copies](docs/usage/exact-copies.md), [safe replacement and rollback](docs/operations/safe-replacement.md), [media-server integrations](docs/integrations/media-servers.md), [screenshot gallery](docs/usage/screenshots.md)
- **Reference:** [API reference](docs/api.md), [OpenAPI contract](docs/openapi.json), [glossary](docs/glossary.md), [troubleshooting](docs/troubleshooting/diagnostics.md), [known issues](KNOWN_ISSUES.md), [code signing policy](CODE_SIGNING_POLICY.md)

## Development

Engineering standards and commands live in [`CLAUDE.md`](CLAUDE.md):

```bash
dotnet build Optimisarr.slnx      # backend
dotnet test  Optimisarr.slnx      # tests
cd web && npm run check           # frontend type/lint check
cd web && npm run test:e2e        # Playwright end-to-end suite
cd web && npm run dev             # frontend dev server (proxies /api to :8787)
```

## License

Optimisarr is licensed under the [GNU General Public License v3.0](LICENSE). The published Docker image also bundles GPL-licensed FFmpeg distributions ([jellyfin-ffmpeg](https://github.com/jellyfin/jellyfin-ffmpeg) and [static-ffmpeg](https://github.com/wader/static-ffmpeg)), which remain under their own licenses.

## Project references

- [Changelog](CHANGELOG.md)
- [Known issues](KNOWN_ISSUES.md)
- [Product and architecture](docs/product-and-architecture.md)
- [Roadmap](docs/roadmap.md)
- [Engineering standards](CLAUDE.md)
- [Security policy](SECURITY.md)
- [Support](SUPPORT.md)
- [Contributing](CONTRIBUTING.md)
- [Code of Conduct](CODE_OF_CONDUCT.md)
