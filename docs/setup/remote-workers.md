# Remote workers and sidecars

Optimisarr can send video re-encodes to a paired Windows PC, Apple Silicon Mac or Linux container.
The main server keeps the library, job history, and authority to replace or roll back files. Workers use their own
scratch space and return candidates and measurements; they cannot modify your originals.

Remote workers are available by default, and fresh installations enable them with strict sidecar
verification. Upgrades preserve saved choices. A single container works without any sidecar.
The existing `OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS=false` override disables availability;
its name is retained for compatibility. Pairing remains an explicit operator action.

Screenshots use fabricated dummy media created for documentation. No copyrighted material is used.

## Enable and pair

1. Check **Settings → Files & safety → Remote workers**. Enable it if an existing installation
   has a saved disabled choice. If availability is disabled by the environment override, remove
   the override or set it to `true` and redeploy first.
2. Open **Settings → Remote workers** and issue a pairing code.
3. Install the sidecar and enter the server URL and code. The code expires after five minutes,
   can be used once, and is invalidated after five wrong guesses.
4. Confirm the machine is online and has proved the encoder needed by your library. Advertised
   hardware is checked with real test encodes; the presence of a GPU alone does not qualify it.

For Linux, use the [container setup guide](linux-sidecar.md): deploy its separate Compose stack,
pair on port 8788, and monitor media, load and scratch space in the worker page. Worker controls
remain on the main server.

Use the [Mac installation guide](../../sidecars/macos/README.md) or the
[Windows MSI guide](../../sidecars/windows/installer/README.md) for platform requirements,
installation, upgrades, and packaging/signing status. Windows installs a background service and
tray companion. The Mac runs from the menu bar. Both expose a compact current-work monitor
(with an animated Pulse header logo while working, a frosted box-art or live-frame backdrop
behind the active job card, and server-synced **Pulse**, **Green**, or **Blue** colour
schemes), processing details, pause, preferences, and diagnostics. Paired Mac, Windows, and
Linux workers also stream on-device operational logs to the main server, viewable from
**Settings → Remote workers** (**Open log**) and **Settings → System → Logging → Worker logs**.
Once a worker is **Revoked** (or offline) and holds no leases, **Settings → Remote workers**
offers **Remove** to clear its card from the list.

| Mac menu bar | Windows tray |
|---|---|
| <img src="../images/optimisarr-sidecar-macos-encoding.png" width="330" alt="Mac worker encoding a fabricated clip with stage, encoded time, CPU load and free space"> | <img src="../images/optimisarr-sidecar-windows-encoding.png" width="330" alt="Windows worker encoding a fabricated clip with stage, encoded time, CPU and GPU load"> |

![Linux worker dashboard showing a fabricated video encode, proved encoders and recent activity](../images/optimisarr-sidecar-linux-encoding-dark.png)

The [screenshot gallery](../usage/screenshots.md#sidecars) also shows idle, pairing, light
appearance, processing details and preferences.

Windows MSI upgrades restart a paired worker using its retained pairing; fresh installs and
unpaired upgrades wait for pairing. Drain before upgrading and resume from the server afterward.
An upgrade starts a paired service even if it was stopped before the update.

Closing either monitor keeps work running. Quitting the Windows tray leaves its service running;
quitting the Mac app returns its held jobs. **Pause new jobs** lets held jobs finish and resets
when the worker/app restarts. A server-requested **Drain** also stops new claims while existing
leases finish; use it before an update and resume the worker afterward.

## Keep worker command support current

Update sidecars alongside the server. H.264 NVIDIA jobs that preserve a declared
colour range require worker protocol 5; an older sidecar stays available for
ordinary work and reports that an update is needed for those jobs. Timed-text
subtitle conversion to Matroska requires protocol 4. MP4 timing corrections and strict decoded-picture evidence require protocol 9. Jobs from a library with a
[keyframe interval](configuration.md#keyframe-interval) require protocol 15, and so do all
VideoToolbox encodes, which always set one; an older Mac worker keeps receiving work for its other
encoders. AMD AMF encodes require
protocol 16; an older worker that proved AMF keeps receiving work for its other encoders.
Software AV1 encodes with **Extra care for dark and flat areas** on require protocol 19.
[AI super-resolution](super-resolution.md#on-a-remote-worker) requires protocol 18 on Windows or Linux. Unsupported commands are
held before a lease is issued, rather than sent to the worker to fail.

When upgrading from 0.2.24, update the sidecars alongside the server. With **Verify entirely on the
sidecar** enabled, jobs requesting soundtrack reports or the soundtrack gate require protocol 14 and
full-verification contract 3. Protocols 12 and 13 provided earlier soundtrack support but cannot
perform the current assessment. Older workers remain available for compatible jobs. **Only on
workers** leaves affected work waiting for a compatible worker; placement that permits this server
can run it locally. Strict worker verification never silently falls back to server measurement.
Pairing is retained, and the updated protocol is negotiated on heartbeat.

## Choose where a library runs

Whatever the placement, [deinterlacing](configuration.md#interlaced-video) jobs run on the server.
[AI super-resolution](super-resolution.md#on-a-remote-worker) follows the placement, but only a Windows
or Linux worker that has proved the engine and model on its own GPU is offered it.

### RAM storage and GPU processing

These are separate capabilities. The Mac sidecar's **Preferences → Where work happens → Memory**
stores the job's working source and candidate on a temporary RAM disk when they fit its budget.
The budget is shared across jobs and includes the candidate-size limit and filesystem overhead.
Adaptive quality-search encodes also use the configured RAM disk whenever a candidate-size limit
fits in the shared memory budget (enforcing the budget and deleting each sample clip after
measuring). Jobs without a bounded candidate and jobs that cannot reserve or create a RAM
disk use the normal disk folder. The monitor reports the actual storage and fallback reason.
Source downloads stream directly to working storage without a temporary download file.

The Windows sidecar works in `C:\OptimisarrWork` unless an administrator moves it with the
`work-location` file under `%ProgramData%\Optimisarr\Sidecar` or the `OPTIMISARR_SIDECAR_WORK`
variable. It does not create or manage RAM disks, but it can work on a RAM drive you mount
yourself, whose size then limits the jobs it is offered. A configured location that cannot be used,
or a RAM drive that is missing, stops the worker taking jobs instead of falling back to `C:`. The
work folder is for SYSTEM and Administrators only: the service creates it that way, deletes and
recreates one it created before that other accounts can change, and refuses one holding anyone
else's files or owned by another account, a folder reached through a link, or one on a FAT or exFAT
drive unless an administrator accepts that risk; see
[work directory and RAM scratch](../../sidecars/windows/README.md#work-directory-and-ram-scratch).
It takes one job at a time unless `OPTIMISARR_SIDECAR_CONCURRENCY` allows up to four; see
[running more than one job](../../sidecars/windows/README.md#running-more-than-one-job-at-a-time).
Each concurrent job holds its working-space estimate, so jobs that fit alone but not together are
handed back rather than started. What a running job has already written counts as well, so fewer may
run side by side than the free space suggests.

The Linux container uses `/work`, backed by disk or an operator-mounted bounded tmpfs. Concurrent jobs
hold their working space there in the same way. It has no automatic disk fallback; see
[Linux RAM storage](linux-sidecar.md#optional-ram-working-storage).

GPU encoding does not require RAM working storage. Windows can keep CUDA-decoded frames on the
GPU for NVENC when no software picture filter is needed. Cropping, resizing and frame-rate changes
use software decoding with hardware encoding. If a remote worker's GPU refuses to decode a source
(for example NVDEC returning `cuvidCreateDecoder` invalid argument), the server archives the failed
attempt on handback and marks the job to decode in software on its next claim while keeping the
worker's hardware encoder; this requires no worker update. Mac VideoToolbox decoding returns frames
to system memory for the existing filter pipeline. Bundled Windows FFmpeg provides CPU VMAF rather
than `libvmaf_cuda`; this does not prevent CUDA decoding or NVENC encoding.

See the [RAM and GPU validation report](../engineering/hardware-validation/2026-09-27-sidecar-memory.md)
for tested paths and remaining limitations.

### Placement

Open **Libraries → Configure → Schedule & replace → Where this library's work
may run**. Placement is saved per library and applies to eligible video and audio re-encodes and
still-image quality-first jobs.

| Setting | Effect |
|---|---|
| **Here or on a worker** | Either the container or a compatible worker can claim the job. |
| **Only on this server** | Encode on the container. |
| **Prefer a worker** | Give an online, non-draining worker first opportunity, then allow the container after up to ten minutes. The waiting window starts when the job becomes eligible to run, not when it was queued. |
| **Only on workers** | Wait for a compatible worker; do not fall back to a local encode. Music converted to AAC, deinterlacing and noise reduction still run on the container. Clean-ups without a re-encode, and images whose quality Optimisarr does not choose, cannot go to a worker, so they wait until you choose another setting. |

![Schedule & replace page showing all four work-placement choices](../images/optimisarr-library-automation-dark.png)

Turning **Remote workers** off makes placement fall back to the container, including libraries
saved as **Only on workers**. Keep remote workers enabled to enforce worker-only placement.
Automation windows, manual queue pauses, capability requirements, and staging disk checks still
apply: a library with **Optimise automatically** enabled offers normal jobs to workers only
inside its local-time window, while libraries without automatic optimisation have no window,
eligible video previews and Personal quality check samples ignore the window, and a job already
running on a worker finishes after the window closes. Remuxes and disposable audio/image
comparisons are never sent to a worker; compatible workers can also run audio/image quality-first
jobs.

Queue shows separate capacity for video work, audio/images, sidecar evidence checks, safe
replacement, and workers. A strict worker result waits for the container to validate its evidence;
the container does not repeat media verification. **Settings → Encoding → Queue → Advanced workload
lanes** shows the effective limits and lets you set extra lightweight lanes when
the server has capacity. The primary video limit remains separate from each worker's advertised
slots. Queue names the waiting lane and its reason when work cannot start yet.

## Require all verification on the sidecar

**Verify entirely on the sidecar** is on by default for fresh installations once remote workers
are enabled. Existing installations retain their saved or previous value. You can change it under
**Settings → Files & safety → Remote workers**; changes apply to newly issued assignments. Updated sidecars
negotiate protocol 2 or newer on heartbeat; they do not need a new pairing. Older workers cannot claim an
assignment that requires full verification. Video assignments keeping the source frame rate now require protocol 9 for decoded-picture counts. Update all sidecars alongside the server; pairing is retained. Protocol 3 additionally enables GPU-surface decode commands
for Windows and Linux workers that proved the matching hardware decoder. This is negotiated
independently of the sidecar release number.

![Files and safety settings with Remote workers enabled and Verify entirely on the sidecar selected](../images/optimisarr-settings-files-dark.png)

The worker performs both media probes, the complete candidate decode, packet-timestamp checks,
decoded-picture counts for full videos keeping their source frame rate, VMAF when required, and requested audio loudness/true-peak measurements. Picture counts must match exactly; absent counts, lost pictures or added pictures block replacement. Intentional frame-rate conversions and previews use their existing checks. The server validates the
contract, source/candidate hashes, evidence, and configured policy before a candidate can become
ready to replace. Missing, malformed, or mismatched evidence fails the job. Strict verification
never silently repeats those media-tool checks on the container.

Combine this setting with **Only on workers** to keep the applicable video encode and verification
media processing on workers. It does **not** make the server idle: scanning and initial probes (including a bounded timestamp head read for applicable MP4 re-encodes),
assignment/filter preparation, file transfers and hashing, database updates, policy evaluation,
replacement, quarantine, and rollback remain on the container.

If you deliberately turn strict verification off, a worker can still return requested VMAF measurements to save the
server that pass. The container repeats the remaining verification checks and measures VMAF
itself if the returned quality evidence cannot be used.

## What you trust a worker with

Pairing a machine means trusting it. The server ties every result to the exact files involved, but
it cannot prove that a worker really ran the tools or reported what they said. Pair only machines
you control, and revoke one you no longer trust under **Settings → Remote workers**. Revoking stops
its credential working straight away, but not the work it has already delivered. A file waiting to
be checked is still checked, and with automatic replacement on it can still replace the original. If
you suspect a worker, turn automatic replacement off first, revoke the worker, then review or cancel
its finished jobs yourself.

### What a compromised worker can do

- Return a bad file and invent the measurements that go with it. The hashes only prove which files
  a report is about, and the worker can fill in the right ones.
- With strict verification on, get such a file through every check, as long as its real size meets
  your size limits. The server does not measure the file again. MP4-family videos whose tags the
  server copies are a partial exception, because it probes those files and reads their tags itself.
- With strict verification off, get through a video that decodes cleanly and has the right length,
  picture count and tracks, but looks wrong. The server measures those things itself, but it accepts
  the worker's VMAF scores.
- Keep a copy of any original it is given to work on.
- Hand your server and players a deliberately malformed media file to open.

If the library replaces automatically, a file that gets through takes the original's place without
anyone looking at it.

### What a worker's pairing does not allow

- It cannot write to, move or delete anything in your library. It can read only the source and
  poster of a job it currently holds, and it can upload files only to the server's work folder.
- It cannot replace a file, approve or empty Quarantine, or roll anything back. Only the server does
  that.
- It cannot lower your limits or declare its own pass. The server takes measurements from it, not
  verdicts, and applies the limits that were fixed when the job was assigned.
- It cannot pass off a different file later. The server hashes the delivered file itself, and checks
  the source and the result again before replacing anything.
- It cannot fake a check the server runs itself.

**None of this holds until you set the [admin token](configuration.md#admin-token).** The limits
above cover the worker's own credential. Without `OPTIMISARR_ADMIN_TOKEN`, any machine that can reach
the server can use the whole API with no credential at all. A worker that has been taken over could
replace files, empty Quarantine, change your settings, or pair itself again after you revoke it.

A reverse proxy with a login can do the same job, but only if both of these are true:

- Workers cannot reach the server's own port (`8787` by default) without going through the proxy.
- The proxy skips its login only for the worker routes, listed under
  [Connectivity and reverse proxies](linux-sidecar.md#connectivity-and-reverse-proxies), and for
  `/api/arr-webhooks/` if Sonarr or Radarr sends import webhooks. Each webhook has its own password.

### Choosing how much to check on the server

| Setup | What you take on the worker's word | Work left on the server |
|---|---|---|
| **Only on this server** | Nothing. | Encoding and every check. |
| Workers allowed, strict verification off | VMAF scores. For quality-first audio and image jobs, every measurement. | Probes, a full decode, timestamps, picture counts and any audio checks you enabled. VMAF too, when the worker's scores cannot be used. |
| Workers allowed, strict verification on | Every media measurement. | File transfers, hashing, applying your limits, replacement and Quarantine. |

Quality-first audio and image jobs always use strict verification on a worker, whatever the setting.
Once the server has accepted a worker's VMAF scores, no setting makes it decide the result on its own
measurement instead. If a library needs that, keep it on **Only on this server**.

### Reading who measured what

Each verification report records where its numbers came from. `GET /api/jobs/{id}` returns the
report as `verificationReportJson`.

| Field | Meaning |
|---|---|
| `context.verificationLocation` | `Worker` when a sidecar supplied the full set of checks under strict verification. Otherwise `Server`. |
| `vmaf.measurementLocation` | Who measured VMAF. It can be `Worker` while `verificationLocation` is `Server`, because the server may accept a worker's scores. Empty when VMAF was skipped, and in reports saved before this field existed. |
| `audioQuality.measurementLocation` | Who measured a music file's audio quality. |
| `soundtrackQuality.tracks[].report.measurementLocation` | Who measured each soundtrack of a video. |
| `imagePerceptualQuality.measurementLocation` | Who measured SSIMULACRA2 for an image. |
| `perceptualSearch.measurementLocation` | Who measured the samples that chose an audio bitrate or image quality. |

Decode, duration, picture counts, loudness and image SSIM have no field of their own. They follow
`verificationLocation`. File size always comes from the server, and so do the checks on tags it
copied into an MP4. Soundtrack bitrate searches always run on the server. The report does not say
which machine ran the sample encodes that chose the settings for **Adaptive per-title VMAF**. The
finished file's score is attributed as above.

**Job details** shows the same split. **Execution path** names the machine that ran the checks, and
the **VMAF sampling** line ends with "measured by the worker" when the scores came from one.

These fields say who reported a number. They are not proof that the number is true: a compromised
worker's report is labelled `Worker` just like an honest one. See
[why Quarantine is not proof either](../operations/safe-replacement.md#who-checked-the-file-and-what-quarantine-is-for).

## If a worker stays idle

- Check **Settings → Remote workers** for its last check-in, drain state, capabilities, held jobs,
  and last problem. Workers normally check in every 30 seconds and become offline after two
  minutes without a heartbeat.
- Check that the library is eligible, its automation window is open, and its placement permits a
  worker. A worker that cannot satisfy the encoder or verification contract receives no job.
- Open **Diagnostics** in the native sidecar, or the Linux worker page and container logs, for
  local connection or tool problems. Low media-engine activity is not the same as low CPU/GPU activity; macOS does not report VideoToolbox engine use.
- Compare the installed sidecar version with the release's requirements. For strict verification,
  update both the app and its bundled media tools using that platform's package.

The [acceptance guide](../development/media-acceptance.md) describes isolated end-to-end checks
with freely licensed media. Dated [strict-verification evidence](../engineering/hardware-validation/2026-09-17-strict-sidecar-verification.md)
records the hardware and formats actually tested; it does not certify every GPU or HDR workflow.

## Standalone audio

Protocol 6 sidecars can encode music to Opus or MP3 using the library’s
selected audio encoder and bitrate. Music converted to AAC (`.m4a`) is always encoded on the
server, whatever the library's placement: the server writes the file's remaining tags and its marker
into it after the encode (see [Tags and cover art in converted files](configuration.md#tags-and-cover-art-in-converted-files)). A worker must prove that encoder before it can
claim the job; protocol 1–5 workers keep their existing video work. Music libraries
use the same placement controls as video libraries. With **Only on workers** and
strict verification enabled, an unsupported worker does not trigger local fallback.

Strict audio verification uses source/candidate probes, complete candidate decode,
primary-audio packet timestamps, channel/track/codec preservation, duration and size
gates, and configured EBU R128 loudness and true-peak checks. VMAF measures pictures
and does not apply to standalone audio. The server still scans/probes the library,
transfers and hashes files, evaluates evidence, and handles replacement and rollback.

Mac, Windows and Linux monitors display a source-audio spectrogram near the encode
position. Frequency is logarithmic from 0–24 kHz; time spans up to three seconds;
brighter colour means stronger signal. It samples only while a monitor is viewed,
at most once per 1.5 seconds, with one bounded process per job. Preview failure is
labelled and never fails an encode. The display is not a loudness or quality verdict.

Embedded covers are preserved when encoding to MP3 or AAC. Sources with embedded cover art remain
safely ineligible for Opus, with guidance to select AAC or MP3. Existing
channel compatibility and timed-lyrics guards apply unchanged.

![Mac Compact Monitor encoding a generated audio fixture with measured source spectrum](../images/optimisarr-sidecar-macos-audio.png)

![Windows Compact Monitor encoding a fabricated audio job with the measured generated spectrum](../images/optimisarr-sidecar-windows-audio.png)

![Linux sidecar audio monitor with a generated fixture](../images/optimisarr-sidecar-linux-audio-dark.png)

Documentation captures use fabricated jobs, never private media. All three platforms show a
spectrogram measured from a three-second generated chirp. Native captures use
the apps’ `--render-menu` and `--render-monitor` modes. See [capture instructions and
provenance](../images/README.md#sidecar-captures) to reproduce all three platforms.
