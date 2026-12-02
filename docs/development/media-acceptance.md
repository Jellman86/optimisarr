# Real-media acceptance harness

The harness drives a **new disposable Optimisarr instance** through the public API. It scans real
files, probes, enqueues, waits for verification, independently decodes and measures the candidate,
replaces only its own fixture copy, and proves rollback restores the original SHA-256. It never
connects to an arbitrary existing application URL or modifies an installed sidecar's pairing.

The normal unit, endpoint, browser and sidecar suites remain required. This suite adds evidence
from actual FFmpeg processes, files, HTTP transfers and worker implementations.
The [initial execution record](../engineering/hardware-validation/2026-09-17-media-acceptance.md)
lists measured results, defects found, and outstanding physical-host validation.

## Container CI gate

After building an image:

```bash
python3 scripts/media_acceptance.py --image optimisarr:test \
  --root /tmp/optimisarr-acceptance-001 --tier smoke
```

The root must not exist. The runner creates private config, data, work and quarantine directories,
starts the exact image with a random admin credential, and stops/removes only that container on
exit. Test data and evidence remain under the run root. No production media mounts are used.
Run against a local Docker daemon: bind mounts must refer to this machine's filesystem.

CI runs this after the existing final-image smoke and before image publication. A failed or blocked
acceptance case fails the job. CI retains reports, raw VMAF logs, probes and server logs for 14 days.
The small CI corpus is generated locally and requires no third-party media download.

## Native development

```bash
dotnet build Optimisarr.slnx --configuration Release -warnaserror
python3 scripts/media_acceptance.py \
  --native src/Optimisarr.Api/bin/Release/net10.0/Optimisarr.Api.dll \
  --ffmpeg /absolute/path/to/ffmpeg --ffprobe /absolute/path/to/ffprobe \
  --vmaf /absolute/path/to/ffmpeg-with-libvmaf \
  --root /tmp/optimisarr-acceptance-002
```

Native orchestration uses an isolated development runtime. FFmpeg must support the tested codecs, their decoders,
`libvmaf`, `ssim`, and `ebur128`. An encoder appearing in its listing does not prove the resulting
file can be decoded or that a required bit depth is supported; these are acceptance failures.
For image metadata coverage, use the application's normal ExifTool installation.

## Super-resolution and NVENC regression

```bash
python3 scripts/media_acceptance.py \
  --native src/Optimisarr.Api/bin/Release/net10.0/Optimisarr.Api.dll \
  --ffmpeg /absolute/path/to/ffmpeg --ffprobe /absolute/path/to/ffprobe \
  --regression super-resolution --local-encoder hevc_nvenc \
  --super-resolution-binary /absolute/path/to/realesrgan-ncnn-vulkan \
  --super-resolution-models /absolute/path/to/realesrgan \
  --root /absolute/path/to/new-super-resolution-run
```

The model root contains the release's `models` directory. Omit the engine paths to use the
server's bundled installation. The native Windows engine uses its `.exe` path. FFmpeg must
include libvmaf, and the server needs a working Vulkan device and the selected encoder.

This generates small SDR 8-bit and 10-bit videos and an anamorphic one (360x288 stored pixels of
shape 64:45, like half a widescreen DVD), each with lossless audio, a subtitle and an
attachment, then runs Real-ESRGAN `animevideov3` at 2× through actual application jobs. With no
`--local-encoder` the matrix covers H.264, HEVC and AV1 NVENC, excluding 10-bit H.264. Select
only encoders the physical GPU supports, or use `libx265` for a software-encoding control.
Each case requires application verification, doubled dimensions, every decoded frame, retained
bit depth and colour tags, unchanged decoded audio, A/V start alignment and copied streams, and
a passed **Picture shape** check. The anamorphic case also requires the source's pixel and display
shape on the result, and for H.264 and HEVC the 64:45 shape in the video bitstream itself.
It also proves automatic replacement remains suppressed, then explicitly replaces its own fixture
and rolls back to the original SHA-256. This is server-side coverage; it does not qualify worker
super-resolution or a different NVIDIA GPU.

## Uneven timing regression

Run the focused regression against a new disposable instance:

```bash
python3 scripts/media_acceptance.py --image optimisarr:test \
  --root /tmp/optimisarr-uneven-001 --regression uneven-timing \
  --local-encoder libx265 --fixture-seconds 16
```

The generated H.264 source declares equal 24 fps rates but contains 1 ms frame pairs and a long
pause. The harness verifies that those properties survived fixture creation. It then checks the
application verdict, every decoded picture timestamp, independent quality evidence, replacement
of its own fixture copy and byte-for-byte rollback. Add the normal fleet/worker arguments to run
it through strict worker verification. Both final-container and paired Linux-worker CI run this
case before publishing images.

This covers a duration measurement error exposed by [issue #289](https://github.com/Jellman86/optimisarr/issues/289).
Reordered packets can report a long decode span on a picture presented before the final picture.
Adding that span to each presentation time and taking the largest result can falsely extend the
video. The endpoint is the latest presentation timestamp plus that packet's duration. A genuinely
long final picture still counts in full. Duration tolerances, size gates and replacement safeguards
are unchanged. The regression uses generated media; private investigation inputs are not included.

Hardware checks on 3 October 2026 reproduced the same error with that generated source on
NVIDIA NVENC: the old packet calculation reported 20.199 seconds, while the corrected endpoint
was 15.982 seconds. Mac VideoToolbox, Intel QSV in the running server container, NVIDIA NVENC
and the Linux worker's libx265 each retained all 192 decoded pictures. Their largest timestamp
difference from the source was 0.063 ms. Quality and strict worker verification passed with the
existing gates. An isolated Mac fleet run also passed replacement and rollback.

For the longer input behind #289, a fresh NVIDIA candidate retained all 22,567 pictures with
identical decoded timestamps. Its corrected endpoint was 1,397.062 seconds rather than the old
calculation's 1,466.840 seconds. Fresh VMAF v1 samples passed the existing quality limits, but the
candidate was 93.1% larger and remained rejected by the size gate. Historical reports were kept
unchanged, and no production job or original was replaced during these checks.

## Initial-picture regression

```bash
python3 scripts/media_acceptance.py --image optimisarr:test \
  --root /tmp/optimisarr-initial-pictures-001 --regression initial-pictures \
  --local-encoder libx265 --fixture-seconds 16
```

This generates three MPEG-4 sources in VFW Matroska, with and without subtitles. Their initial
packets carry decode timestamps without presentation timestamps, using the same demuxer path
that exposed [issue #351](https://github.com/Jellman86/optimisarr/issues/351) with VC-1. Each source
has 400 pictures and lossless FLAC audio starting later than its first picture. Two also contain
a timed text cue. The third repeats an initial decode timestamp and puts a binary luminance
identifier on every picture. This proves picture order and identity independently of the frame
count. Equal-time packets retain their original bitstream order. Use 8 to 40 seconds for this
focused regression so its identifiers and evidence stay bounded. No private source media is
included in CI.

A full MP4-family video re-encode keeping the original frame rate checks the fresh source start.
For a positive declared start, a head probe reconstructs the first 128 video packet timestamps,
with a 30-second deadline and bounded output. If pictures precede that start, a shared input
offset corrects their origin before the encoder. Every retained track receives the same shift.
MP4 edit lists remain enabled. Missing timing evidence stops the job before encoding.
Other containers, remuxes, previews and intentional frame-rate conversions retain their existing
commands. The server performs this small planning probe even in strict worker mode.

Full video verification without an intentional frame-rate change now checks exact decoded-picture
counts. Packet counts are not a substitute. A count mismatch or unavailable counts blocks
replacement. Counting adds one full decode of the source and candidate; full-file and sampled VMAF reuse those
counts for frame pairing. Strict verification requests this evidence from protocol 9 sidecars,
with no server media-tool fallback. Older sidecars can still handle compatible assignments.

The regression independently checks normal-playback picture counts and every decoded timestamp,
quality, copied audio samples, the actual audio/picture start offset and retained subtitle timing.
It then replaces only its own fixture copy and proves byte-for-byte rollback. Source timestamp
reconstruction is explicit; the candidate is never repaired or read with edit lists disabled.
Both the final-container and paired Linux-worker CI gates run this regression.

Only the numbered repeated-timestamp fixture permits equal timestamps in the independent
oracle. It first requires complete picture identities in their expected order, then checks the
written candidate presentation timestamps against the known reconstructed source times with
the same 3 ms limit. Both presentation and best-effort fields are retained as evidence: FFmpeg
can choose decode timestamps for its best-effort field after repeated presentation times
([FFmpeg's selection code](https://github.com/FFmpeg/FFmpeg/blob/master/libavcodec/decode.c)).
Ordinary fixtures retain their existing strictly increasing timestamp checks. A negative control
damages the body of one repeated-time picture while keeping its identifier, and proves VMAF
measures it. Quality compares every decoded picture sequentially after count/timing checks, including
uneven sources. The numbered fixture also requires picture identity before measurement.
This test does not repair candidates or change production verification limits.
[Issue #353](https://github.com/Jellman86/optimisarr/issues/353) tracks the separate VC-1 timing
investigation; passing this generated regression alone does not settle that source's timing.

Production full-file VMAF also uses sequential picture comparison when source and candidate
decoded counts are equal and the encode keeps the source frame rate. Workers receive this
alternative and select it only after measuring both counts. Missing or unequal counts retain
the previous comparison, and the picture-retention gate still fails. Previews and intentional
frame-rate conversions retain their own preparation. Sampled windows also select absolute decoded
picture indices on both inputs, for every codec.
They decode from the beginning and do not choose an offset by maximising a visual score. This
prevents independent seek boundaries from changing the first picture and preserves evidence of
actual duplicated/replaced pictures even when total counts match. Timing and quality remain
separate checks; equal counts alone do not prove identity.

Hardware checks on 3 October 2026 retained all 400 generated pictures using Mac VideoToolbox,
Windows NVIDIA NVENC, Intel QSV in the server container and libx265 in the Linux worker.
Local and strict worker verification passed on each, with the configured quality and size gates.
The application-level Mac checks also cover the subtitle-free source, replacement and rollback.
These results cover the tested encoders and generated inputs, rather than every timestamp format.
Matching counts alone do not prove picture identity or identical timing. Quality and timing checks
remain separate. DTS-only sources without original presentation timestamps can have ambiguous
reconstructed timing; exact cadence preservation needs additional evidence for those inputs.

## Openly licensed corpus

```bash
python3 scripts/acceptance_corpus.py --root /tmp/optimisarr-corpus \
  --ffmpeg /absolute/path/to/ffmpeg --ffprobe /absolute/path/to/ffprobe
```

This downloads pinned Big Buck Bunny and Tears of Steel releases (about 437 MB total), checks
their exact lengths and SHA-256 digests, and creates three 12-second excerpts from each.
`--source bunny` or `--source tears` selects one film. `--seconds` allows longer excerpts up to
600 seconds. Downloads use a cache; changed upstream bytes are rejected rather than silently
becoming a new baseline. ZIP extraction selects one named, size-bounded member.

Each `corpus.json` records source licence and attribution, source/archive and excerpt hashes,
tool versions, extraction start and duration, and decoded stream information. An `ATTRIBUTION.txt`
accompanies the corpus. Prepared clips are copied into the isolated run root after checking their
hashes; sources outside the manifest directory and escaping symlinks are rejected.

Both films are CC BY 3.0: [Big Buck Bunny](https://peach.blender.org/about/) and
[Tears of Steel](https://media.xiph.org/tearsofsteel/README.txt). The pinned distribution copies are
already lossy: Bunny is 320×180 and Tears is 720p. The current excerpts are normalized to 640-pixel
width and lossless FFV1/FLAC **after decoding those copies**. These are reproducible workflow and
quality-regression fixtures, not lossless cinema masters or UHD/HDR certification.

## Fleet matrix and isolated workers

```bash
python3 scripts/media_acceptance.py --image optimisarr:test \
  --root /tmp/optimisarr-fleet-001 --tier fleet \
  --device /dev/dri:/dev/dri \
  --corpus /tmp/optimisarr-corpus/corpus.json \
  --listen 0.0.0.0 --port 18787 --pairing-wait 180 \
  --expected-worker acceptance-picard-hevc_nvenc \
  --expected-worker acceptance-mac-hevc_videotoolbox
```

Use `--gpus all` instead of the device mapping for NVIDIA Docker installations. Only expose the
temporary port to the intended worker hosts. The server prints short-lived pairing PINs during
the pairing interval. Pair the disposable launchers below, **not the installed production workers**.
An explicitly expected but absent worker produces a blocked result and a nonzero exit code.
A fleet run with no paired workers is also blocked. List every required physical machine with
`--expected-worker`; discovery alone cannot distinguish an intentionally absent host from a forgotten one.

The default fleet matrix runs every available local encoder and every recognized advertised
worker encoder against SDR, VFR, nonzero-timestamp and 10-bit fixtures plus imported clips. It also
checks adaptive quality selection locally and on each worker. H.264's documented rejection of
10-bit inputs is tested as an eligibility refusal. Selected local hardware encoders also receive
a compressed H.264 source with hardware decode enabled and an impossible VMAF policy. That case
requires completed software-decode retry evidence and a recorded VMAF rejection, unchanged original,
and no replacement history; a generic FFmpeg failure cannot satisfy it. Other failures remain failures.

Use `--local-encoder libx265` and repeated `--fixture-variant sdr` / `--fixture-variant vfr` to narrow
a diagnostic rerun. The report records the selected matrix; narrowing does not certify omitted
combinations. `--timeout` bounds each job; a timeout requests cancellation and is blocked, never
passed. Each rerun uses a new root so stale jobs and old evidence cannot satisfy new assertions.

For endurance runs, add `--fixture-seconds 600 --soak-cycles 20 --timeout 7200`. This repeats
encode, independent verification, replacement and rollback on the same running instance and each
selected worker, retaining queue/worker/free-space snapshots after each cycle. Fixture copies and
reports intentionally accumulate; provision disk accordingly. This exercises repeated lifecycle
work, but does not yet assert a quantitative memory-leak or GPU-memory threshold.

### Linux sidecar and RAM evidence

Use the existing Linux worker executable with the native runner. Keep `--root` on durable storage and use `--worker-scratch-root`
for a new directory on an operator-provisioned tmpfs. Add `--require-worker-ram` to require proof.
Some hosts clear user-owned `/dev/shm` files when the last login session ends; keeping reports,
configuration and fixtures outside tmpfs preserves the evidence. Pass the production FFmpeg/ffprobe and independent VMAF paths explicitly.
The runner supplies isolated config, scratch, pairing and a private loopback dashboard port:

```bash
python3 scripts/media_acceptance.py --native /build/server/Optimisarr.Api.dll \
  --worker-command '["dotnet", "/build/worker/Optimisarr.Sidecar.Linux.dll"]' \
  --ffmpeg /tools/ffmpeg --ffprobe /tools/ffprobe --vmaf /tools/ffmpeg-vmaf \
  --tier fleet --root /var/tmp/optimisarr-run-001 --require-worker-ram \
  --worker-scratch-root /dev/shm/optimisarr-worker-001 \
  --local-encoder libx265 --worker-encoder hevc_qsv --worker-encoder hevc_vaapi
```

Linux observations check the actual scratch filesystem, source and candidate files with nonzero
length, source media details, valid CPU/GPU samples, and removal of job files and monitor entries.
Unavailable GPU telemetry stays unknown; it is never treated as a zero-load measurement. Evidence
is retained beside each video case as `worker-samples.json` and `worker-monitor.json`. A job too fast
to sample is blocked with instructions to use a longer fixture. RAM checks do not claim GPU frame
residency: separate compressed H.264 cases require an actual GPU-decode command, complete frame
counts, full decoding and independent quality verification.

On **disposable local Linux Docker daemons**, including CI, use `--worker-image` instead:

```bash
python3 scripts/media_acceptance.py --image optimisarr:test \
  --worker-image optimisarr-sidecar:test --tier fleet \
  --root /tmp/optimisarr-container-fleet-001 \
  --local-encoder libx265 --worker-encoder libx265 --fixture-variant sdr
```

This launches the final sidecar image with a 1 GiB tmpfs and 2 GiB memory limit, pairs it to the
owned test server, requires RAM observations, and removes only its own containers afterwards.
The Linux sidecar workflow runs this gate **before publishing** and retains evidence for 14 days.
Host networking is used only on the disposable test daemon. Managed servers must use their
Git-backed stack manager for Docker lifecycle changes; run native isolated acceptance there.
The installed sidecar keeps its existing server identity throughout either method.

### Unavailable workers and regression coverage

A missing executable or encoder records blocked coverage and the runner continues with available
encoders and local tests. A crashing launcher is a failure. Before each remote job the runner checks
current worker availability; if a worker goes offline during a pending job, it requests cancellation
and records the missing coverage. `--expected-worker` is checked against the final live fleet too.
A blocked run returns 2, a failed run returns 1, and both fail CI. An empty report cannot pass.
Do not remove a required host from the arguments merely to obtain a green report.

| Past failure or risk | Regression evidence |
|---|---|
| Intel frame-pool exhaustion returning success with missing pictures | Remote H.264 GPU-decode case plus independent decoded frame counts/cadence and full decode |
| RAM setting silently using disk or leaking working files | Linux filesystem and live source/candidate observations; cleanup after successful, rejected and cancelled jobs |
| Cancellation followed by a late upload or release reviving work | Protocol-fault cases plus real remote active-job cancellation and lease release |
| Worker loses server contact during deployment | Abrupt restart of the owned server; same worker identities must check in again, then run the remaining matrix |
| Worker-only placement falls back locally | All test workers drained; the job must remain queued without changing its original |
| Worker VMAF differs from the server or measurement drops frames | Strict worker evidence checked against raw independent VMAF and picture counts |
| A rejected candidate replaces the source, or repeat replace corrupts history | Impossible-quality rejection, duplicate replace, quarantine hash and byte-for-byte rollback |
| One unavailable target hides all other coverage | Harness self-tests for partial startup, absent executables, stale availability and disconnect cancellation |
| Lossy AAC search windows have the wrong length (#469) | Generated `soundtrack-quality` lossy-AAC gate and adaptive cases; real AAC sources in the private house corpus |
| Language-suffixed mkvmerge duration statistics are ignored (#469) | C# `SoundtrackQualityTests` and Swift `AudioQualityTests` parser tests; checksum-pinned house clips |
| FFmpeg-muxed files later edited by mkvpropedit have only `DURATION-eng` (#470) | Generated FFmpeg metadata emulation asserts Lavf muxing, suffixed duration/statistics app and absence of plain duration before gate assessment; real mkvpropedit files stay in the house corpus. mkvtoolnix is not in the image |
| Stale mkvmerge statistics override FFmpeg output duration (#469) | C#/Swift parser tests explicitly select freshly written plain duration; house `stale-statistics` property exercises actual retained metadata |
| MP4 cannot retain a source track title (#469) | Generated titled-source → MP4 case asserts the title is absent, both languages survive and the measured gate passes |
| Near-full-scale source encodes decode above ±1.0 (#471) | Generated ~0.98-peak source, independently measured source/candidate peaks, AAC decode overs and a measured final gate; native-helper corruption/finite-input tests |
| Surround or mono is refused despite the configured stereo downmix (#472) | Existing 5.1 FLAC downmix, kept-surround rejection and adaptive cases; new mono gate/adaptive cases require the versioned downmix reference and stereo output; house E-AC-3 5.1(side), Opus 7.1 and mixed-track properties |
| Negative-start Opus makes the first window 46 ms short (#474, fixed in #478) | Generated near-start Opus and late-audio cases guard decoder pre-roll and post-trim sample counts. This build includes the #474 near-start Opus decoder pre-roll fix. Requalify checksum-pinned negative-start Opus clips against the current build and record their observed outcomes; the former first-window refusal is no longer an accepted product limitation. Missing track duration and unsupported picture/container offsets remain fail-closed limitations. |
| Legacy MKV has no per-track duration and >100 ms video lead (accepted limitation) | Expected blocked house entry preserves the exact short-file bytes; original must remain unchanged |
| Large subtitle-heavy sources outlive a 30-second worker claim (#466) | `SubtitleTimelineVerdictsTests` cover shared/invalidation/retry cache behavior; interactive fleet regressions exercise claims. House clips retain subtitle streams/attachments, but short clips do not prove full-file latency; the first uncached claim can still time out |

These cases supplement the shared worker unit suites and macOS live RAM-volume tests. Linux
RAM observation does not certify Windows RAM-disk software or the macOS RAM allocator. Keep
physical-host runs for those platforms and list required hosts explicitly. Server restart here is
an idle-control-plane reconnect test; a long network partition during an active encode remains
separate coverage.

For the complete release command, exact image/package receipts, private house corpus and the
redacted summary to attach to a release, follow [Release regression check](release-check.md).
Full harness reports and corpus manifests contain private paths/tags and must stay on the host.

### macOS launcher

```bash
cd sidecars/macos
swift build --configuration release --product AcceptanceWorker
```

Run the resulting `AcceptanceWorker` executable with these environment variables:

```text
OPTIMISARR_FFMPEG=/path/to/ffmpeg
OPTIMISARR_FFPROBE=/path/to/ffprobe
OPTIMISARR_ACCEPTANCE_SERVER=http://test-server:18787
OPTIMISARR_ACCEPTANCE_PIN=<current test PIN>
OPTIMISARR_ACCEPTANCE_NAME=acceptance-mac-hevc_videotoolbox
OPTIMISARR_ACCEPTANCE_ENCODER=hevc_videotoolbox
OPTIMISARR_ACCEPTANCE_SCRATCH=/new/empty/worker-scratch
```

It uses the actual `SidecarCore` capability prober, protocol client, transfer logic, VMAF measurement,
adaptive search, job runner and production session lifecycle. Server restarts exercise the same
reconnection and concurrent heartbeat behavior as the installed app. Its credential exists only in memory; it never opens the app's
Keychain or preferences. The selected encoder must pass the production capability probe before
pairing. Advertising that single proved encoder makes the ordinary scheduler deterministic.
Start one process per encoder to cover every encoder on a physical host. Use unique names.

For a local Mac, the runner can discover, pair and stop the launchers automatically:

```bash
python3 scripts/media_acceptance.py \
  --native src/Optimisarr.Api/bin/Release/net10.0/Optimisarr.Api.dll \
  --ffmpeg /path/to/ffmpeg --ffprobe /path/to/ffprobe \
  --tier fleet --root /tmp/optimisarr-mac-fleet-001 \
  --worker-command '["/absolute/path/to/AcceptanceWorker"]'
```

`--worker-encoder hevc_videotoolbox` restricts automatic discovery when investigating one path.
The installed Mac sidecar stays paired to its existing server.

### Windows launcher

```powershell
dotnet build sidecars/windows/src/Optimisarr.Sidecar.Acceptance --configuration Release
```

Set the same environment variables (Windows paths, e.g. `C:\acceptance\scratch-nvenc`, and a unique
name such as `acceptance-picard-hevc_nvenc`), then run the built
`Optimisarr.Sidecar.Acceptance.exe`. Keep `ffprobe.exe` beside `ffmpeg.exe`, as required by the
production Windows runner. The launcher uses the real Windows sidecar core without opening the
service's settings/credential store. It refuses to run on another OS; building its code on a Mac
does not constitute Windows hardware evidence. Stop remote launchers after the run.

### Strict sidecar-only verification

Remote verification defaults on for fresh installations. **Verify entirely on the sidecar** in
**Settings → Files & safety → Remote workers** makes the control plane issue full-verification contracts only to
sidecars using protocol 2 or newer. The sidecar performs both probes, a complete candidate decode, packet-timestamp
checks and, when the library policy asks for them, loudness/true-peak measurements. Existing worker
quality reports still carry VMAF evidence. Every report is bound to the lease contract, the source
hash and the delivered candidate hash before the server evaluates it.

This mode is deliberately strict: missing evidence, an unavailable media tool,
or evidence for different bytes fails the job. Older sidecars cannot claim these assignments;
upgraded sidecars renegotiate their protocol on heartbeat without needing to pair again.
The server parses returned JSON and applies the verification policy, but does not invoke media
tools during verification of that lease. Choose **Only on workers** placement as well to prevent
local encoding fallback when no compatible worker is available.

The fleet acceptance run exercises this mode by default. Use `--server-verification` with
`--tier fleet` to deliberately test the old server-verification mode; `--sidecar-verification`
remains an accepted explicit spelling for the default. The report
records `strictWorkerVerification`, and each remote result must record
`verificationLocation: Worker`; server fallback cannot satisfy the assertion.
Run once with the default and once with `--server-verification` when validating both configurations.
The independent reference measurement still runs in the harness to check the
worker's result; this is test evidence, not production server verification.

This does not make the server idle. Scanning, initial probing, assignment preparation (including
filter planning), transfers and hashes, database updates, policy evaluation and replacement still
run there. Video/audio previews and calibration can use bounded complete-source worker segments. Remux and
fixed-image jobs retain their existing local paths.
Fresh installations default to strict worker verification; the harness fleet tier also defaults to strict mode. Existing saved policies are preserved. Preserve an already selected
strict policy during upgrades; unsupported workers cannot claim its assignments.

## What is asserted

| Area | Executable acceptance coverage |
|---|---|
| Lifecycle | Scan, probe, eligibility, real queue dispatch, normal/failing verification, duplicate replace, quarantine, byte-for-byte rollback |
| Quality | Full sequential decode, raw frame VMAF, independent offset harmonic mean/p5/minimum, 93/80/50 gates, impossible 100/100/100 rejection, model/frame-count/aggregate agreement |
| Structure | Actual codec, dimensions, bit depth/pixel format, available colour tags, retained streams/languages/channels, exact decoded audio on copy paths |
| Timing | Decoded frame counts and timestamp cadence checked before VMAF normalization; VFR and nonzero origins |
| Audio/images | FLAC→AAC loudness/peak/metadata checks and rollback; opaque BMP→JPEG SSIM/structure and rollback |
| Disposable work | Short-preview quality, original preservation and cleanup; fleet calibration preparation/playable sample metadata |
| Scheduling | Queued and running cancellation, released encode slots, low-disk-space refusal, overlapping jobs with different inputs and the same basename |
| Recovery | Abrupt restart of the owned smoke server preserves manual pause and queued work; recovered output is measured and rolled back |
| Worker identity | Required machine present, actual job worker matches, actual encoder and output codec match |
| Transfer faults | Wrong credential/source, truncated upload, malformed quality evidence, range resume, duplicate chunks, late result after cancellation, corrupt media with valid transport hashes |
| Verifier self-check | Deliberate black frames, missing pictures and truncated video must be rejected for the expected reason |

The reference implementation does not import production command builders or parsers. It pins the
existing HD/UHD VMAF model family, records the command and recomputes statistics from raw frame
JSON. The two files must first retain the same decoded pictures and timing. For VMAF, both are then
normalized to the reference cadence, matching the declared scoring contract. A 0.25-point aggregate
tolerance permits numerical variation; it never lowers the quality gate thresholds.

This is not a claim of exhaustive media certification. Genuine HDR/Dolby Vision mastering and
tone-map fidelity, ICC/EXIF-bearing image corpus, full driver telemetry, sampled-window
versus full-film audits, real worker network partition/process-kill recovery, filesystem exhaustion during
replacement and quantitative resource-leak thresholds remain separate required release evidence. Existing unit and
endpoint tests cover many of those policies, but a green smoke run cannot substitute for hardware
acceptance. The harness deliberately refuses HDR reference scoring until its transform is specified.

## Reports and troubleshooting

Reports include a machine-readable summary of passed, failed and blocked selected cases.
Every run writes `report/index.html`, `report/report.json` and `report/junit.xml`, plus per-case
settings, application reports, probe JSON, exact reference measurement commands, raw VMAF frames,
and output hashes. Exit codes: **0** all selected cases passed; **1** failure; **2** missing facility
or timeout; **130** interrupted. Blocked cases are JUnit errors, not skipped successes. Reports HTML-
escape external text. Credentials are passed through the environment and omitted from artifacts.

All fixture copies and candidates remain under the run root for diagnosis. Quarantined copies are
not approved/purged during normal tests. Delete a completed run directory only when its evidence
is no longer needed. Never point cleanup at a production library.

Run harness self-tests with:

```bash
python3 -m unittest discover -s scripts/tests -p 'test_*.py'
```


### Investigating frame pairing on retained files

Use this read-only diagnostic when VMAF has very low individual frames despite passing decode and
timeline checks. It compares independently sought windows with absolute decoded-frame windows,
records both packet and decoded-frame counts, and saves commands, stderr and raw VMAF JSON.
It supports SDR files with matching dimensions; scores are diagnostic and never authorize replacement.
Use retained candidates or disposable copies, and give each run a new output directory.

```bash
python3 scripts/diagnose_frame_pairing.py \
  --ffmpeg /path/to/ffmpeg --ffprobe /path/to/ffprobe \
  --source /evidence/source.mkv --candidate /evidence/candidate.mp4 \
  --starts 123 635 1147 --seconds 10 --root /evidence/pairing-run-1
```

For a suspected one-frame content shift, add `--frame-offsets -1 0 1` (or include
`2` for a two-frame diagnostic). The sought baseline still runs once; only the
sequential comparisons shift the candidate's absolute frame range, while the source
range stays fixed. Choose a window later than the beginning when testing negative
offsets. The zero-offset result is always required. A higher score after independently
seeking the files does not by itself prove an encoded-content shift: container/audio
origins can make the sought windows begin on adjacent pictures. Compare the sequential
zero-offset and candidate-offset results before drawing that conclusion. These
comparisons never change production alignment or authorise replacement.

VC-1 Matroska regression: a retained equal-frame candidate scored 9.49 in a sought 10-second
window and 94.25 when decoded sequentially. Three absolute-frame windows scored 94–95.
The shared production command now avoids input seeking for all complete, equal-frame
comparisons (#406), including H.264 and 50 fps sources. Sequential comparison costs more decoding
time, especially for late windows; VMAF still assesses only the selected window, and no alignment
probes are run for this deterministic path. Disposable cut clips retain their own policy.

The local server's five-minute idle watchdog counts advancing decoded-frame counters while
each input approaches a sequential sample. Counters stop at the sample boundary, where actual
VMAF output must advance. Repeated counters, repeated output time and ordinary process activity
cannot extend the deadline. Decoding does not advance the displayed scoring percentage or
substitute for a valid score. Timeout diagnostics identify the window and last observed counters;
cancellation and timeout terminate and reap FFmpeg before scratch cleanup. Worker commands and
their existing contracts are unchanged. See the
[13 October watchdog acceptance record](../engineering/hardware-validation/2026-10-13-vmaf-decode-watchdog.md).

When frame counts are unequal or unavailable, timestamp comparison retains a bounded ±1-frame
alignment search. Its sparse probes cover the window (up to 40 seconds), rather than only its
first five seconds. Five-second blocks must support one consistent correction; conflicting blocks,
incomplete coverage and mismatched sampled frame identities keep the baseline. Final measurement
uses the original model and sampling settings, with no per-scene offset splicing or threshold
changes. Missing baseline evidence cannot authorise a correction. Hardware-to-software fallback
reassesses alignment using the actual software decoder.

The [12 October acceptance record](../engineering/hardware-validation/2026-10-12-vmaf-window-alignment.md)
contains the timestamp-step reproduction, negative controls, retained-media scores and native
Windows NVENC results, with the sequential-decoding cost and unqualified cases made explicit.

A separate Mac candidate had 32,283 packets but only 32,282 decoded frames. Packet equality must
not select frame-number pairing. That candidate remained below the quality gate after a diagnostic
one-frame alignment check, so this case does not justify lowering thresholds or automatic replacement.

Retries now retain up to eight previous attempt reports. The failed-job log API also exposes
worker window summaries and planned commands, or the observed and allowed size for budget failures.
Legacy worker quality reports do not identify which pairing command they selected; diagnostics label
that uncertainty explicitly. These summaries supplement the verification report rather than changing
its verdict.

### Subtitle container regression

Use `--regression subtitle-mux` for a focused matrix of MP4 timed-text subtitles converted to
Matroska ASS. The harness generates two Unicode subtitle tracks with language tags and lossless
audio, verifies the complete output, independently compares subtitle text and timing, and exercises
replacement and rollback. Fleet mode repeats this on each selected worker under strict sidecar
verification. Per-track subtitle codec options require protocol 4; update sidecars alongside the
server. Earlier protocols still receive ordinary jobs.

```bash
python3 scripts/media_acceptance.py --regression subtitle-mux \
  --native src/Optimisarr.Api/bin/Release/net10.0/Optimisarr.Api.dll \
  --ffmpeg /path/to/ffmpeg --ffprobe /path/to/ffprobe \
  --root /tmp/optimisarr-subtitle-regression-001
```

### Fractional timestamp regression

Use `--regression fractional-timing` to encode a freely generated 24000/1001 H.264 Matroska
fixture to MP4. Its video starts 21 ms after a subtitle cue at zero, and the container stores
millisecond timestamps. Rounding these timestamps to the encoder's default frame timebase
previously caused QSV duplicate-DTS failures and NVENC duplicate presentation timestamps.
The fixture has no audio so audio priming and padding cannot disguise the picture-timing result;
the normal matrix continues to check decoded lossless audio hashes.

The focused run checks complete verification, every decoded picture, timestamp cadence,
independent v0 VMAF, replacement and rollback. Fleet mode repeats it under strict sidecar
verification on each selected worker. Container CI runs the focused CPU-to-MP4 regression
against the final image and retains its report beside the ordinary media acceptance evidence.
Use `--fixture-variant fractional` to include it in the
normal Matroska matrix too. Frame-rate caps and the constant-rate AV1 NVENC timestamp exception
are separate paths and retain their existing behavior.

```bash
python3 scripts/media_acceptance.py --regression fractional-timing \
  --native src/Optimisarr.Api/bin/Release/net10.0/Optimisarr.Api.dll \
  --ffmpeg /path/to/ffmpeg --ffprobe /path/to/ffprobe --fixture-seconds 16 \
  --root /tmp/optimisarr-fractional-regression-001
```

### Overlapping subtitle regression

Use `--regression subtitle-overlap` to test MP4 planning with simultaneous English cues,
partially overlapping Japanese cues and a compatible French track. Keeping all three must
select Matroska and preserve every cue. Keeping only French must produce MP4 timed text.
Both cases compare exact cue text, timestamps, languages and track order, perform full
verification and independent VMAF/frame checks, and exercise replacement and rollback.
The generated fixture contains no private media. CI runs both cases against the final image.

```bash
python3 scripts/media_acceptance.py --regression subtitle-overlap \
  --native /build/server/Optimisarr.Api.dll --ffmpeg /tools/ffmpeg --ffprobe /tools/ffprobe \
  --local-encoder libx265 --fixture-seconds 16 \
  --root /tmp/optimisarr-subtitle-overlap-001
```

Add the fleet worker arguments described above to exercise strict sidecar verification.
The server reads subtitle packet timestamps during planning, without decoding media or
collecting cue text. It stops when an incompatible kept timeline is proved. Missing timing
selects Matroska conservatively; a failed probe stops planning. Tracks removed by the
library's language rules do not force a fallback. This uses existing sidecar protocol 4
commands and leaves production verification gates unchanged.

### Copied ALAC tail regression

Use `--regression alac-copy` to check three generated-media output paths: Matroska ALAC must stay
in Matroska when audio is copied; ALAC encoded directly into MP4 must remain eligible for MP4
copy; and removing the ALAC track from a mixed FLAC/ALAC Matroska source must allow MP4.
A fourth case excludes an unchanged fallback remux before queueing, with its reason and original intact.
Each output case verifies the planned container, kept codecs/languages, complete verification,
independent picture quality/cadence, exact decoded PCM hashes, size savings, replacement and
rollback. Decoded-audio evidence is saved beside the quality report. Edit lists remain enabled.

```bash
python3 scripts/media_acceptance.py --regression alac-copy \
  --native src/Optimisarr.Api/bin/Release/net10.0/Optimisarr.Api.dll \
  --ffmpeg /path/to/ffmpeg --ffprobe /path/to/ffprobe \
  --local-encoder libx265 --fixture-seconds 16 \
  --root /tmp/optimisarr-alac-copy-001
```

Fleet arguments exercise the same cases with strict worker verification. Final-container CI
runs all four. The fixture has 768,000 audio samples at 48 kHz over 16 seconds, with a partial
final ALAC packet. Normal copying from Matroska into MP4 reproduced a 2,048-sample loss during
playback in the tested toolchains; these are present when edit lists are ignored, but globally
ignoring edit lists would endanger other streams' valid priming and offsets. Container fallback
preserves the copied samples instead. This is a planning safeguard for the evidenced Matroska
copy path, not a new general PCM-equality production gate or a certification of every ALAC container.

## Video tags and cover art

Use `--regression video-tags` to check that an iTunes-tagged MP4 and MOV keep their tags and cover
art through an HEVC re-encode with the library keeping each file's container, which writes both
into MP4 (#598). The fixture carries a title, date,
short and long descriptions, show, season and episode numbers, media kind, HD flag, a freeform
rating item and a JPEG cover, written by the harness's own box writer. The case requires passing
**Movie tags** and **Embedded artwork** checks, reads the candidate's atoms with the harness's box
reader, and requires every source item byte for byte apart from `©too`, one cover picture, and the
marker, which ffprobe must read too. It then decodes the whole candidate, replaces, and rolls back.
The smoke tier runs the same two cases. The MOV fixture is written by FFmpeg's MP4 muxer under a
`.mov` name, because its MOV muxer writes no iTunes list to fill.

```sh
python3 scripts/media_acceptance.py --image optimisarr:acceptance \
  --root /tmp/optimisarr-video-tags-run --regression video-tags
```

## Focused standalone audio matrix

Use `--regression audio` on a fresh isolated instance. It tests local AAC, Opus,
MP3, and MP3 and AAC cover preservation. Four AAC cases read the M4A's tag atoms with the
harness's own box reader, not FFmpeg, which reads QuickTime keys as readily as iTunes atoms (#593):
a tagged FLAC with cover art must come out with iTunes atoms for its standard tags, track and disc
totals, sort name, MusicBrainz IDs, ReplayGain, BPM, language and a tag whose name holds a colon,
its cover in `covr` byte for byte, and the marker; an MP3 with a `TLAN` language frame and the
track "number" `A1` must keep both as iTunes items, the track as text rather than FFmpeg's `trkn`;
an iTunes-tagged ALAC file must keep every atom byte for byte apart from `©too` and `iTunSMPB`;
and an ALAC file tagged with QuickTime keys must come out with iTunes atoms.
`--tier fleet --worker-command …` or `--worker-image …` repeats all three codecs on every paired
worker, plus stereo downmixing and MP3 cover retention. AAC always runs on the server, because the
server writes the M4A's remaining tags after the encode, so the worker AAC cases expect the server. Every successful case independently decodes
the whole candidate, checks codec/channels/artist/title, EBU R128 loudness and true
peak, requires correct worker attribution and strict worker verification, then
replaces and rolls back to the exact original hash. Missing encoders are reported
as blocked coverage, never silently counted as passes.

```sh
python3 scripts/media_acceptance.py --image optimisarr:acceptance \
  --root /tmp/optimisarr-audio-run --regression audio
```

Native runs work on macOS, Windows and Linux; cleanup targets only the owned
server process and its children. Generated seeded pink-noise and test-pattern
cover fixtures are created by the harness and contain no production media.
The final server image and paired Linux sidecar image run this matrix in CI.
Negative decode, packet regression, duration, channel loss, codec mismatch,
loudness, clipping and incomplete evidence cases also have deterministic tests.

### VMAF v1 evidence

New ordinary SDR jobs use v1.0.16 HD/UHD; existing numeric floors remain policy choices, not a
perceptual calibration guarantee. The independent oracle supplies the actual candidate width,
height and 8/10-bit depth to CAMBI and measures at 10-bit precision. HDR/HFR and frame-rate
conversions retain legacy policy. Protocol 7 workers must prove both v1 models and probe each
candidate before scoring. A damaged CRF-45 fixture exercises rejection: a clean tiny fixture can
legitimately reach 100, so a floor of 100 alone is not a negative control.

`--vmaf-shadow` adds opt-in server research under both legacy and v1 models. The selected job
model remains authoritative. Strict sidecar-only mode without that flag performs media scoring
on its worker; the server still orchestrates transfers, validates evidence and replaces files.
See the [implementation and NVIDIA plan](vmaf-v1-and-nvidia-plan.md).

## Correlated diagnostic acceptance

Add `--diagnostics` to a smoke or fleet run to start an explicit capture on the disposable
server, collect final worker uploads, validate schema/privacy/correlation/tool and replacement
evidence, pin the result, and prove history survives restart. The first capture explicitly
persists across the harness restart; a second default capture must stop on restart.
The standard server smoke and Linux paired fleet CI gates enable this check.

For an SSH adapter passed with `--worker-command`, use `--worker-remote` to disable local
scratch/dashboard observations that cannot inspect the remote host. The adapter must forward
termination to its own disposable process, preserve the acceptance environment, and make the
server reachable; use `--listen 0.0.0.0` only on a trusted test network. This option cannot be
combined with `--require-worker-ram`, whose local observations would be invalid for that worker.

### Interactive sample regression

Use `--regression interactive-samples` for a generated 64-second source, saved-codec calibration,
preview delivery, browser reference identity and strict worker evidence. The default quality ladder
requires the selected-settings calibration change (#430). A smoke run checks the local HEVC path;
a fleet run requires explicit `--expected-worker` names and tests each worker's proved encoder.
Workers must be acceptance launchers paired only to the isolated instance. The independent oracle
checks every decoded frame and copied audio of each complete transferred source segment. Video
segments can retain keyframe pre-roll; browser scene clocks are checked separately from full-segment
verification. Keep reports outside the repository and use a new root for every run.

Use `--regression interactive-lifecycle --tier fleet` with the same explicit workers for a
shorter lifecycle run: queued and active preview cancellation, released leases, and idle server
restart with unchanged worker identities. A `libx265` worker also exercises a deliberately
rejected normal job and its one higher-quality retry under CPU/WorkerOnly policy. Both attempts
must stay on that worker and encoder, with unchanged original bytes and no replacement history.
These tests do not certify a long network partition during an active encode or installed-package
upgrade behavior.
