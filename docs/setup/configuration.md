# Configuration and scheduling

Settings are stored in `/config/optimisarr.db`; idempotent EF Core migrations
run at startup.

Screenshots in this page use fabricated dummy media created for documentation.
No copyrighted material is used.

## Appearance

Appearance follows the browser or system theme by default, including changes while the page is open.
The theme button first pins the opposite scheme, then the other scheme, then returns to following
the system. Existing saved light/dark choices are retained.

Pulse moves while work is running and settles when it stops. With reduced motion
enabled, the app uses still poses for idle and active work. Browser tabs always
use still icons. Installed sidecars pick up the artwork when you update them.

Choose **Pulse** (violet), **Green** or **Blue** under **Settings → System → Appearance**.
The colour scheme persists on the server and syncs across browsers and paired
Linux, Windows and macOS sidecars, updating the web UI, browser tab favicon,
Windows tray icon and monitor window, and macOS menu-bar icon, app icon and
popover in light and dark mode. Colour-blind mode remains local to each browser.
The Linux sidecar page also offers a colour scheme selector and colour-blind
switch in its footer.
The icon, tab, actions such as **Save**, current selection, verification and successful
results follow the chosen colours. A matching band advances as a file encodes.
Paused work stays gold and errors stay raspberry. Look for the stage name and percentage beside the bar.

On the dashboard, **Total space saved** compares **Originals** with **Now** on
one scale (grey shows the space still used and the colour band shows the space
reclaimed), adds 7-day and 30-day savings velocity with a sparkline, average
saving per file, a clickable **Reclaimable** quarantine shortcut, and a
per-library breakdown. **In flight** leads with the first running job over its
cached film frame or artwork and shows encoding speed and time left once
reported by the encoder. A gold extension and a plus sign mean a file grew.
In **Saved per day**, the height of each bar shows the saving. The dashed
line marks the daily average, including quiet days. Tap a day to keep its
figures on screen. Tap it again to return to the total. In **Fleet**, a filled
dot means a machine is online, an empty ring means it is offline (with old CPU
and GPU readings hidden), and segmented CPU/GPU meters show load per machine.
Select the **issue** button in the **Fleet** header to read worker problem
messages, and check **Needs you** beside the page title for pending decisions.

Turn on **Settings → System → Appearance → Colour-blind mode** for thicker
progress bars, static stripes during encoding, diamond stage markers and
stronger outlines. Savings bars use stripes and the daily chart uses a single
colour. Selected tabs and filters are underlined, and selected cards have an
inset outline. Warning badges have dashed outlines and error badges have solid
ones. CPU and GPU readings keep their labels and percentages, with notches
on the GPU meter. This browser follows your system’s increased contrast
preference until you choose a setting here. The change takes effect immediately
and leaves other browsers alone. The Linux sidecar has its own switch at the
bottom of its page.

| Standard | Colour-blind mode |
| --- | --- |
| ![Encoding with a colour band](../images/optimisarr-progress-dark.png) | ![Encoding with static stripes and a diamond marker](../images/optimisarr-progress-colour-blind-dark.png) |

![Colour-blind mode in Appearance](../images/optimisarr-settings-appearance-dark.png)

## First-run setup

A genuinely new database opens setup before the normal dashboard. It has five steps, each about one
thing. Progress is saved after each step, so refreshing or restarting resumes where you left off.
The answers on **Your files** are applied when setup finishes; after a reload that step shows the
server's values again, so a draft left in a browser can never switch dry-run off.
Nothing in setup encodes, replaces or deletes a file.

1. **This machine.** Each thing Optimisarr needs is tested and reported in a sentence: the media
   tools, the settings folder, the working space, Quarantine, and whether replacing a file will be a
   fast rename or a slower checked copy. Filesystem and mount identity are under **Technical
   details**, which opens by itself when something needs fixing. A failed line says what is wrong
   and gives steps for a local install, Docker Compose, Unraid or TrueNAS. **Test again** reruns the
   real checks; it never claims to create a host mount or change host permissions. A hardware
   encoder that passed a test encode is pre-selected, with **CPU only** as the other choice. When
   setup is run again on a server that already has a hardware encoder saved, keeping that encoder is
   offered too and is the default, including when it did not pass the test this time, which the
   line says. The
   picture quality check gets a sentence about what it costs on this machine; setup never offers to
   turn it off. Continue is off, and says why, while a required tool or folder is missing.
2. **Your library.** A name, what is in it, a folder and, for film and TV, one of three presets. A
   music or photo library is saved without a picture check, which only video can have. A
   summary under the form says what the library will do, worked out from the values about to be
   saved. Saving a library looks through its folder for files straight away. That only reads them.
   The three presets are starting points, and a note under them says so. After setup, **Libraries → ⋯ →
   Configure** also has the clean-ups that don't re-encode, removing audio and subtitle languages you
   don't want, one more preset and every individual setting.
3. **Your other apps.** Optional. Sonarr and Radarr, and Plex, Jellyfin or Emby, each with what it
   prevents. The forms are the ones in **Settings → Download managers** and **Settings → Media
   servers**, and you can add them there later. A connection is counted as soon as it is saved.
   Continue is off while something typed into a library or connection form has not been saved.
4. **Your files.** What happens after a file passes its checks: replace the original after you press
   Replace, or save the optimised file in another folder. Replacing automatically is not offered
   here; turn it on per library once a file has passed and you are happy with it. You also choose
   how long originals stay in Quarantine (until you approve each one, or a number of days and then
   deleted) and whether to start with replacing locked (dry-run).
5. **Try one file.** Suggestions from the files found so far, each with **Optimise this file…**.
   Choosing one finishes setup and opens that file's plan; nothing is queued until you press
   **Queue this file** there. **Finish and open the dashboard** finishes without choosing. The step
   also lists what you set up, one line per step, each with **Change**.

Finishing setup does not itself enqueue, encode, replace or delete a file. When you run setup again
on a server whose library already optimises automatically, the last step says that the library can
start work on the files found, within its schedule, instead of saying nothing else will start.

The server refuses to finish setup while FFmpeg or ffprobe is missing, whatever the page shows.

Fresh installations start in dry-run with one concurrent job. Every new library has automatic
enqueue and automatic replacement disabled. New video re-encode libraries start on Adaptive
per-title VMAF with the Visually lossless target; non-video and remux-only libraries keep VMAF off. Existing
installations upgraded from an older release never see the wizard automatically. To revisit it
without deleting or resetting any configuration, use **Settings → System → First-run setup → Run
setup again**.

![Encoding settings showing primary media slots and advanced workload lanes](../images/optimisarr-settings-general-dark.png)

**Settings → Encoding → Jobs at once** sets how many videos this server works on at the same time.
Start with 1. Music and photo jobs use a free place too. Open **Extra jobs alongside video** to let
small jobs run beside a video instead of waiting for it. **Automatic** goes by this server's
processor and memory. **Manual** lets you set 0 to 4 extra music and photo jobs, and how many worker
results (1 to 4) are checked at once. **What that gives** shows the outcome before you save. Workers
have limits of their own. The Queue page shows what is running, what is waiting, and why.

## Admin token

Optimisarr is intended to run on a trusted network or behind an authenticated
reverse proxy. For a built-in backstop, set `OPTIMISARR_ADMIN_TOKEN` to a long
random value before starting the container:

```yaml
environment:
  OPTIMISARR_ADMIN_TOKEN: "change-this-long-random-token"
```

When the token is set, the web UI asks for it before loading operational data.
API clients must send it as a bearer token:

```bash
curl -H "Authorization: Bearer change-this-long-random-token" \
  http://localhost:8787/api/settings
```

`/api/health`, `/api/ready`, and `/api/auth/status` remain open for health
checks and startup detection. If the token is not set, Optimisarr behaves as it
did before and logs a warning at startup.

## Logging and server environment variables

Configure job and server logs under **Settings → System → Logging** (or override any setting with
its environment variable). When a valid environment variable is set, its setting stays visible in
Settings as locked and names the variable that set it. An invalid variable is ignored with a warning
at startup and beside the setting. Removing the variable restores the last saved setting.

| Variable | Default | Purpose |
|---|---|---|
| `OPTIMISARR_CONFIG_DIR` | `/config` | Folder for `optimisarr.db` and the default `logs/` subfolder. |
| `OPTIMISARR_WORK_DIR` | `/work` | Temporary transcode scratch folder (keep inside `/data` for atomic moves). |
| `OPTIMISARR_TRASH_DIR` | `/trash` | Quarantine folder for rollback originals (keep inside `/data` for atomic moves). |
| `OPTIMISARR_LOG_LEVEL` | `Normal` | Job and server log detail: `Normal` or `Verbose`. Locks the web setting when set. |
| `OPTIMISARR_LOG_DIR` | `<config>/logs` | Folder for `jobs/` and `server/` log files. Cannot overlap a library, work, or quarantine folder. Locks the web setting when set. |
| `OPTIMISARR_LOG_KEEP_DAYS` | `90` | Days to retain finished job logs (`1` to `3650`, or `0` to keep until the job is deleted). Locks the web setting when set. |
| `OPTIMISARR_LOG_MAX_MB` | `500` | Maximum total disk budget for job logs in megabytes (`50` to `102400`, i.e. 50 MB to 100 GB). Locks the web setting when set. |
| `OPTIMISARR_ADMIN_TOKEN` | unset | Optional bearer token protecting the admin UI and `/api` routes. |
| `OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS` | `true` | Set `false` to disable remote workers for this deployment (locks the web switch). |
| `OPTIMISARR_FFMPEG` | bundled | Override the production FFmpeg executable path. |
| `OPTIMISARR_FFPROBE` | paired | Override the ffprobe executable path. |
| `OPTIMISARR_FFMPEG_VMAF` | bundled | Override the FFmpeg executable used for `libvmaf`, loudness, image SSIM, and still-image encoding. |
| `OPTIMISARR_FFPROBE_VMAF` | bundled | Override the ffprobe executable paired with `OPTIMISARR_FFMPEG_VMAF` for HEIF Tile Grid orientation probing. |
| `OPTIMISARR_FFMPEG_VMAF_CUDA` | unset | Optional CUDA-capable VMAF FFmpeg path. |
| `OPTIMISARR_EXIFTOOL` | `exiftool` | Override the ExifTool executable path for image metadata checks. |
| `OPTIMISARR_AUDIO_QUALITY` | bundled | Override the native audio perceptual metric executable path. |
| `OPTIMISARR_IMAGE_QUALITY` | bundled | Override the native image perceptual metric executable path. |
| `OPTIMISARR_VMAF_SHADOW_SERVER` | unset | Set `1` to enable bounded paired v0/v1 VMAF shadow comparisons on the server. |
| `ASPNETCORE_URLS` | `http://0.0.0.0:8787` | Listen address and port inside the container. |
| `PUID`, `PGID`, `UMASK`, `TZ` | `1000`, `1000`, `002`, `UTC` | Container process ownership, file mode mask, and timezone. |

Settings backups include the log level and both retention settings, but not the log folder, which
belongs to one machine. See [Troubleshooting](../troubleshooting/diagnostics.md#job-logs-and-server-logs)
for details on log viewing, hiding file names, retention, and worker log delivery.

## Remote workers

Windows, macOS and Linux sidecars can encode video, measure VMAF, and perform the full
verification workload. Availability and the saved worker switch default on for fresh installations;
existing settings are preserved. Pair and manage machines in **Settings → Remote workers**.
Use **Settings → Files & safety → Remote workers** to disable activity without deleting pairings.
The existing `OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS=false` environment override disables
the feature for the deployment; an unset variable leaves it available.

Work placement is per library: **Libraries → Configure → Schedule & replace →
Where this library's work may run**. Choose **Here or on a worker**, **Only on this server**,
**Prefer a worker**, or **Only on workers**. **Workers check what they encode** defaults on for
new installations; existing settings are preserved. You can change it in **Settings → Files & safety → Remote workers**.

See [Remote workers and sidecars](remote-workers.md) for installation, the ten-minute preference
window, strict verification, and the work that remains on the container. For a Linux worker,
use the [Linux container setup guide](linux-sidecar.md).

## Library workflow

Each library has its own root, media type, rule profile, and processing policy.
The Inventory explains why every file is eligible or skipped.

**Configure** opens that library's overview: what it does, in sentences worked out from its settings.
A video re-encode library chooses how quality is decided under **Video → Quality → How quality is
chosen**, one control with three answers:

- **Smallest file that meets the target** (adaptive per-title VMAF, the default for new video re-encode libraries) first encodes deterministic early, middle, and late
  video-only samples at no more than four encoder-specific values and selects the smallest measured
  candidate that clears the library target. Missing or contradictory evidence falls back to the fixed setting;
  the final file still runs every normal verification gate.
- **Fixed setting, checked against the target** uses the preset or changed quality directly, then runs the normal
  full-output verification and one bounded VMAF-only recovery retry.
- **Fixed setting, no picture check** uses the same quality and turns the VMAF gate off.

The first adds up to twelve 40-second sample encodes before each full encode. Choose a fixed
setting to avoid that preparation cost. **Quality target** is one named level with its three numbers
shown beside it (whole file, weakest scenes, worst frame); **Custom** edits the three numbers in
place. **How much of the file is checked** chooses three samples, the whole file, or the whole file
at every third frame; any other saved combination is kept and shown as it is. VMAF has no global setting: every video library owns its policy. Upgrades copy
the former global policy into each existing library so behaviour does not change unexpectedly.

| Control | Behaviour |
|---|---|
| Library scan interval | Rescans every enabled library at the configured interval (one hour by default), the only scheduling control in global settings. Scanning also runs once at startup. A Sonarr or Radarr [import webhook](../integrations/media-servers.md#import-webhook) picks up an imported file straight away instead. |
| Jobs at once | How many videos are encoded or fully checked at the same time. Music and photo jobs use a free place too. **Extra jobs alongside video** adds places for small jobs and for checking worker results. |
| CPU thread limit | **No limit** by default. **Limit each job** limits FFmpeg CPU usage where applicable, and how many pictures AI upscaling saves at once on this server. Workers are not affected. |
| Free space on the work disk | **Wait when space runs low** holds new jobs while `/work` has less than this left (10 GiB by default). **Start jobs anyway** turns the check off. |
| What does the encoding | Automatic, CPU, NVIDIA NVENC, AMD AMF, Intel QSV, or VA-API. Only what passed this server's own test can be chosen, and the page says which video formats it can make: a library that saves another format would fail. CPU is a software-encoding policy and also binds remote workers: they use their proved CPU encoder, and a worker that proved none is not offered video re-encodes. A vendor mode names this server's GPU family only; workers then use the best hardware they proved, as under Auto. |
| Hardware decoding | Uses GPU decode with hardware encoders when possible, including eligible SDR VMAF passes. Runtime failures fall back to CPU decode, and a below-floor accelerated VMAF result is confirmed in software before rejection. |
| How HDR is turned into SDR | Software is the compatible default. Hardware uses Intel QSV or VA-API for a freshly confirmed non-Dolby-Vision HDR10/PQ source under an existing **Tone-map to SDR** library rule when hardware decoding is active, and retries once with software if that path fails. HLG, Dolby Vision, unknown transfer metadata, VMAF-gated work, and disposable comparisons retain the software transform. |

There is no global processing window: *when* work runs is set per library (see
below). Manually queued jobs in a library with auto-optimise enabled also obey its
window; libraries without auto-optimise have no window.

![Library Video page with what to do, the preset, format, quality, picture, encoder and AI upscaling sections](../images/optimisarr-library-encode-dark.png)

## Media toolchain overrides

The published container configures a matched Jellyfin FFmpeg/ffprobe pair automatically. Custom
installations can select the production transcoder with `OPTIMISARR_FFMPEG`; Optimisarr derives a
sibling `ffprobe` from an absolute FFmpeg path so probing and verification interpret streams with
the same build. Set `OPTIMISARR_FFPROBE` only when the paired probe lives elsewhere. The independent
`OPTIMISARR_FFMPEG_VMAF` command supplies libvmaf, loudness, and image-SSIM measurement.
`OPTIMISARR_FFMPEG_VMAF_CUDA` may point at a purpose-built NVIDIA binary that exposes
`libvmaf_cuda`; when unset, the normal VMAF binary is checked for that filter. The CUDA binary is
optional and every unsupported build, GPU, driver, or source falls back to the normal software
measurement. `OPTIMISARR_EXIFTOOL` can select a non-PATH ExifTool binary.

```yaml
environment:
  OPTIMISARR_FFMPEG: /opt/media/ffmpeg
  OPTIMISARR_FFPROBE: /opt/media/ffprobe
  OPTIMISARR_FFMPEG_VMAF: /opt/media/ffmpeg-vmaf
  OPTIMISARR_FFMPEG_VMAF_CUDA: /opt/media/ffmpeg-vmaf-cuda
  OPTIMISARR_EXIFTOOL: /opt/media/exiftool
```

The standard image already provides the normal FFmpeg, ffprobe, VMAF, and ExifTool values. The CUDA
VMAF override is optional; leave it unset unless supplying a compatible NVIDIA build. Do not
override the standard values unless supplying a complete, tested replacement toolchain.

## Per-library verification gates

`OPTIMISARR_VMAF_SHADOW_SERVER=1` opts the main container into bounded paired v0/v1 research
measurements. It adds server CPU work even for sidecar-verified candidates, with up to two minutes
of extra finalisation per sampled job. Existing VMAF gates still decide replacements. It is off by
default; see the [decision and evidence guide](../development/vmaf-shadow-decision.md) before enabling.

A library has an **Overview** and one page per topic: **Which files**, **Video**, **Audio &
subtitles**, **Images** (photo and mixed libraries), **Checks**, and **Schedule & replace**. A page
that cannot apply is left out, so a film library has no Images page and a music library has no
Video page. Every control for a topic is on its page; there are no Advanced pages. Moving between
pages keeps the current draft, and **Save** saves all pages together. Bookmarks to the earlier
stage and Advanced pages open the page that took them in.

The **Overview** says what the library does in plain sentences, one line per page, each with an
**Edit** button. It is written from the settings, including unsaved changes. A line carries a tag
when a setting changes the picture, renames files, removes tracks or deletes originals after a
number of days.

Each setting has a sentence that is always visible, and **More about this** opens a longer
explanation over the page. A tag on the row means the setting, as set now, changes the picture or
removes tracks. A control that cannot apply stays in view, disabled, with the reason and where to
change it: for example a bitrate cap under Intel Quick Sync, the schedule while **Optimise
automatically** is off, or AI upscaling while it is off in Settings.

A preset is a starting point. Choosing one fills in its values; each value then says **From
Balanced**, or **Changed by you** with what the preset uses and a **Reset**. The preset shows as
**Balanced preset · 2 changes** rather than a separate "Custom" state. **What each preset sets**,
under the preset buttons, lists the server's own values for every built-in preset side by side.

![Library Checks page listing the checks that are always on, then the optional ones with their tolerances](../images/optimisarr-library-checks-dark.png)

Every job must pass decode health, output readability, and the media-kind checks
that apply to it. Video jobs also have an always-on structural comparison: the output codec must
match the resolved target (or the source for a remux), resolution must not change without a resize
policy, bit depth and chroma sampling may not be reduced, and ffprobe must report a coherent output
profile. These checks are independent of VMAF because perceptual quality alone cannot prove the
requested codec or signal structure was retained. Open **Libraries**, edit a library, and use
**Checks** to tune its applicable checks. The page lists the checks that are always on first. Optimisarr shows only controls that can affect
the selected media type:

| Gate | Applies to | Default |
|---|---|---|
| Length may differ by | Video and audio | On, 1% |
| Require audio tracks retained | Video and audio | On |
| Require subtitle tracks retained | Video | Off |
| Require output smaller than original | Video, audio, image | On |
| Perceptual quality (VMAF) | Video re-encodes | Visually lossless for new video re-encode libraries; existing saved policies are unchanged |
| Loudness must stay the same (EBU R128) | Video and audio | Off |
| No new distortion on loud sounds (true peak) | Video and audio | Off |
| Older picture check (SSIM) | Images | On, 0.95 |
| Keep camera details and colour | Images | On |
| Image quality (SSIMULACRA2) | Supported still images | Off; 80 is suggested when you turn it on |

Enabled measurement gates fail closed. If Optimisarr cannot measure an enabled
VMAF, loudness, true-peak, SSIM, or metadata gate, the job fails instead of
becoming replaceable. VMAF is skipped for remux-only work because those jobs copy
the encoded video frames unchanged. New video re-encode libraries enable the Visually lossless VMAF
tier and score three representative windows by default. This still adds bounded encode-and-score
work and can dominate a run on modest hardware; choose Fixed and turn the gate off when that cost is
not appropriate. Each library configuration page offers named tiers (Space-saver through Archival)
and custom floors. While the gate is off, the structural, duration, and size gates plus quarantine rollback
still guard every replacement. Existing installations copy their former global verification values
to every library during migration, so updating does not silently weaken or strengthen an existing
policy. When enabled, **Score three representative samples** measures deterministic 40-second
windows near the beginning, middle and end of long files. The weakest window controls the tail
floors. **Frame sampling** can score every Nth frame from 1–10; 1 is the conservative default,
because skipped frames cannot participate in the percentile or catastrophic floor. Image SSIM and EXIF/ICC
retention are enabled for new installations; existing saved
opt-outs remain unchanged. SSIM uses
explicit reference dimensions, aligned timebases, full-range planar RGB/RGBA, and includes alpha
when the source may carry it. Before verification, ExifTool copies EXIF and ICC while deliberately
excluding orientation, embedded previews, and stale raster dimensions from the old image.

No libvmaf model or filter configuration is required in the UI. Optimisarr prepares
both streams at the original's resolution with bicubic scaling, aligns their
timebases and starting timestamps, resamples both onto the source's measured picture cadence before
selecting sampled windows, normalises colour range and pixel format, and
uses bounded automatic threading. It selects Netflix's `vmaf_v0.6.1` HDTV model
for HD material and `vmaf_4k_v0.6.1` when either source axis reaches UHD. If a job
intentionally converts HDR to SDR, the reference receives the same production
tone-map before comparison; HDR-preserving jobs keep both streams in the matching
HDR transfer domain. SDR jobs follow the selected encoder's hardware decode path when Hardware
decoding is enabled: QSV/VA-API download decoded frames for CPU VMAF, while a compatible NVIDIA
build can use NVDEC, `scale_cuda`, and `libvmaf_cuda` end to end. Hardware attempts always retry in
software on failure. A VMAF-gated HDR→SDR job always uses the established software production
tone-map so its reference receives the identical transform. Only VMAF is
requested during this gate; the older incidental PSNR/SSIM report fields remain nullable. The model,
sampling interval, and preparation used are recorded in the result.

The 93 harmonic-mean, 80 fifth-percentile and 50 catastrophic-frame floors are Optimisarr's conservative
replacement guardrails, not universal scores promised by Netflix. VMAF is most
useful for compression and scaling damage; the independent decode, duration,
stream, HDR-signal, colour, timestamp, and A/V-sync checks remain equally important.
Netflix does not publish a general HDR VMAF model: for HDR-preserving work Optimisarr
compares both streams in the same HDR transfer domain, which remains a useful
full-reference compression check, but its absolute threshold is less formally
calibrated than the SDR viewing models. The default general-purpose profiles exclude
HDR; preserving or tone-mapping it is an explicit library-profile choice.

Encoder quality values are not assumed to be portable between implementations. Software uses the
profile CRF directly; QSV ICQ, NVENC CQ and VA-API QP receive conservative family-specific headroom.
VA-API AV1 has no QP option, so its effective value, shown as AV1-Q, is multiplied by four onto
AV1's 0–255 quantiser index, the same mapping SVT-AV1 uses to turn its 0–63 CRF into that index.
The requested and effective values are stored with each job. Adaptive mode persists its selected
encoder-specific value on the job so a crash, ordinary retry, or higher-quality recovery cannot
silently revert to the library baseline; the selection is not shared with another title. Candidate
comparison uses actual encoded video bytes, not a cross-encoder assumption about quality-number
size. When VMAF is the only failed gate,
Optimisarr makes one automatic higher-quality retry only after a real score was measured. If that
recovery still produces a measured score below the VMAF gate, the file is
automatically excluded from future optimisation and remains reversible from the library's **Excluded**
tab. Missing or unusable VMAF evidence fails closed but cannot trigger that quality retry or immediate
VMAF exclusion. A size-saving failure excludes immediately instead of silently lowering the configured quality;
the same applies when size and VMAF both fail because higher quality would worsen size while lower
quality would worsen VMAF. Other technical or transient failures retain the three-terminal-failure
threshold. Cancelled work and jobs interrupted by a worker restart do not count toward exclusion.

## Audio quality reports and gates (development)

### Choose the encoding settings

Open **Configure → Audio & subtitles** (**Audio** in a music library). Choose the **Audio codec** for standalone
audio, or a **Re-encode to** choice under **Audio in the new file** for video. The
**Audio bitrate** control changes the bitrate for the selected codec:

| Preset | AAC | Opus | MP3 |
|---|---:|---:|---:|
| Space saver | 96 kbps | 96 kbps | 128 kbps |
| Balanced | 128 kbps | 128 kbps | 192 kbps |
| High | 192 kbps | 160 kbps | 256 kbps |
| Very high | 256 kbps | 192 kbps | 320 kbps |

These are encoding starting points. They are not calibrated listening grades, equal-quality
claims across codecs, or audio gate thresholds. Higher budgets usually use more space. AAC
standalone output uses `.m4a`, Opus uses `.opus`, and MP3 uses `.mp3`. Video keeps its separately
chosen video container. Retained surround receives this budget per channel pair; downmixing
to stereo keeps the selected budget.

**Default** clears the bitrate override and follows the selected profile: standalone audio is
normally 128 kbps, or 96 kbps under Scott's Settings; video uses that profile's soundtrack bitrate. **Custom** shows a
number field under the control, where you can enter your own bitrate. Opening or saving a library does not
change existing values. A preset you choose during the edit follows a subsequent codec change;
a loaded or custom bitrate is preserved. The saved policy stores codec and bitrate, so there
is no persistent link to a preset after saving.
When an explicit saved bitrate matches the profile default, the control explains that it
remains saved. Choose **Default** to clear that override and follow future profile changes.

Presets do not enable or change the audio quality gate. They use fixed bitrate unless the
separate experimental **Choose the bitrate for me** choice is used. Copied video audio is unchanged.
For explicitly re-encoded video audio, configure the separate soundtrack report and gate below.

![Audio encoding settings showing named presets, the actual Opus bitrate and output format](../images/optimisarr-audio-encoding-presets-dark.png)

### Tags and cover art in converted files

A converted file keeps the source's tags and embedded cover art. Verification's **Audio metadata and
artwork** check refuses a file that loses or changes a tag, or loses a picture.

AAC files (`.m4a`) store their tags as iTunes atoms, the layout Apple Music, TagLib-based servers
such as Navidrome, and taggers such as Picard read:

- Title, artist, album, album artist, composer, date, genre, comments, lyrics, compilation, and
  the track and disc numbers with their totals use the standard atoms (`©nam`, `©ART`, `trkn`, and
  so on). Sort names use the sort atoms (`soaa`, `soar`, and so on).
- MusicBrainz and AcoustID identifiers use the names Picard gives them, such as
  `----:com.apple.iTunes:MusicBrainz Album Id`, and the language tag (a FLAC `LANGUAGE` comment or an
  MP3 `TLAN` frame) becomes Picard's `----:com.apple.iTunes:LANGUAGE`. Any other tag, such as
  ReplayGain or BPM, keeps its own name as a `----:com.apple.iTunes:` item.
- A track or disc "number" the number atoms can't hold, such as `A1` or `0`, is kept as text under
  its own name instead of the number FFmpeg would read from it.
- Cover art goes into the `covr` atom unchanged. M4A holds JPEG, PNG and BMP pictures, so a file
  with GIF or WebP cover art fails with that reason. Choose MP3 for such a library, or replace the
  art first.
- An ALAC `.m4a` converted to AAC keeps every one of its own atoms byte for byte. Only the encoder
  name (`©too`), the gapless figures (`iTunSMPB`) and the encoder settings are written again. The
  check reads both files' atoms and refuses any other difference.

FFmpeg writes the standard atoms and the cover art. Optimisarr then adds the other tags and its
marker (`----:com.optimisarr:optimisarr`) to the file's tag list before verification. Because that
step runs on this server, AAC music is always converted here, never on a remote worker.

Opus files cannot keep cover art, so a file that has some is left alone in an Opus library.

**Files converted to AAC before this was fixed** ([#593](https://github.com/Jellman86/optimisarr/issues/593)) stored their tags as
QuickTime keys. FFmpeg reads those, but most music software shows the files as untagged, and their
cover art was not kept. Optimisarr still recognises these files as optimised and leaves them alone.
To fix one, tag it again with your tagger, for example with Picard's lookup. Alternatively, copy it
with FFmpeg, which writes the standard tags back as iTunes atoms but drops MusicBrainz IDs, the
track and disc totals and any other tags: `ffmpeg -i old.m4a -map 0 -c copy -map_metadata 0 new.m4a`.

### Trim silence at the start and end

In a music library, **Configure → Audio → Trim silence at the start and end** cuts silence from the
very start and the very end of each track, as you might in Audacity. It is off by default. While it
is on, two numbers appear:

- **Silence is quieter than**: -60 dB by default, between -90 and -30 dB. -60 dB ignores quiet hiss;
  a lower number counts only near-digital silence.
- **Shortest silence trimmed**: 2 seconds by default, between 0.5 and 30. A shorter gap at an edge is
  left alone.

What it does and does not cut:

- It keeps a quarter of a second at each trimmed edge, so the first note and a fading ending are not
  clipped.
- Silence inside a track is never cut, and nor is a hidden track after a long gap, because that gap
  does not reach the end of the file.
- A file is trimmed when it is converted. A file the library would leave alone is only trimmed with
  **Also trim files that aren't converted** (below).
- A file with more than one audio stream is left alone, because one window would apply to all of
  them.
- A file with synchronised lyrics, a cue sheet, chapters (`.m4b`) or a sidecar `.lrc` file only
  loses silence at the end, because cutting the start would shift their times.
- A file whose audio is longer or shorter than its container says, such as a chained Ogg file, is
  left alone: a trim measured on one length would be cut against the other.
- An album with deliberate pauses between tracks would lose them, so leave it off for those
  libraries.

The silence is measured at the start of every attempt, so a retry measures the file that is there
now. Verification expects the shorter length, and a **Silence trimmed as planned** check measures the
output again: its length must be within 0.15 seconds of the plan, and each trimmed edge must keep
its quarter second of silence, give or take 0.1 seconds. Too much means the cut stopped short; too
little means it reached into the music. This cannot yet be combined with **Audio
quality**, which compares two files of the same length, so saving refuses that combination. Trimmed
files are encoded on this server, never on a remote worker.

#### Also trim files that aren't converted

While trimming is on, **Also trim files that aren't converted** trims the files the library would
otherwise leave alone: lossy files at or below the target bitrate, files already in the target
codec, files too small for a conversion to save space, and lossless files a conversion cannot carry
(for example FLAC with cover art in an Opus library). It is off by default. Each file keeps its
format, name, bitrate, tags and cover art:

| Format | How it is trimmed |
| --- | --- |
| FLAC (`.flac`), PCM WAV (`.wav`) | Decoded, cut to the exact sample, and written again with the same lossless codec, bit depth and sample rate. FLAC uses FFmpeg's strongest setting. |
| MP3 (`.mp3`) | The audio frames are copied without re-encoding. The cut falls on a frame, starting up to 50 ms before the planned start, and FFmpeg writes the new file's own encoder delay in a fresh LAME header. FFmpeg writes no tags; Optimisarr then puts the source's own ID3v2 tag (or tags, when there are two in a row) in front of the audio and its ID3v1 tag behind it. Each kept frame is copied exactly, in the source's ID3 version, and the tag keeps its size when its padding has room. Only the `TLEN` length and the iTunes `iTunSMPB` gapless figures are left out, because they describe the original length, and Optimisarr's marker is added. |
| Opus (`.opus`, `.ogg`) | The audio frames are copied without re-encoding. Ogg cannot carry an embedded picture through FFmpeg, so an Opus file with cover art is left alone. |

Everything else is left alone, with the reason in Candidates: M4A (AAC or ALAC), Vorbis, WMA, APE,
AIFF, raw ADTS `.aac` (which records no encoder delay and only estimates its length), Opus and WAV
with embedded cover art, and any codec in a container it is not normally found in. M4A is left alone
because it has not yet been proved that its audio and its tags come through a trim unchanged.

**Tags must survive unchanged.** Optimisarr reads every tag itself, byte for byte, when it probes a
file and again just before a job starts. An MP3 keeps its own tag bytes, so comments, lyrics,
ratings, play counts, MusicBrainz IDs, URL frames, numeric genres such as `(17)`, repeated frames,
text in an old code page such as CP1251, and an ID3v1 tag alongside the ID3v2 tag all come through
untouched. FLAC, Opus and WAV tags are read and written again by FFmpeg, and some do not come back
the same. A file is left alone, with the reason in Candidates, when it has:

- MP3: a frame that points at moments or byte positions in the audio, which cutting the start would
  move: synchronised lyrics (`SYLT`), event timing (`ETCO`), tempo codes (`SYTC`), an MPEG lookup
  table (`MLLT`), a position marker (`POSS`), chapters (`CHAP`, `CTOC`), a seek point index
  (`ASPI`), or a pointer to a later tag (`SEEK`, `RBUF`). Also an ID3v2 extended header with a
  checksum or tag restrictions, which leaving out `TLEN` or adding the marker would break; an APE,
  Lyrics3 or enhanced ID3v1 (`TAG+`) tag; an ID3v2.2 tag; and a compressed, encrypted or grouped frame.
  An MP3 refused before Optimisarr kept MP3 tags this way keeps its old reason until the file
  changes or you **Re-probe** it.
- FLAC and Opus: a field with more than one value (FFmpeg joins two `ARTIST` fields into one
  `A;B`), `COMMENT` (written back as `DESCRIPTION`), chapter fields, FLAC `APPLICATION` and
  `CUESHEET` blocks, a picture whose MIME type FFmpeg respells, any tag after a FLAC stream, and a
  chained Opus file (a second stream after the first, each with its own tags).
- WAV: any chunk other than the format, the samples and `LIST INFO`, such as `bext`, `iXML` or an
  `id3` chunk, and an `ITRK` entry (written back as `IPRT`).

A tag Optimisarr cannot read in full counts as one it cannot keep. Each trimmed file then gets one
more check, **Tags kept unchanged**: the output's tags are read the same way and must hold every one
of the source's, with the same values, as many times, and no tag the source lacks. An MP3 must keep
its ID3v2 version and its ID3v1 tag, and one without an ID3v2 tag gains one holding only the marker.
Only Optimisarr's marker and the length tags above may differ (and, for FLAC, Opus and WAV, the
encoder name FFmpeg writes); FLAC's padding and seek table are written again. Anything else lost,
changed or added fails the job and the original is not replaced.

A lossy file is never re-encoded to trim it: that would lose quality to save nothing. A copy can
only start on an audio frame (about 26 ms for MP3 and 20 ms for Opus), and a decoder starting
mid-file needs a frame or two to settle. Both happen inside the quarter second of silence that is
kept, so the music is untouched.

Each trimmed file also gets the usual checks, including **Silence trimmed as planned**, and
**Kept audio matches the original**. A lossless file must decode to exactly the source's samples
between the cuts. A copied file must contain the source's own audio frames, every one, in order and
unchanged. A lossless file written again must still be smaller than the original, so a file the
source encoder compressed harder than FFmpeg can fails the size check and is not replaced.

When the job measures the file and finds no silence to trim, it stops without writing anything, and
the file is not offered again until it changes or the library's silence threshold or shortest
silence changes. A job that could not measure the file, such as one with more than one audio stream
or whose decoded length disagrees with its container, stops with that reason and does not hold the
file back. ReplayGain and R128 tags are kept as they are: loudness measurement ignores silence, so
removing it leaves them correct (on test signals the change was 0.0 dB for ReplayGain and at most
0.1 LU for EBU R128). A preview of such a file shows the conversion, not the trim.

Chapters in a converted file other than an `.m4b` are a known limit: they are kept with their
original times, so after a trim they start up to the trimmed silence early. A file that is not
converted and has chapters is left alone (see the tags above).

![Library Audio & subtitles page with the soundtrack codec, bitrate, surround, languages to keep and soundtrack quality](../images/optimisarr-library-audio-dark.png)

### Collect reports or require a result

In a music library, open **Configure → Audio → Audio quality**. It checks how close each converted
file sounds to the original, with Zimtohrli, and is experimental. **What should the check do?** has
four answers and starts on **Nothing**:

- **Show me the result** puts the measurement in the job details and never blocks a file.
- **Refuse files that sound too different** keeps the original when the new file is over your limit.
- **Choose the bitrate for me** tests short samples first and uses the smallest bitrate that meets
  your limit. The finished file is checked too.

Single-track mono/stereo files are supported;
standalone files with multiple tracks and surround are not assessed. Video uses the separate
soundtrack controls below. Up to 90 seconds are
compared per channel. This adds CPU work, temporary PCM files and reads of both complete files
for their hashes on the verifying host.

Queue job details and Quarantine display the largest sample distance for each channel,
coverage and measurement location. Smaller distances indicate closer audio, without a
calibrated listening score or pass threshold. An **Unavailable** report explains missing tools,
unsupported files or incomplete evidence. Strict worker jobs stay on the worker with no server
fallback. In server verification mode, the server measures.

On **Show me the result**, reports do not change replacement decisions. Existing decode, duration, stream, metadata and
size checks still apply, and verified replacement quarantines the original before moving the
candidate into place. See the [development evidence and limits](../development/perceptual-audio-image-quality-plan.md#integrated-report-controls-in-development).

![Audio quality report showing separate channel distances, assessed duration, worker location and the report-only safety note](../images/optimisarr-audio-report-dark.png)

The last two answers need a limit, set with the **How close must it sound?** slider. 0 means
identical and lower is stricter. The bitrates are what most of 36 real soundtracks needed in our
[measurements](../engineering/hardware-validation/2027-01-02-soundtrack-limits.md):

| Stop | Limit | AAC | Opus | MP3 |
| --- | --- | --- | --- | --- |
| Strictest | 0.0005 | rarely met | 128 kbps | 192 kbps |
| Very close | 0.0015 | 192 kbps | 96 kbps | 128 kbps |
| Close (suggested) | 0.002 | 128 kbps | 64 kbps | 128 kbps |
| Relaxed | 0.004 | 96 kbps | 64 kbps | 128 kbps |
| Faults only | 0.01 | 64 kbps | 64 kbps | 128 kbps |

The page says what the chosen limit takes in the codec in use. It warns when many files would be
refused, and when the library's own bitrate is probably too low for it. **Choose the bitrate for me**
starts from the library's audio bitrate, so the page also warns when the search cannot use that number:
it takes 48 to 320 kbps for AAC, 48 to 256 for Opus, and only standard bitrates from 64 to 320 for MP3. Turning the check on starts
at **Close**, which you can change before saving; a limit that is already saved is never changed.
**Custom** takes any number from 0 to 1. **Checks** shows the current answer with a button back to it.

Zimtohrli's project scored it against a public set of listening tests. A distance of about 0.012 best
separated the differences people heard from those they did not, and was right 74% of the time
([`perceptual_audio` in its report](https://github.com/google/zimtohrli/blob/main/CORRELATION.md)).
These limits are not a calibrated listening grade, and they cannot be converted from VMAF.

The largest distance in every assessed channel and sample must be at or below your limit.
A missing tool, unsupported input or incomplete worker measurement blocks replacement when the
gate is enabled. Choosing **Refuse files that sound too different** turns reporting on with it; a library saved earlier with the gate on and reporting off keeps that until the choice is changed.
Strict sidecar verification keeps those measurements on the worker; the server compares their
validated results with the selected limit. The gate applies to standalone audio in music and
mixed libraries, with one mono or stereo track. Video soundtracks use their own gate; surround
assessment is unavailable.
Files up to 90 seconds are fully assessed; longer files use three 30-second samples, so the gate
cannot prove the quality of unassessed sections.

Job details show **Passed** or **Blocked**, the limit used for that job and each channel’s largest
distance. A failed gate leaves the original unchanged. This does not add an automatic audio
quality retry or change the other safety checks.

![Audio quality gate controls with an explicit maximum difference](../images/optimisarr-audio-quality-settings-dark.png)

![Blocked audio quality report showing the selected limit](../images/optimisarr-audio-gate-dark.png)

Audio assessment accepts finite decoded samples up to an absolute magnitude of 4.0, approximately
+12 dBFS, to accommodate lossy decoder overs. Larger or non-finite samples remain invalid. This does
not relax a configured clipping gate.

### Dolby Vision

A library that re-encodes video **skips Dolby Vision files as a whole by default**, whatever its HDR
setting, and the inventory says why. A re-encode cannot carry the Dolby Vision layer: the file
becomes HDR10 or SDR at best, and a Profile 5 file comes out green and pink. Because the whole file
is skipped, a re-encode library that also removes tracks by language leaves the tracks of a Dolby
Vision file alone too. **Video → Picture → Dolby Vision files → Re-encode and lose Dolby Vision**
opts a library in.

A **Track cleanup** library processes Dolby Vision files without that setting, because it copies the
video stream unchanged. So does a remux clean-up, which copies the video too, unless its
**HDR files** setting skips them. To clean the tracks of Dolby Vision files that a re-encode library
skips, put them in a Track cleanup library.

When the video is copied, verification adds a **Dolby Vision kept** check for a Dolby Vision
original. The Dolby Vision information a player relies on is the stream's configuration record,
which the container carries beside the video. The check compares the original's record with the
output's: version, profile, level, the RPU, base-layer and enhancement-layer flags, and the
base-layer compatibility. If the output has no record, any of them differs, or the original's record
cannot be read, the check fails and the original is kept.

FFmpeg keeps the record when it copies into Matroska (`.mkv`). As Optimisarr runs it, FFmpeg writes
no record into MP4 or MOV, so a copy that would produce an `.mp4`, `.m4v` or `.mov` file is not
started: the file is skipped with *Dolby Vision — copying it into an MP4 file would drop its Dolby
Vision information*. This covers Track cleanup of an MP4 file and a remux into MP4. A remux into
Matroska is still offered.

#### Cover art and tags in video files

A video whose original has embedded cover art, such as an MP4's `covr` picture or a Matroska cover
attachment, gets an **Embedded artwork** check. It fails, and the original is kept, if the output
has fewer pictures marked as cover art than the original.

An MP4, M4V or MOV written into MP4 or MOV, by a re-encode, a remux or Track cleanup, keeps its own
tags exactly ([#598](https://github.com/Jellman86/optimisarr/issues/598)). FFmpeg is not asked to
write them: it would store an MP4's tags as the iTunes atoms it knows and drop the rest, store a
MOV's as a few QuickTime text tags, and leave the cover art out of a MOV. Instead, once the new file
is written, the server copies the original's tags into it: every iTunes item, such as the title,
description, show, season, episode, media kind and HD flag, freeform items from other taggers, and the
cover art, as the same bytes, plus Apple camera tags (QuickTime keys, such as the make, model and
location) and the rest of the file's user data as it is: QuickTime text tags, a Windows `Xtra` box,
3GPP tags, XMP and a camera's own boxes. Only the encoder name and Optimisarr's marker are written
new; chapters come from the encode as before. This happens on the server for work done on a worker
too, before the result is checked. A **Movie tags** check then compares both files' tags box by box
and fails, keeping the original, if any was lost, changed or added.

The file's tags are read when it is probed, and again just before a job starts, so a file whose tags
can't be copied is decided before any work:

- tags the server can't read exactly, such as a `meta` box of a kind it doesn't know or two iTunes
  tag lists;
- more pictures marked as cover art than its tags hold, such as a chapter track of pictures, which
  FFmpeg reads as cover art but an encode leaves out;
- cover art stored ahead of the video, which FFmpeg reads as the first video stream, so the checks
  would compare the picture instead of the film.

A file like that **with** cover art is skipped with *Embedded cover art —* and the reason, and left
untouched. A file like that **without** cover art is still optimised, with its tags written by FFmpeg
as before: as QuickTime keys in an MP4 or MOV output, which FFmpeg and media servers read but Apple's
apps and iTunes-style taggers may not.

Cover art does not come through into Matroska: a Matroska output copies it in as an ordinary
one-picture video track, a super-resolution output into Matroska carries only the upscaled picture,
and AV1 NVENC encodes leave it out on purpose. So a file with embedded cover art that would be
written into Matroska, including an MP4 whose copied TrueHD or LPCM audio or picture subtitles move
the output into Matroska, or a Matroska or other non-MP4 file going into MP4, is skipped before any
work starts, with *Embedded cover art — only an MP4, M4V or MOV re-encoded into MP4 or MOV can keep
it* or *… copied into MP4 or MOV can keep it*, and left untouched. A remux or Track cleanup file with
nothing to change keeps its usual reason. A Matroska file's own tags are copied by FFmpeg as before,
and a non-MP4 file going into MP4 still has its tags stored as QuickTime keys.

### Remove black bars

**Libraries → Configure → Video → Picture → Remove black bars** crops black borders
when Optimisarr re-encodes a video. It is off by default. From 0.2.30, detection works
on eligible 10-bit and 12-bit video, including HDR and 10-bit HEVC, when the option
is enabled.

Optimisarr samples several parts of the source and keeps the area shown in any
sample. It ignores very small borders and rejects crops that would remove most of
the frame. Leave this option off for videos that change aspect ratio, since the
detector can miss a scene with a taller picture. VMAF compares the encode against
the original cropped the same way, so it measures the picture that the crop keeps.

Use **Preview** on a representative file to check the crop before queueing. A
retried job keeps the crop decision already recorded for it.

### Interlaced video

A source that ffprobe reports as interlaced is **left untouched by default**, and the inventory says
why. Re-encoding it normally keeps its woven pictures but marks them progressive, so players stop
deinterlacing and it plays combed, and verification cannot see that. Track cleanup still applies,
because it copies the video. A source reporting an unknown field order is treated as progressive,
because modern codecs commonly report that.

To see which files are interlaced, press **Interlaced** beside the filters on the Inventory page. It
lists only interlaced files and works with the library, search and verdict filters. A file's details
show an **Interlaced** tag, and its information button gives the field order (top or bottom field
first). A file probed before Optimisarr recorded field order shows neither until you **Re-probe** it.

**Video → Picture → Interlaced video → Deinterlace, then encode** lets a library process these files. Frames flagged interlaced have
their fields combined with `bwdif` at the same frame rate before any crop or scale, progressive
sections stay as they are, and the result is written as progressive.
VMAF judges it against the original deinterlaced the same way, so it measures the encode rather than
the deinterlacing, and it cannot tell you the deinterlacing looks good. Check a short file first.

- It changes the picture, so it is off by default.
- It suits video that was really interlaced, such as camcorder footage, VHS and TV broadcasts.
  Telecined film needs inverse telecine, which this does not do, so it comes out softer.
- It keeps the frame rate, so 50i becomes 25p. It does not double the rate.
- These jobs decode in software, and run on the server whatever the library's placement says.
- Super-resolution upscales the combined pictures, if the library also opted in to that.

### Reduce noise

**Reduce noise** cleans grain and colour noise while a library re-encodes video, which helps old
tape captures in particular. It has three levels, and it is **Off** by default:

- **Light** keeps fine detail and mostly cleans colour noise.
- **Strong** cleans more, and can soften faces and fine textures.

It uses FFmpeg's `hqdn3d` filter, which is fast on the CPU. Colour is cleaned harder than
brightness, because tape carries little colour detail and most of its visible noise is in the
colour. Noise is reduced after any deinterlacing and before any crop, scale or frame-rate cap.

VMAF judges the result against the original cleaned the same way, so it measures how faithfully the
encode kept the cleaned picture. It cannot tell you whether the cleaning looks good, so preview a
file first. The verification report notes that the reference was noise-reduced. The other checks,
such as size, duration, audio and subtitles, are unchanged. A cleaner picture compresses better, so
these files usually come out smaller.

- It changes the picture, so it is off by default.
- It applies only when the library re-encodes video. Remux and track cleanup copy the video, so they
  leave it as it is.
- These jobs decode in software, and run on the server whatever the library's placement says.
- A short quality check of part of a file, such as Clip-VMAF or a preview, starts the filter fresh at
  its start point, so the first frame or two can score slightly lower than in the full encode.
- With super-resolution, noise is reduced before the engine sees the picture. Real-CUGAN's own noise
  level then applies on top.

### Keyframe interval

**Keyframe interval** sets the longest gap between keyframes when a library re-encodes video. A
keyframe is a point a player can seek or resume from. Find it under **Configure → Video →
Encoder**. It is blank, the **Encoder default**, unless you set it, and the encoder then keeps its
own interval, as every library did before. The exception is Apple VideoToolbox: FFmpeg would give it
a keyframe every 12 frames, about two a second, which makes files much larger, so with the Encoder
default a VideoToolbox encode puts keyframes 250 frames apart, in line with FFmpeg's defaults for
x264, x265, NVIDIA and AMD. A Mac worker needs protocol 15 for this, so an older one is given only its
other encoders, and its card says it needs an update.

Set a whole number of seconds from 1 to 20. A longer interval makes the file slightly smaller, but
seeking and resuming are slower, and a media server that cuts streams at keyframes makes longer
segments. Seconds, rather than frames, mean the same thing at any frame rate. Each job counts the
interval in frames from the file's own frame rate, read just before it encodes, so 10 seconds is 240
frames at 24 fps (23.976 fps included). With a frame-rate cap it is counted at the reduced rate.
A variable-frame-rate file is counted at its average rate, so its keyframes are about that far
apart. If a file's frame rate can't be read, that job keeps the encoder default.

- The interval is a maximum. Optimisarr sets no minimum and leaves scene-cut detection as it is.
  Most encoders still add a keyframe at a scene cut; VideoToolbox does not, and places keyframes
  only at the interval.
- Every supported encoder takes it as its GOP length (FFmpeg's `-g`): x264, x265, SVT-AV1, NVIDIA
  NVENC, Intel Quick Sync, VA-API, AMD AMF and Apple VideoToolbox.
- It applies only when the library re-encodes video. Remux and track cleanup copy the video, so its
  keyframes stay where they are.
- Every result goes through the same checks. The keyframe spacing is not itself checked.
- **Optimise this file…** and the library's overview say when it is set, and backups carry it.
- Remote workers need protocol 15 for these jobs. An older worker is not offered them, and says it
  needs an update; a library set to **Only on workers** waits for an updated worker. Because every
  VideoToolbox encode now sets an interval, a Mac worker older than protocol 15 is not given
  VideoToolbox work and encodes with its other encoders, if it has any.

### Assess re-encoded video soundtracks

Soundtrack samples leave a 100 ms margin at the file end to avoid encoder padding. Each prepared sample must still contain its assigned frames within the 64-frame resampling allowance; missing audio is never padded. Coverage in the report shows what was actually assessed.

![Soundtrack quality controls with a separate optional gate and explicit maximum difference](../images/optimisarr-soundtrack-quality-settings-dark.png)

![Per-track soundtrack results showing a passed main track and blocked commentary](../images/optimisarr-soundtrack-report-dark.png)


For a Film, TV or Other library, open **Configure → Audio & subtitles**. **Soundtrack quality**
asks the same question as the music check above, with the same four answers and the same limits. It
starts on **Nothing**. The standalone **Audio quality** control does not change it. Choose a
**Re-encode to** choice under **Audio in the new file** to make soundtrack
assessment applicable. Copied audio, remuxes and disposable previews skip this assessment and
its gate; existing stream-retention and timing checks still apply.

Choose **Show me the result** to see experimental per-track observations in Queue job
details and Quarantine. Each track shows its output position, language/title when present,
largest distance per channel, coverage and whether measurement ran on the server or worker.
An **Unavailable** result explains unsupported tracks, missing tools or incomplete evidence.
Reporting alone does not block replacement.

To require a result, choose **Refuse files that sound too different** and set **How close must it
sound?**. Surround sound can only be measured when it is mixed down to stereo, so a library that
keeps it would refuse every film that has it; the page warns about that. Every channel
and sample of every retained track must meet the inclusive limit; a missing or unsupported
measurement blocks replacement. Encoding presets do not select or change this limit.

Assessment supports one to eight retained mono/stereo tracks with matching channel layouts.
The frozen job records intentional source-track removals. Retained tracks map in frozen source order
and must preserve language identity. Title and commentary identity must also match, except that
their absence in an MP4 output is accepted because that container cannot retain them through this
path. It does
not guess track matches from language alone. A missing, extra or reordered track makes assessment
unavailable.

With **Downmix surround to stereo** on, a surround track with a known channel layout (and a mono
track, which the downmix makes stereo) is measured against the source track through the same
`-ac 2` downmix the encode applied. The score therefore measures what the codec lost, not the
downmix itself, which is the library's own choice. Its evidence records the source's channel count
and layout and a separate preparation, so it can never be read as a plain comparison. A surround
track whose layout is unknown is refused rather than downmixed by guesswork, and so is a downmixed
track when the library also sets an audio filter, because a filter such as loudness normalisation
behaves differently on a 30-second sample than on the whole file. Workers need sidecar protocol 14
for soundtrack assessment. Without a downmix, retained surround tracks remain unassessable and block a gated
replacement, including alongside otherwise supported stereo tracks. For FLAC tracks whose duration
comes from Matroska statistics, the probe reads the exact STREAMINFO sample count: statistics can
omit the final packet's duration. Missing sample counts or disagreement beyond one FLAC frame
(plus 1 ms timestamp rounding) remain unassessable. The candidate must still match that exact
duration within 100 ms. Other track duration differences over 100 ms, start-time differences
over 50 ms, and unsupported picture/container offsets are
also refused; a perceptual score cannot approve a timing shift or establish lip-sync quality.

Each track up to 90 seconds is fully assessed; longer tracks use three 30-second samples at
the start, middle and end. This cannot guarantee quality outside the assessed windows or
inaudibility within them. Cost scales with retained tracks through serial probing, decoding and
scoring. The batch shares one source/candidate/tool hash snapshot and checks those identities again
after all tracks; each track does not independently reread every complete file for hashing.
Temporary PCM files also use scratch space. Windows within 100 ms of the container origin decode
from the beginning and trim on the
picture timeline, preserving Opus pre-roll without moving the assessed audio. Strict worker
verification requires an updated protocol 14 sidecar and verification
contract 3; measurement stays on the worker with no server fallback. Server verification mode
measures on the server. See [evidence and resource limits](../development/perceptual-audio-image-quality-plan.md#video-soundtrack-reports-and-gate-in-development).

#### Choose soundtrack bitrates by measurement (experimental)

**Choose the bitrate for me** lets
the server pick a bitrate per retained soundtrack before the full encode. It needs the soundtrack
to be converted to AAC, Opus or MP3, whether chosen directly or by the preset; while audio is left
untouched the option is unavailable and says why. The soundtrack gate is part of this choice. With
**Downmix surround to stereo** also on, surround and mono tracks are searched as the stereo they
become: each sample is cut from the source through the same downmix as the encode.

The search always runs on the server, which holds the original. When a worker will encode the
job, the server chooses the bitrates first and offers the job once they are ready; the worker
receives a fixed per-track command. Per-track bitrate commands require protocol 12; strict
soundtrack assessment of the resulting file requires protocol 14. Older sidecars are not offered
incompatible jobs. The worker's own soundtrack gate then measures the file it actually produced,
so a worker encoder that behaves differently from the server's is caught by measurement rather
than assumed equivalent.

Each retained mono/stereo track is sampled in the same windows the gate uses (up to three
30-second windows) and measured at up to four bitrates from the codec's ladder, starting at the
library bitrate. Each window is cut from the source sample-exact and every candidate bitrate
encodes that same cut, so the measurement compares only the codec, even for lossy sources. The smallest measured bitrate that met the limit in
every window becomes that track's bitrate. A track whose measurements never meet the limit
keeps the library bitrate. If any retained track cannot be assessed (surround without a downmix,
an unknown layout, unknown duration, more than eight tracks), the source cannot be probed or the tools are unavailable, no track is
searched and every track keeps the library bitrate. Selection never blocks or fails the job on its
own.

The chosen rates are explanatory evidence, not approval. The finished file is measured track by
track by the soundtrack gate exactly as without selection, and a failed gate blocks replacement.
Queue job details show **Soundtrack bitrates** with each track's chosen rate and the reason.

All other configured video, timing, stream, metadata, loudness/clipping and size gates still
apply. A failed soundtrack gate leaves the original unchanged and adds no automatic quality
search or retry. Replacement still quarantines the original before installing the verified
candidate; quarantine is not a backup, and approval or retention purge removes rollback ability.
Dry-run blocks replacement and purge while allowing encoding and verification.

## Perceptual image quality reports and gates (development)

### Convert photos

In a photo or mixed library, open **Images**. **Which images should be converted?** decides what the
library touches:

| New format | Only if nothing is lost | Also when a little quality is lost |
|---|---|---|
| JPEG (default) | Nothing. JPEG always loses a little. | PNG, BMP, HEIC and AVIF become JPEG. Images with transparency are left alone. |
| WebP | PNG, BMP and GIF become WebP without any loss. | JPEG, HEIC and AVIF become WebP and lose a little. PNG, BMP and GIF become WebP without any loss. |

JPEG with **Only if nothing is lost** is how a new photo library starts, so it converts nothing until
you choose. The page says so. TIFF and animated images are always left alone, and photos that are
already in the new format are not converted again. Neither are pictures under 200 KB, or pictures with
more than 8 bits per colour. Plex does not show WebP.

A converted image keeps its camera details (EXIF) and colour profile. It loses captions, ratings and
keywords saved inside the file as XMP or IPTC. If your photo app stores those in the files, leave
photos alone until they are carried over.

**Quality number** goes from 1 to 100 and is 80 when blank. Every app counts differently, so 80 here
is not 80 in another photo app. **Largest size** shrinks bigger images and never enlarges smaller ones.

### How close must it look?

**Image quality** checks how close each new image looks to the original, as VMAF does for video. It
uses SSIMULACRA2, a model of human sight made for judging compressed images, where 100 means
identical. It starts on **Nothing**. What should it do?

- **Nothing**: images are not compared this way.
- **Show me the result**: the score appears in the job. It never blocks replacement.
- **Refuse images that look too different**: an image under the limit, or one that cannot be measured,
  is refused and the original stays. BMP, GIF and images over 26 megapixels cannot be measured.
- **Choose the quality for me**: tries up to four qualities on each image and uses the smallest file
  that gets close enough. The finished image is then checked like any other.

The limit is a slider with named stops. Turning it on starts from **Very good**, and a saved limit is
never changed.

| Stop | Score | What it means | JPEG usually needs | WebP usually needs |
|---|---|---|---|---|
| Excellent | 85 | No difference for most people, even when the two are swapped in place | Often out of reach | 98 |
| Very good | 80 | No difference for most people, side by side | 99 | 95 |
| Good | 70 | Flaws are barely noticeable, side by side | 90 | 85 |
| Fair | 50 | Flaws are noticeable and slightly annoying | 70 | 55 |
| Custom | 0 to 100 | Your own number | | |

The meanings are the ones SSIMULACRA2's authors publish. "Usually needs" is the quality number that
was enough for four in five of [23 measured pictures](../engineering/hardware-validation/2027-01-02-image-limits.md),
and the page shows it beside the slider.

![Image quality settings: four choices, and a slider with named stops for the limit](../images/optimisarr-image-quality-settings-dark.png)

A resized image cannot be compared with its original, so **Choose the quality for me** is not
available with **Largest size** set, and refusing would refuse every image that gets resized.

The **Older picture check (SSIM)**, under **Checks**, is separate and on by default at 0.95. It
compares pixels instead of what people notice, so it can refuse photos that look fine: of the 23
pictures it passed 4 saved as JPEG at quality 80, and 20 at quality 95. An image must pass both checks
when both are on. The Images page warns when the older check can refuse ordinary images, and links
to it. **Keep camera details and colour** refuses an image that lost all its EXIF details or its
colour profile. It does not check captions, ratings or keywords, which are not kept.

### How the quality is chosen

**Choose the quality for me** and its counterpart for music, **Choose the bitrate for me**, both start
off and need a limit. Local searches test at most four settings, choose the smallest measured
passing candidate, and retain the samples and selection reason separately from final
verification. Images compare the whole supported still and preserve the saved SSIM floor;
standalone mono/stereo audio compares up to three disjoint windows totalling at most 90 seconds.
Every probe comes from the original. Neither search permits replacement or weakens any final
check. A missing/noisy measurement falls back to the saved setting and still requires final
quality evidence. Resizing and standalone-audio downmixing are outside the current search contract.
Choosing the quality permits lossy WebP from lossless originals, judged against the
limit and all final checks. A fixed WebP quality continues preserving lossless sources.

Completed probes appear in the queue while searching and survive an interrupted search.
Only a finished search displays a selected setting. If only the final perceptual gate fails,
one higher-fidelity retry can run; both final verdicts remain in attempt history. Failures of
size, decode, timing, metadata or other independent checks cannot trigger that retry.

Standalone audio and still-image searches can run on compatible protocol-11-or-newer
workers with the required proved tools and resources. Older workers cannot claim them; worker-only
placement waits for a compatible worker. Per-soundtrack bitrate selection runs on the server before
either a local or worker encode. See the [parity completion
matrix](../development/adaptive-audio-image-parity.md).

### What the picture check measures

Scores can be negative, and 100 represents identical decoded pixels. The gate compares the
lowest score across the two backgrounds used for transparency and separately requires an
unchanged alpha channel. Every other configured decode, SSIM, metadata and size check must
also pass. Missing or unsupported evidence blocks an enabled gate, leaves the source intact
and never selects a substitute metric. Existing SSIM floors are preserved without conversion.

![Image report with the measured score, selected minimum, dimensions and alpha difference](../images/optimisarr-image-quality-report-dark.png)

This experimental slice supports same-size, straight-alpha, 8-bit SDR RGB still
PNG, JPEG, WebP, and HEIC/HEIF images (including tiled HEIC grids). Each file
must be at most 128 MiB. PNG profile/text/EXIF metadata shares a combined 4 MiB
budget, including container bytes and expanded payloads; JPEG/WebP profiles are
limited to 4 MiB each. Dimensions must be at least 8 by 8 and at most 26
megapixels (covering modern 24 MP smartphone photos). Valid EXIF orientations 1
through 8 are normalised upright before comparison, and sRGB as well as valid SDR
RGB ICC profiles such as Apple Display P3 (also the older one in photos from earlier
iPhones) are qualified via lcms2. HEIC/HEIF
originals are decoded to temporary lossless 8-bit PNGs with their ICC profile
preserved and EXIF stripped for scoring. Animation, resizing, HDR (PQ/HLG),
CMYK, higher bit depths, and malformed or ambiguous metadata remain unavailable.
An untagged RGB image uses sRGB; a declared profile must parse cleanly and never
falls back silently after a parse failure. Image metadata preservation remains a
separate check.

Compatible protocol-11-or-newer workers can run still-image quality-first jobs and measurements with
the required proved tools and resources. Disposable image comparisons remain local. The server runs
one image metric
at a time with a 90-second process deadline and cancellation. A 16-megapixel synthetic
comparison used about 2.3 GiB of resident memory on both the development Mac and Quark,
with a Mac peak memory footprint of 2.8 GiB. Allow adequate memory alongside encoding.
See [hardware qualification and its limits](../engineering/hardware-validation/2026-10-10-image-perceptual-quality.md). No measurement reads or runtime downloads occur when both
controls are off. Successful evidence records source, candidate and metric SHA-256 hashes
before and after measurement. Configuration backups use format 4, and older backups preserve
saved image choices where applicable. From-source servers can set `OPTIMISARR_IMAGE_QUALITY`
to the qualified helper; a missing tool is shown as unavailable.

## Rule profiles (presets)

Each library picks an **optimisation preset** that sets its codec, container, and a
researched quality target; specialist controls are available from the applicable workflow stage.

| Preset | Targets |
|---|---|
| Compatibility (H.264) | H.264 / MP4 with channel-aware AAC — broad compatibility for proven 8-bit sources, larger files. Higher or unknown bit depths are skipped with guidance to use HEVC or AV1. |
| Balanced (HEVC) | HEVC (H.265) / MP4 at CRF 24 with channel-aware AAC — a good default. |
| Efficiency (AV1) | AV1 / MKV — smallest files, slower to encode. |
| **Scott's Settings** | HEVC / MP4 at CRF 24, **HDR tone-mapped to SDR**, audio re-encoded to **AAC 96 kbps downmixed to stereo**. A compatibility-first, space-saving bundle; Settings → Encoding chooses compatible software or supported hardware tone mapping, and the same AAC 96 kbps stereo target applies to a music library. |
| Remux / cleanup | No re-encode — repackage into a clean container only. |

A file already in the target codec is normally skipped. Enable **"Re-encode large
files already in the target codec"** (**Which files**) to also re-encode oversized
same-codec files above a size you set (default 20 GB, and fractions such as 0.5 work) — useful for shrinking a huge
HEVC remux under an HEVC preset. The size-saving verification gate still rejects an
output that does not get smaller, so the original is never lost.

### Audio channel and bitrate policy

For music and any opted-in video-audio re-encode, the configured bitrate is the budget for a
mono/stereo programme. When Optimisarr retains surround audio it applies that budget per channel
pair: for example, a 128 kbps baseline becomes 384 kbps for 5.1 and 512 kbps for 7.1. Enabling the
explicit stereo downmix keeps the configured value. This conservative scaling prevents a setting
chosen for stereo from starving retained surround channels, and the candidate saving calculation
uses the same effective value. MP3 requires stereo downmix for sources above two channels; AAC and
Opus accept up to eight retained channels. Post-encode verification independently rejects any
unrequested channel loss.

### Opus surround layout

Opus writes surround channels in the standard 5.1 order. A source whose audio declares the
side-surround layout `5.1(side)` therefore ends up with its surround channels in a different place
than the file's own layout claims. When Optimisarr re-encodes such a source to Opus, it maps the
channels onto the standard 5.1 order with the `channelmap=channel_layout=5.1` audio filter, so the
encoded track matches the layout its container advertises.

Only the channel order changes. No audio is mixed, remapped, or dropped, and the output keeps the
source's six channels. **Normalise Opus surround layout** (**Audio & subtitles**, shown while the audio codec is Opus) turns the
conversion off for a library that wants the source's own surround placement. Optimisarr leaves the
audio alone when the encoder is not Opus, when the source is downmixed to stereo, when the source
reports no channel layout, or when its tracks disagree about that layout. Each job records the audio
filter it applied, shown next to its FFmpeg command in the queue detail.

**Keep audio languages** (**Audio & subtitles**) removes unwanted audio tracks while a
video is optimised or remuxed. Enter comma-separated ISO 639 codes (e.g. `eng, jpn`);
the field validates the syntax before Save, then lower-cases and de-duplicates the
codes. Complete ISO 639-1/-2 aliases match (`de`, `deu`, and `ger` are equivalent).
Tracks in any other known language are dropped from the output. The behaviour is
deliberately conservative: missing, malformed, uncoded, and private-use language tags
are never removed, and when no track matches a kept language nothing is removed — so
the output always keeps at least one audio track. Verification then holds the output
to exactly the planned removal (never more or fewer tracks than planned, never zero),
and the original is untouched until every gate passes. Under the **Remux / cleanup**
preset, a file already in the right container but carrying removable foreign-language
tracks becomes eligible for a fast stream-copy cleanup; re-encode presets strip tracks
as part of the jobs they already run.

**Keep subtitle languages** (**Audio & subtitles**) works the same way for subtitle
tracks, with one deliberate difference: subtitles are optional streams, so there is
no keep-at-least-one guard. A track with no language tag is never removed, but if a
file's subtitles are all in non-kept languages they are all removed and the file ends
with none. Verification expects exactly the planned subtitle retention, so an encode
that drops a stream beyond the plan still fails.

Language removal is fail-closed. Optimisarr accepts only registered, individual ISO
639 languages and stores their canonical ISO 639-2/T form (`en` → `eng`, `fre` →
`fra`). Unknown, malformed, collective, special-purpose, untagged, and private-use
values never authorise removal. If a legacy stored rule contains even one
unrecognised entry, the whole rule becomes a no-op rather than silently becoming
broader. Every governed job freshly probes the source before FFmpeg; if that proof
fails, no stream-removal command is run.

**Track cleanup** is a preset for libraries that should only lose unwanted tracks:
it never re-encodes and never changes the container type (an `.mkv` stays `.mkv`, an
`.mp4` stays `.mp4`). A file is eligible only when it has audio or subtitle tracks
outside the library's kept languages; with neither kept-language field set, every
file is skipped with a clear reason. Removing a track always rewrites the file —
FFmpeg stream-copies every kept stream bit-identically into a new file, which then
passes the usual verify-and-replace gates (including container, retained-language,
and retained-audio-codec checks)
before the original is touched. Dolby Vision files are included without the re-encode library's
Dolby Vision setting, because the video is copied unchanged, and the **Dolby Vision kept** check
proves the copy still carries its Dolby Vision information. An `.mp4`, `.m4v` or `.mov` Dolby Vision
file is skipped, because FFmpeg would drop that information there (see [Dolby Vision](#dolby-vision)).

Because removing even a small track rewrites the whole file, a library can set a
**Minimum saving** under **Libraries → Configure → Which files** (track cleanup and
remux clean-up libraries only). Enter a share of the file in percent, a size in GB,
or both. A file is rewritten only when the tracks it would lose add up to at least
that much; with both set, it must meet both, so neither a small share of a huge
file nor a large share of a tiny one is rewritten. Below the minimum, the file is
skipped with the reason, for example *Removing these tracks would save about 120 MB
(0.19%), below this library's minimum of 5%*. A saving below the minimum is rounded
down, so it never reads as reaching the minimum it fails. Both fields are blank by default, which
cleans up every file as before.

- **Where it applies.** Every track cleanup job, and a remux clean-up of a file that
  is already in the target container and copies its audio. A remux that changes the
  container, and every re-encode, is worth its rewrite for other reasons and ignores
  the minimum.
- **Where the sizes come from.** Matroska files written by mkvmerge record each
  track's size (the `NUMBER_OF_BYTES` statistics tag). Otherwise the size is
  estimated from the track's bitrate and length. FFmpeg copies those tags into
  the files it writes without recounting them, so a file FFmpeg last wrote
  (Optimisarr's own output included) is estimated instead unless mkvpropedit
  recounted its statistics afterwards, and tags that add up to more than the whole
  file are ignored whoever wrote them. Each file's track sizes are
  recorded when it is probed; files probed before this version need **Re-probe**
  before the minimum can be checked.
- **When the size is unknown.** If a track to be removed reports neither a size nor
  a bitrate, or the tracks to remove would add up to the whole file or more, the
  saving cannot be worked out. While a minimum is set, that file is
  skipped with that reason rather than rewritten on a guess.
- **When the job starts.** The fresh probe every track-removal job takes before
  FFmpeg runs is checked against the minimum again, so a file that changed since it
  was queued is cancelled rather than rewritten for too little.
- **What it does not change.** The checks on the new file are the same: with
  **Require output to be smaller than the original** on, it must still come out smaller before it replaces the
  original. The minimum decides only whether the rewrite is worth starting.
  **Optimise this file…** shows the estimated saving and whether it meets the
  minimum.

## Per-library automation

**Auto-optimise** uses a per-library local-time window. Inside that window the
library's eligible files are continuously queued **and** dispatched; outside it,
that library's normal jobs do not start on this server or on remote workers (a
job already running is never interrupted and finishes normally). Previews and
Personal quality check samples ignore the window, and libraries without
auto-optimise have no window so their manually queued jobs run at any time.
Scanning/probing is independent and global (see the scan interval above), and
Queue dispatch still obeys concurrency, activity-pause, and disk-safety controls.
A start time equal to the end time means the window is open all day.

The **Schedule** view shows each library's window, whether it is currently open,
and why new work is waiting. It distinguishes an operator pause from other dispatch
gates and links each library to its configuration.

![Schedule view with queue dispatch reason and per-library automation windows](../images/optimisarr-schedule-dark.png)

**Libraries → Configure → Schedule & replace** asks what happens **After a file
passes its checks**. It is one choice of three:

- **Replace the original after I press Replace** is the default for every library
  type. The new file waits at **Ready to replace** until you have looked at it.
- **Replace the original automatically** replaces as soon as a file passes.
  Choosing it opens **Do you really, really mean it?**: acknowledge the risk,
  confirm, then **Save** the library.
- **Save optimised files in another folder** leaves your library exactly as it is.
  You end up with two files and save no space.

Existing saved choices stay unchanged. A library saved with both automatic
replacement and a target folder already saved to the folder and never replaced;
it now shows **Save optimised files in another folder**, says so, and stores
automatic replacement off the next time it is saved.

Every job that passes all enabled checks replaces its library file automatically,
including jobs already ready to replace, using the checks from their completed
attempt. Changing verification settings does not recheck those existing outputs.
The original goes to **Quarantine** first.
Approval or retention cleanup permanently deletes that copy and removes rollback
ability. Quarantine is not a backup.

Incorrect settings can damage media, reduce quality, or remove tracks and metadata.
A passing result covers only the checks you enabled. Review a small manual batch
and keep a separate backup before enabling this option. Switching it off and saving
leaves verified jobs ready for manual replacement; a replacement already moving files
finishes safely.

**Save optimised files in another folder** leaves the original untouched in its
library, sends nothing to Quarantine, and keeps the original's sub-folders under
the folder you choose. Completed jobs whose saved output still exists in that
target folder show a side-by-side **Compare files** panel on **Job details**.
Plex, Jellyfin, Emby, Sonarr and Radarr are not told about the copies. The folder must exist, be writable, and be outside every library, the working
space and Quarantine: a folder inside a library would be scanned and its files
optimised again, and the other two are cleaned up automatically. The editor says why a
folder is refused before you save. The same rule is checked again before a job
encodes and again when it finishes, because a library can be added later. A job
refused before encoding fails with the reason and writes nothing, and the library's
card says the save folder can't be used. A file refused when it finishes stays in
the working space. In both cases the original is not touched. A configuration
import is held to the same rule and imports nothing if a folder breaks it.

Folders are compared as text, after symbolic links are followed. Two mounts of the
same host folder under different container paths are not recognised as the same
place, so do not mount a library a second time and save into it.

**Overwrite a file that is already there** is off by default, so a name clash fails
the job instead of replacing an earlier copy. With it on, the file already there is
replaced for good: it does not go to Quarantine and cannot be put back.

![Replace automatically confirmation with the risk warning, Quarantine retention notice, acknowledgement, and disabled enable button](../images/optimisarr-auto-accept-confirmation-dark.png)

**Lock replacing (dry-run)** is a global safety switch. It leaves scanning,
queueing, transcoding, verification, previews, and rollback available, but blocks
manual replacement, auto-replace, and quarantine-original purge. Expired failed
outputs under `/work` are still cleaned because that never touches an original.
Use dry-run for first passes over a real library when you want evidence without
any original-file changes.

**Keep replaced originals** is one choice for quarantined originals and failed outputs
under `/work`: **Until I approve each one**, the default, or **For a number of days**. The timed sweep runs at startup and every six
hours. When a failed output expires, its job row, verification report, FFmpeg log,
failure classification, and measured output size remain available for diagnosis;
only the reproducible scratch file is removed. With **Until I approve each one**, no space
is freed before you approve. The reclaimable-space preview beside the setting uses the saved
policy and current file sizes. **Clean up now** applies that same policy immediately
after a confirmation; it does not bypass the retention window or dry-run protection.

Quarantine is not a backup; retain independent backups of
irreplaceable media and `/config`.

## Excluded folders and names

**Libraries → Configure → Which files → Exclude paths** skips every file, video, music or photo, with
this text anywhere in its folder or name. Put one on each line, such as `Extras` or `Samples`. Parts of
words match too: `live` also skips a folder called `Oliver`, while `Live/` does not. Capital letters make
no difference. The candidate list shows which text matched.

## Excluded files

You can exclude individual files so they are never optimised. From a failed or
stuck job on the **Queue** page, choose **Exclude**; the file is added to a durable
exclusion list and its failed attempt is cleared. A file that fails three times is
**excluded automatically**. Excluded files are skipped by scans, the candidate
list, and auto-optimise.

Each library has an **Excluded** tab listing its exclusions — automatic ones (from
repeated failures) and manual ones are shown distinctly. Remove an exclusion there
to make the file eligible again (which also resets its failure count). Exclusions
are keyed by file path, so they survive clearing the queue, re-scanning, and
re-adding the library. Originals are never touched either way.

## Configuration backup and import

**Settings → System → Backup & restore** can export and import a JSON configuration snapshot. It
includes libraries, activity watchers, notification targets, Arr connections,
and provider credentials in plain text. Store it as sensitive material: do not
commit, share, or leave it in an unprotected download directory.

![Backup and restore card explaining export contents and providing Export config and Import config controls](../images/optimisarr-settings-backup-dark.png)

### What an import changes

An import adds and updates. It never deletes an entry the file leaves out, but it can remove a stored
token or key, as described below. If the file has a problem,
nothing is imported and the page lists what to fix. Activity watchers, notification targets and
Sonarr/Radarr connections follow the same rules as when you save them. Libraries and general settings
get fewer checks than they do on Save.

Libraries are matched by folder. Watchers, targets and connections are matched like this:

1. By name, if only one saved entry and one entry in the file have it, and they have the same provider
   or the same address.
2. Otherwise by name and provider, if only one on each side has that pair.
3. Otherwise by name, provider and address together.

An entry that matches none of these is added as a new one, and the saved ones stay as they are. So a
different service under a name you already use is added beside the saved one. The page names every entry
it added next to one with the same name, so you can delete any you no longer need.

A blank or missing token or key keeps the one already stored for the entry it matches, as long as the
address has not changed:

- If the file gives that entry a **new address** without a token or key, the stored one is removed, so
  a file can't have it sent to another server. The page names each of these entries, except Discord
  targets, which never use a token. **Check the address before you enter the token again**, above all
  in a file you did not export yourself: it is sent there from then on. A new path on the same server
  counts as a new address. A slash at the end makes no difference.
- A Telegram target keeps its bot token when only the chat changes, because it is only ever sent to
  Telegram.
- A notification target that changes provider loses its old token.
- A new entry with no token is added without one. Add it in Settings before you rely on it.

New exports use configuration format version 4. This build accepts versions 1–4 and rejects newer
formats. When an older backup omits a field, verification settings take the value from that backup's legacy global policy, or its defaults (for example, the VMAF gate off); audio quality reporting is off; and the newer audio, image and soundtrack quality controls keep the library's current values. New libraries retain their defaults.

Import validates the complete file before writing, then merges configuration
without deleting existing entries. It intentionally does not include media,
queued jobs, replacements, quarantined originals, or rollback history. Keep a
separate backup of `/config/optimisarr.db` and `/trash` when that operational
state must be recoverable.
