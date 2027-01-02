# Optimisarr Roadmap

This roadmap is intentionally implementation-focused. The goal is to build a
small, reliable core first, then widen codec, GPU, and automation support once
the replacement workflow is trustworthy.

## How to use this roadmap

- Entries are ordered by product and safety dependency, not by promised date.
- Each entry describes an outcome and the evidence needed to call it complete;
  a priority is not a release promise.
- GitHub issues hold implementation-ready scope, acceptance criteria, and
  discussion. Short-lived pull requests deliver reviewable slices into `dev`.
- Implemented user/operator behaviour moves to `CHANGELOG.md`; detailed
  engineering history belongs in
  [`engineering/history.md`](engineering/history.md).
- Code and tests remain the source of truth. Never present roadmap work as
  shipped until the repository proves it. The converse matters too: an entry left
  describing finished work as outstanding sends effort at an item that has none.
- Current delivery status reconciled against `dev` and the 0.2.32 release: **2026-12-31**.
  Earlier reconciliation notes below retain their own dates and scope.

## Current delivery status, reconciled 2026-12-31

[0.2.32 is released](https://github.com/Jellman86/optimisarr/releases/tag/v0.2.32) on `main` and
synced back to `dev`. Four releases shipped since the previous December 5 checkpoint:

- **0.2.29 (2026-12-05):** verbatim MP4/M4V/MOV movie tags and cover art (#598), verbatim MP3
  ID3v2/ID3v1 preservation during trim-only silence removal (#595), `av1_vaapi` quality mapping
  (#605), FFmpeg 9.1 for VMAF (#622), four-thread frame counting (#626), Unraid Linux sidecar
  template (#617), and nine reliability/performance PRs from Sonnyvitus (#631 to #639).
- **0.2.30 (2026-12-11):** 10-bit and 12-bit black-bar crop detection (#644), 12-bit HEVC `Rext`
  verification, .NET 10.0.16 macOS codesigning fix, Windows long-path image measurement, and
  expanded fleet release verification.
- **0.2.31 (2026-12-21):** tiled HEIC/EXIF portrait rotation and 26-megapixel SSIMULACRA2 (#688),
  uncapped NVENC `-maxrate 500000k` (#666), per-job/server/worker operational log files replacing
  diagnostic capture (#677), GPU-accelerated output frame counting (#665), Pulse/Green/Blue colour
  schemes, Polish (`pl`) plus an audit of all eight existing non-English translations, Dashboard
  redesign and tooltips, custom theme-styled controls, Windows tray work-folder/concurrency settings
  (carried over from #603), and safe library deletion with quarantine protection.
- **0.2.32 (2026-12-29):** **Settings → About** page, Vietnamese (`vi`) and searchable inline-SVG
  flag language selector (#701, #702), Linux sidecar page translated into all 11 languages (#703),
  clearer first-run setup guidance (#519), legacy diagnostic capture tables dropped (#677), and
  OCI image labels plus Unraid/README discoverability updates.

**Merged to `dev` since 0.2.32, not yet released (2026-12-31):**

- macOS capability probes moved out of the shared `$TMPDIR` into Optimisarr's own folder (#713,
  PR #714).
- Sampled VMAF windows seek directly when a constant-frame-rate MKV source and output have identical
  stored picture times, with automatic fallback to sequential decoding (#671, PR #716).
- HTTP security headers, a tested Content-Security-Policy and generic public readiness failures
  (PR #717).
- Byte budgets, free-space checks and idle timeouts for worker candidate uploads (PR #718).
- One FFmpeg filter-path escaping rule for the server and every sidecar, VMAF attribution in
  verification reports, and documented worker trust limits (PR #722).
- External GitHub Actions and Docker base images pinned to exact commits and digests, kept current by
  Dependabot and checked by tests (PR #721).
- One set of rules for saved and imported integrations (PR #723). An import never sends a stored token
  or key to an address that only the backup knows (PR #725).
- AI super-resolution on Windows and Linux workers, offered only to a worker that upscaled a test
  picture with the same engine, model and scale on its own GPU (PR #724).
- The GPU frame count is kept when Intel's video driver library prints start-up messages (PR #719),
  and output frames are counted during the decode health check instead of in a second decode
  (PR #720).

**Active open work on `dev` (2026-12-31):**

- Open community/feature issues: reusable profiles and simpler setup (#519, awaiting contributor
  design input on the open questions posted after setup feedback), additional super-resolution
  models beyond Real-CUGAN and Real-ESRGAN (#491), and perceptual non-identical duplicate matching
  (D4 to D6 under #397; D3 exact-copy quarantine, restore, and opt-in Film/TV daily cleanup have
  shipped).
- Open Dependabot PRs: #539, #540, #661, and #662 (.NET 11 major-version bumps; held while the
  project targets .NET 10).

## Historical delivery reconciliation, 2026-12-05 (0.2.28 to 0.2.29)

On 2026-12-05, [0.2.28 was released](https://github.com/Jellman86/optimisarr/releases/tag/v0.2.28)
on `main` and `dev` carried 15 unreleased changes in [`../CHANGELOG.md`](../CHANGELOG.md) ready
for release 0.2.29, with all `dev` CI workflows (`CI`, `Linux sidecar`, `CodeQL`, `Secret scan`)
passing:

- Verbatim MP4/M4V/MOV movie tags and embedded cover art preservation (#630, #598) and verbatim
  MP3 ID3v2/ID3v1 preservation during trim-only silence removal (#629, #595).
- `av1_vaapi` quality mapping via `-global_quality` on AV1's 0-255 scale (#628, #605), FFmpeg 9.1
  for VMAF measurement (#622), four-thread frame counting (#626), and the Unraid Linux sidecar
  template (#627, #617).
- Nine contributor PRs from Sonnyvitus (#631 to #639): Unraid `shfs` hard-link-then-unlink move
  fallback (#631), staged cross-filesystem replacement keeping the library path filled (#632),
  local settled SHA-256 proof carry across same-filesystem renames (#633), lightweight `GET
  /api/jobs` + `GET /api/jobs/{id}` with HTTP compression and live-refresh coalescing (#634),
  immediate null-muxer flush in decode health checks (#635), decode stall watchdog `frame=`
  progress, `-xerror` copied-audio DTS fallback and AVI first-packet A/V sync handling (#636),
  local software decode for uncommon codecs such as XviD/DivX (#637), server-authoritative
  software-decode fallback on worker GPU decode refusal (#638), and separate replacement/claim
  locking so worker claims do not time out behind automatic replacements (#639, closing #620).

**Active open PRs and issues on 2026-12-05:**

- Open contributor PR: [#603](https://github.com/Jellman86/optimisarr/pull/603) (Windows tray
  settings for work location and concurrency), reviewed on 2026-12-01 and carried over onto
  `SidecarConcurrency.Resolve`, `WindowsConcurrencyFile`, and live apply verification on `dev`.
- Open Dependabot PRs: `#539`, `#540`, and `#624` (.NET 11 major-version bumps; held while the
  project targets .NET 10).
- Open user-reported issues awaiting user feedback or follow-up: `#535` (updated with #629),
  `#507`, `#536`, `#454`, and `#458`; plus Unraid Community Apps status `#552` and maintainer
  tracking issues `#519`, `#491`, and `#397`.

Next recommended actions from `dev` on 2026-12-05 were to cut release 0.2.29 to `main` following
[`development/releasing.md`](development/releasing.md) and decide whether to carry over or wait
on `#603` (both since completed).

## Historical delivery reconciliation, 2026-10-28 (0.2.24 to 0.2.27)

[0.2.24 is released](https://github.com/Jellman86/optimisarr/releases/tag/v0.2.24).
Experimental quality-first AAC/Opus/MP3 and JPEG/WebP workflows run on the server
and compatible protocol-11 workers. Operators choose explicit targets; existing
libraries retain saved settings. Bounded searches, retained evidence and final
verification protect replacement. This is shipped functionality, not a draft
#415 or disabled-placement milestone.

The [release qualification record](https://github.com/Jellman86/optimisarr/releases/download/v0.2.24/Optimisarr-0.2.24-qualification.json)
records the exact tag and package hashes. Windows/NVIDIA, macOS/Apple Silicon and
Linux/Intel each passed eight isolated audio/photo cases: AAC, Opus, MP3, audio
rejection, JPEG, WebP, metadata retention and image rejection. The selected cases
exercise strict worker verification, original preservation and replacement/rollback.
Windows checked upgrade and sustained health preserved pairing; Mac distribution
signature, Gatekeeper and app/DMG stapling checks passed. Windows long-path audio
assessment is fixed. These generated-fixture and installed-package checks do not
certify every source, lifetime boundary, driver or full-length file.

Personal quality check polish and video close inspection shipped in 0.2.24.
The [#441 acceptance follow-up](reviews/2026-10-28-personal-quality-check-acceptance.md)
adds keyboard/focus and recovery fixes, automated accessibility checks, 200% text
and zoom-equivalent layouts, and refreshed screenshots in `dev`. Subsequent
`dev` changes add a retained-file frame-offset diagnostic (#459) and explain zero
Mac work capacity (#460); those are not part of 0.2.24. The reporter-specific
alignment and zero-capacity investigations remain separate from those fixes.

**[#332](https://github.com/Jellman86/optimisarr/issues/332) is closed, so the active feature
priority moves to exact-copy cleanup in [#397](https://github.com/Jellman86/optimisarr/issues/397).**
Opt-in per-soundtrack bitrate selection for local and compatible worker video encodes shipped in
0.2.25, including supported stereo-downmix references. The search runs on the server; the final
candidate still passes the configured soundtrack gate. The [closing parity
checkpoint](development/adaptive-audio-image-parity.md#closing-checkpoint-5-november-2026) records
what shipped and the limits that stay.

**Recorded exception, 19 November 2026:** a person may accept a failed video encode whose only
fault is a picture-quality (VMAF) score under the library's target (#519, from #507). This is the
one exception to "no original is replaced until every configured gate has passed", by operator
decision: the target is a preference, and the person looking at the file can judge a 94 against a
95. Its limits are fixed. It is per job and always manual, with no library setting and no bulk
action; the original is quarantined exactly as for Replace; the harmonic-mean and fifth-percentile
targets may be overridden, but the catastrophic VMAF floor may not, because it is the signature of a
corrupt decode; a score that could not be measured, any other failed check, audio and image scores,
super-resolution and save-to-another-folder libraries are all excluded; and the source and output
must still hash to the bytes that were measured. The job records `AcceptedBelowTargetAt` and keeps
its failed report. Lost or repeated frames surface only as a lower VMAF score, so a score above the
floor can still hide them; the guide says so rather than adding a separate gate.

**Recorded default, 27 November 2026:** AMD AMF joins Auto encoder selection, after NVIDIA NVENC
and before Intel QSV, although the project has no AMD hardware and has not run an AMF job itself. The
contributor validated `h264_amf` and `hevc_amf`, including 10-bit HEVC, on an AMD RX 6600 under
Windows. A machine is offered AMF only after its own real test encode with that encoder succeeds:
each sidecar encodes a few frames before advertising it, and the server needs `/dev/dri` and a
successful test encode, which fails without AMD's runtime, so Linux hosts using the shipped image
keep their current choice. Workers below protocol 16 are never given AMF commands. Every result
still passes the same verification gates, so the originals stay protected; the cost is that an
updated Windows AMD worker moves from software to AMF encoding by itself, and some jobs that passed
on the CPU may fail the size or VMAF gate and be retried or refused. Choosing **CPU only** in the
queue's encoder settings keeps the previous behaviour. Review this once someone runs a full job on
AMD hardware.

**Recorded default, 7 November 2026:** a new library keeps each file's container ("Same as source")
instead of following its preset's MP4. Changing `.mkv` to `.mp4` gives a file a new path. A real
Radarr 6.4.4 adopted the new file on its next rescan, but unmonitored the movie when its "Unmonitor
Deleted Movies" setting was on, and re-labelled a test file's quality from WEBDL-480p to SDTV, which
can prompt an upgrade search that undoes the saving. Keeping the container keeps the path for
Matroska and MP4 files, keeps the Matroska streams the profile copies, such as image subtitles and
attachments, and costs a little compatibility on players that cannot open Matroska. A profile that
re-encodes audio still re-encodes it. M4V and MOV become MP4, other containers become Matroska, and
an MP4 file still moves to Matroska when its image subtitles or copied audio need it, so those files
change path. Existing libraries are unchanged; MP4 remains a choice.

**Recorded default, 5 November 2026:** verified cross-filesystem replacement is allowed by default,
by operator decision for a home-lab application. Separate bind mounts are a normal Docker layout,
and refusing them would stop replacement on those installs without protecting anything: the copy is
proved identical by SHA-256 before the source is deleted, and the quarantined original and installed
file are hashed again afterwards. The cost is time and room for a temporary second copy. Turning the
setting off now refuses such replacements; before this release the check could not detect these mounts
and never fired, so existing saved values are migrated to on, which is what those installs were doing.

**The 21 October operator decision still applies:** crash and restart recovery is
the home-lab worker qualification bar. Power-loss durability is a recorded limit,
not a release gate. The unused durable .NET journal was archived in #434; do not
restart its OS adapters/bootstrap as an active #332 requirement. Windows/Linux
workers retain in-process resource admission and owned-scratch recovery. Mac anchored
accounting and its dated recovery evidence remain platform-specific; full
reboot/remount and every packaged lifetime boundary are not established.

The [sidecar handoff](development/sidecar-hardening-handoff.md) and dated hardware
records retain investigation history. Physical AMD VA-API and Linux ARM64 execution
remain unqualified. Windows installer signing remains deferred: unsigned preview
status is explicit and is not a release blocker. Real-source playback evidence and
bounded security work below continue alongside parity; neither permits weakening
verification or original-file safety.

## Security hardening priorities, reviewed 2026-10-21

These are independently assessed recommendations, not blanket acceptance of a review's
proposed fixes. Deliver bounded slices alongside the remaining #332 qualification.
Protocol-11 audio/image placement is already released; these recommendations do not
claim that the additional security work is complete.

1. **Library path safety: first slice in development.** Skip linked files and linked-directory
   descent, and refuse visible aliases in existing inventory before source reads, worker
   transfers, probes, work preparation and replacement/rollback recovery. Preserve blocked
   inventory and recovery evidence. The [path policy and limits](development/library-path-safety.md)
   define operator-owned roots and legacy inventory behavior. Acceptance includes real link
   fixtures, aged targets, cycles, saved paths, range requests, cached transfer hashes and
   original/candidate preservation. **Further work remains:** design and prove handle-pinned
   traversal and mutations against concurrent ancestor swaps on Linux, macOS and Windows,
   covering the full decode/verification/recovery lifecycle. Point-in-time checks alone do not
   establish race-resistant confinement. Hard links and operator-controlled mounts need an
   explicit policy, not a misleading claim of physical containment.
2. **Bound candidate ingestion: implemented on `dev`, not yet released (PR #718).** Every lease and
   upload generation has a server-owned cumulative byte budget covering both single-shot and
   resumable transfers, with a free-space reserve and a per-read idle timeout. Over-budget uploads
   fail the job and clean up its staging, while valid large and intentionally expanding outputs keep
   a generous finite ceiling. Concurrent job limits are not byte limits.
3. **Share provider-aware validation: implemented on `dev`, not yet released (PRs #723 and #725).** Activity
   watchers, notification targets and Sonarr/Radarr connections follow the same rules on Save and on
   import, with errors that name the entry and field, and backup compatibility tests. An imported
   entry keeps a stored token or key only at the address it was saved for. **Further work remains:**
   libraries and general settings still get fewer checks on import than on Save.
4. **Response and build hardening: implemented on `dev`, not yet released.** PR #717 added frame and
   content-type protections, an enforced and tested CSP for the server and the Linux sidecar page,
   and generic public readiness failures with the detail kept on protected diagnostics. PR #721
   pinned every external action and base image to an exact commit or digest. Tests cover reusable and
   local actions and Docker build stages, and Dependabot proposes the updates.
5. **Design authentication, sessions and worker dashboard access together.** Define secure
   bootstrap without an anonymous first-claimer, explicit consent to unauthenticated operation,
   upgrade/recovery behavior, protected expiring sessions and bounded admin-auth failure
   throttling. Preserve intentional private-LAN and authenticated-proxy deployments and valid
   worker heartbeat/transfer traffic. Give dashboards their own scoped access and pairing
   authority; never expose the server-issued worker credential to the browser. Test proxy/TLS,
   session expiry/revocation and reconnect/logging behavior before replacing SignalR token
   fallback. Container listeners must remain reachable through supported bridge/proxy networks;
   local-only publication is a host port-binding policy. Folder discovery must still let an
   operator add a library before any library exists; optional allowed storage roots are a
   separate policy.
6. **Design secret storage and portable exports with recovery.** Separate redacted sharing from
   encrypted full backups. Specify key custody outside stolen database/export material, rotation,
   missing-key behavior, migration and restore on another host. Acceptance: no silent loss of
   integrations, no plaintext secrets in redacted exports, and tested recovery with independent
   keys. Encrypting database columns does not secure a decrypted export.
7. **Make verification trust clear: documentation and attribution implemented on `dev`, not yet
   released.** [What you trust a worker with](setup/remote-workers.md#what-you-trust-a-worker-with)
   states what a compromised worker can and cannot do, and
   [safe replacement](operations/safe-replacement.md#who-checked-the-file-and-what-quarantine-is-for)
   explains why Quarantine is a recovery window and not proof. An audit of the video, audio,
   soundtrack and image paths found one gap: a report could say `verificationLocation: Server` while
   its VMAF scores came from a worker. `vmaf.measurementLocation` now records that. These fields are
   attribution, not attestation. **Further work remains:** no library policy makes the server
   measure a worker's VMAF or strict evidence again. That needs explicit acceptance criteria for
   which metrics are recomputed, and must preserve deliberate sidecar-only operation and the
   stricter native audio/image rules.

## Before every release: release regression check (added 2026-11-01)

CI already runs the container smoke tier and most focused regressions on every push and tag, but
its generated fixtures missed the real-media defects found in late October. Physical-worker
qualification runs exist (0.2.24 was qualified on Windows/NVIDIA, macOS/Apple Silicon and
Linux/Intel), but they are a hand-picked matrix run from source-built launchers, and no per-tag run
forces the fleet matrix, the packaged sidecars and the house corpus to pass together. Those defects came from properties of real
library files, each cited to the change that documents it:

- lossy AAC soundtrack sources whose sampled windows missed their length, `DURATION-eng`-only
  mkvmerge statistics, stale statistics copied into FFmpeg outputs and MP4 outputs that cannot keep
  a track title (#469);
- an FFmpeg-muxed MKV whose statistics mkvpropedit later rewrote, leaving only `DURATION-eng` (#470);
- near-full-scale sources whose lossy encodes decode above full scale (#471);
- surround and mono soundtracks refused instead of assessed through the library's downmix (#472);
- large subtitle-heavy sources whose per-claim timeline probe outlived the worker's request (#466);
- This build includes the #474 near-start Opus decoder pre-roll fix. Requalify checksum-pinned
  negative-start Opus clips against the current build and record their observed outcomes; the former
  first-window refusal is no longer an accepted product limitation. Missing track duration and
  unsupported picture/container offsets remain fail-closed limitations.

The release check closes that gap:

- **Generated fixtures stay the public baseline.** CI gains fixtures that need no private media: a
  lossy-AAC soundtrack source, a titled source written to MP4 (where the output cannot keep the
  title), a near-full-scale source whose encodes decode above full scale, an FFmpeg-muxed MKV whose
  tags emulate mkvpropedit statistics (the real tool is not in the image; real mkvpropedit files are
  covered by the house corpus), and a mono track through the downmix. Surround through the downmix
  is already in `--regression soundtrack-quality`.
- **A house corpus is an additional, local-only, read-only check.** Short clips copied from the
  operator's own library, each chosen for one property above, pinned by checksum with the reason it
  exists. Clips, manifest and full reports stay on that host and are never committed, attached or
  published; originals are only read. The policy lines in
  [`development/adaptive-audio-image-parity.md`](development/adaptive-audio-image-parity.md) and
  [`development/soundtrack-quality-validation.md`](development/soundtrack-quality-validation.md) are
  updated to say so.
- **One `release-check` command.** The release-check command tests the exact image and configured
  acceptance launchers, records package receipts, and uses operator-qualified packaged tool paths.
  It does not install the MSI or launch and qualify the distributed desktop apps; installed-package,
  signing and upgrade/recovery evidence remain separate requirements. It runs the smoke tier,
  applicable focused regressions and house corpus, requiring every named worker. Native-only cases
  without a native instance are blocked. Reports record the image digest, package hashes, worker
  protocol versions and tool revisions.
- **Only a redacted summary leaves the host:** opaque corpus IDs and the property under test, with no
  source paths, titles, hostnames or library names. [`development/releasing.md`](development/releasing.md)
  requires that summary for the exact tag; a missing or blocked summary blocks the release.
- The regression table in [`development/media-acceptance.md`](development/media-acceptance.md)
  will record each defect by property, never by title, beside the evidence that guards it.

## Up next (priority order, reconciled 2026-10-28)

1. **Phase 14 gold-standard hardening** — the next maturity pass is about making
   Optimisarr safer to expose, easier to automate, and easier to change without
   weakening the transcode → verify → replace pipeline. This phase is grounded in
   the project review at
   [`docs/reviews/2026-06-27-project-quality-and-gold-standard-review.md`](reviews/2026-06-27-project-quality-and-gold-standard-review.md)
   and its peer response. Most of the phase has shipped — admin-token auth (with
   end-to-end coverage), the self-describing CI-checked OpenAPI contract, the pipeline
   robustness pass, endpoint modularization, large-library paging, the diagnostics
   bundle, the maintained hardware validation matrix, and the roadmap/docs split are all done.
   **Real-host AMD VA-API validation** remains gated on access to suitable hardware.

   - **Adaptive language selector: done.** The sidebar language menu now measures the available
     viewport space and opens upward or downward as appropriate, with keyboard navigation and
     accessible listbox semantics retained in either direction.

   - **Per-library perceptual-quality (VMAF) gate with a quality slider: done.** VMAF can protect video
     re-encodes at selectable floors — each library offers Off, Space-saver
     (80/60), Balanced (85/70), High (90/75), Visually lossless (93/80), and Archival (96/90). It is
     enabled at Visually lossless for new video re-encode libraries, using representative clips to
     bound the cost; existing libraries keep their saved choice. Full-file, every-frame scoring can
     roughly double verification time. While off, the
     structural, duration, and size gates plus quarantine rollback still guard every replacement.
     Remux and non-video work skip the inapplicable extra decode, and existing saved choices remain
     unchanged. The long VMAF pass now reports real 0–100% progress in the queue (hero and rows), is
     named explicitly as the VMAF stage, and shows a live CPU-usage graph so the load is visible.
     Measurement is self-configuring: deterministic
     timebase/timestamp/range/pixel-format alignment, reference-size bicubic scaling, bounded
     threading, automatic HDTV/4K model selection, and like-for-like HDR→SDR reference tone-mapping.
     The report records the selected model and preparation. Unit tests own the exact production graph,
     while CI executes that graph at mismatched resolutions and separately proves the bundled 4K model
     and HDR-reference tone-map run inside the final image.

   - **Optional admin-token auth: done.** `OPTIMISARR_ADMIN_TOKEN`
     now gates the administrative API and SignalR hub with bearer-token authentication
     when set. The static SPA shell remains public so it can show a token prompt; useful
     API calls are blocked until the token is supplied. `/api/health`, `/api/ready`, and
     `/api/auth/status` stay open for health checks and discovery. Token comparison uses
     constant-time comparison over fixed-size token hashes, the UI stores the token
     locally and sends it on API, hub, and media-preview requests, and the deployment
     docs keep reverse-proxy authentication as the preferred public-access boundary.
     The full destructive/secret-bearing endpoint set — settings read/save/export/import,
     library create/delete/enqueue, job clear/cancel/retry/remove/replace, replacement
     rollback/approve, and the diagnostics bundle — is now covered by end-to-end tests
     that boot the real host with the token set and prove each is rejected with `401`
     without it, that the open endpoints stay reachable, and that a valid token passes.

   - **Generated, CI-checked OpenAPI contract: done.** The
     runtime OpenAPI 3.1 document is generated from the app into `docs/openapi.json`,
     and CI fails when the checked-in document drifts from the running API. The docs
     checker also verifies every path/method listed in `docs/api.md` exists in the
     generated spec. The document is now self-describing too: a titled/versioned/described
     info block, every operation grouped under an area tag (System, Settings, Libraries,
     Inventory, Queue, Replacements, Integrations, Realtime), and a documented `401` on
     every admin-token-protected operation (the three open endpoints correctly have none),
     produced by a single document transformer over a pure route→tag/protection mapping.

   - **Pipeline robustness pass: done.** The behaviour that carries product risk is now
     covered by adversarial tests, and every known live failure class is represented.
     `FfmpegCommandBuilder` stream/container permutations — attachments, data streams,
     cover art, image-based subtitles (the MP4→MKV fallback that avoids the `mov_text`
     trap), audio-only, still image, HDR tone-map, remux, and MP4/MKV — are tested.
     Replacement/reconcile state transitions are tested end to end: missing source,
     missing work output, destination occupied by a different file, concurrent replace
     callers (the job 3327 corruption), dry-run, rollback after a partial mid-move
     failure, rollback when the quarantined original is gone, and the cross-filesystem
     fallback. Candidate decisions are tested for already-optimised siblings and
     marker-tagged files, already-efficient sources, repeated failures (auto-exclude and
     optimisation history), path and HDR/resolution exclusions, and Sonarr/Radarr
     import-aware holds. The dispatcher also re-checks a queued job against the current
     rules immediately before it transcodes, so a job that became ineligible while sitting
     in a long backlog (e.g. an already-efficient source enqueued before the floor existed)
     is skipped — marked `Cancelled` with the reason — rather than wasting an encode the
     size-saving gate would only reject. The skip is a soft, reversible rule decision, not a
     blacklist entry, so the file becomes eligible again automatically if the profile changes.

   - **Cross-media pipeline standards audit: done.** The video, music, and still-image paths were
     rechecked against the repository's fail-closed replacement standard and the shipped FFmpeg
     capabilities. Music now preserves tags/artwork or refuses an unsafe container (including the
     shipped FFmpeg's demonstrated M4A attached-picture limitation), audio bitrate
     scales with retained channels, compatibility presets include compatible AAC, images guard
     animation/alpha/bit depth, expose only the shipped encoders (JPEG/WebP), and default to SSIM
     plus metadata verification, while video timing and
     encoded signal structure are evidence-checked. Probing, decode checks, and transcoding use one
     configured FFmpeg/ffprobe pair. Final-container CI now runs real representative music, JPEG,
     WebP, CFR/VFR video, frame-aligned preview VMAF, metadata, quality, stream-structure, and
     decode assertions.

   - **Endpoint modularization: done.** API routes are extracted into focused
     `src/Optimisarr.Api/Endpoints/*.cs` extension methods, including the later Setup and Calibration
     modules, leaving `Program.cs` as the composition root. The move and subsequent modules are
     protected by the generated OpenAPI document and full test suite; endpoints that need startup
     locals take them as parameters, and shared behaviours remain in endpoint helpers.

   - **Large-library API scalability.** `/api/jobs` and `/api/media` now have server-side
     filtering and pagination (`status`, `search`/`category`, date, `page`/`pageSize`, total in
     `X-Total-Count`), with a `(LibraryId, RelativePath)` index so a large inventory pages without a
     table sort. The Inventory page now drives its filter chips, counts, and pager from a combined
     `GET /api/inventory` (media paired with rule verdict, filtered/counted/paged server-side), so the
     browser fetches one page instead of every row and every candidate. The Queue table also pages
     100 rows at a time client-side so a large queue stays responsive, and the shared candidate table
     (the fleet-wide Candidates page and the per-library Candidates tab) now pages the same way, so a
     large library's candidate list renders one page at a time. Done.

   - **Diagnostics bundle and admin health details.** Shipped as `GET /api/diagnostics` (admin-only):
     version, environment, settings, per-library and integration summaries, dashboard stats, and the
     failure summary, assembled from non-secret data only (a single pure redaction step keeps provider
     tokens, API keys, and webhook URLs out; verified against real data). `/api/ready` stays small and
     orchestration-friendly. The bundle also carries tool (FFmpeg/ffprobe) and hardware-encoder
     capability and the most recent captured ffmpeg logs, so it is self-contained for a support
     ticket. Done.

   - **Hardware validation matrix: maintained; AMD evidence pending.** The public
     [matrix](setup/hardware-validation-matrix.md) records CPU, NVIDIA NVENC, Intel QSV, VA-API,
     hardware decode, VMAF, and GPU metrics by platform, with date, evidence, known limits, and a
     repeatable evidence checklist. It distinguishes "implemented and unit-tested" from "validated
     on real hardware." AMD VA-API remains the important open validation target.

   - **Roadmap/docs split: done.** The dense recently-shipped log, current status, and per-phase
     implementation detail moved to [`engineering/history.md`](engineering/history.md), so this
     roadmap answers "what is next?" while the engineering notes answer "what exactly changed and
     why?".

   - **Edge-case hardening (from upstream research).** A pass grounded in real failure modes that
     Tdarr/Unmanic/HandBrake and ffmpeg users hit, prioritised by product risk. In order:

     1. **Dolby Vision — the one safety gap: done.** The probe now flags DV distinctly (DOVI side-data
        or a `dvhe`/`dvh1`/`dav1` codec tag) and the candidate evaluator skips DV sources regardless of
        the HDR setting unless a per-library **Optimise Dolby Vision** opt-in is enabled (off by
        default, settable in the library form, preserved across config backup). This closes the gap
        where a DV Profile 5 source could be re-encoded to green/pink and still pass verification with
        VMAF off. Migration `AddDolbyVisionHandling`. (HandBrake #5597, FFmpeg HDR/DoVi notes.)
     2. **VFR → A/V-sync drift: done, corrected by audit.** The first job-3334 workaround forced every
        MP4 re-encode to CFR, which FFmpeg implements by duplicating/dropping frames. The final policy
        persists positive VFR evidence from nominal and average probe rates, applies `-fps_mode vfr`
        with the demuxer encoder timebase only to identified VFR re-encodes, and leaves CFR/unknown
        sources and all remuxes unmodified. Relative A/V-sync, timestamps, duration, and tail checks
        remain the replacement backstops. Migration `TrackVariableFrameRate`. (FFmpeg documentation.)
     3. **MP4 + MP4-incompatible audio copied → mux failure: done.** The resolver now falls back
        MP4→MKV when a source carries audio MP4 cannot mux (Dolby TrueHD, Blu-ray/DVD LPCM) and that
        audio is being copied rather than re-encoded to a compatible codec — the same pattern already
        used for image-based subtitles. (Unmanic #454.)
     4. **Robustness polish: partly done.** Done: every video job regenerates presentation timestamps
        (`-fflags +genpts`) so a source with missing/non-monotonic DTS muxes cleanly; and a hardware
        encode now drops data streams (timecode/GPMF) even for a Matroska output (Tdarr's `-dn` fix
        generalised). Deferred as speculative without hardware to reproduce against: a classified
        NVENC session-limit error (low risk — concurrency defaults to 1), and a single transient-retry
        of the encode on known-transient NVENC/QSV errors. (Tdarr #613/#729, IPCamTalk.)

   - **Open: does the whole-file measurement mis-seat its reference on an irregular source?**
     The per-title search was found on 2026-09-15 to be scoring every candidate against frames the
     encoder never saw, because its reference had `fps` applied before the window was cut: on a
     source whose frame timestamps are not perfectly regular, that filter duplicates frames and so
     moves which frames the window then holds. Measured on a real episode, a sample scored a
     harmonic mean of 6.45 where its true score was 95.52, and every search fell back to the
     library's own quality as a result. Fixed for samples by cutting the window first.

     The same ordering remains in the whole-file measurement that gates every replacement, and the
     same reasoning suggests it could mis-seat the reference there too — a full candidate is a
     regular stream while the source it is judged against may not be. It was deliberately left
     alone: it demonstrably works on real jobs (job 5915 scored 91.5 on the evidence that replaced
     it), and that ordering was chosen against a real half-frame rounding tie which the comments in
     `QualityScoreCommandBuilder` describe in detail. Needs its own investigation with the same
     method — encode a candidate, cut a lossless reference identically, and compare the graph's own
     reference branch against it — rather than a speculative change to the path that guards every
     replacement.

   - **Sampled-VMAF frame alignment: measured, not derived (2026-09-15).** Whole seasons were
     failing the quality gate with harmonic means in single figures while the encodes themselves
     were sound. Two causes, both now fixed and both recorded in full at
     [`docs/engineering/hardware-validation/2026-09-15-sampled-vmaf-frame-alignment.md`](engineering/hardware-validation/2026-09-15-sampled-vmaf-frame-alignment.md).

     FFmpeg's default frame-rate handling was dropping frames on sources ffprobe calls constant —
     about fifty an episode on a VC-1 WEBRip — which both damaged the library and made every
     windowed comparison meaningless, because frame N of the candidate stopped being frame N of the
     source. `-fps_mode passthrough` on any re-encode with no frame-rate cap now keeps them.

     Underneath that, the `distortedShift` correction was derived from the containers' headers as
     the video stream's start less the container's. Those two are equal in every real container, so
     it computed as zero for every file either sidecar had ever measured and **never once fired**.
     It could not have worked either way: two episodes of the same show, identical in every header
     field, need opposite corrections because different numbers of frames went missing in their
     encodes. All three machines now try the candidate a frame either way against a two-second
     window and keep whichever matched — the same probe and offsets on the server and both
     sidecars, so a worker and the control plane cannot disagree about the same pair of files.

     **Still open:** passthrough reduces frame loss without eliminating it — one frame lost in one
     fixture, six in another. The measurement is now honest about a candidate that lost frames; it
     does not stop them being lost.

   - **Closed: a path inside a filter description is not a path.** FFmpeg unescapes a filter
     description twice on the way in, once by the filtergraph parser and again by the filter's own
     option parser, so a bare colon ends the option and a bare backslash is eaten as an escape.
     The Windows sidecar failed every quality search on this until 2026-09-15, when it began writing
     forward slashes and escaping the colon with *two* backslashes.

     That rule still broke on an apostrophe, a comma, a semicolon, a square bracket or a POSIX
     backslash, and the Mac substituted its path raw. Since 2026-12-31 the server, Windows and Linux
     share `FfmpegFilterOptionPath` and the Mac has a matching `FilterPath`. Tests run both against a
     real FFmpeg and libvmaf when one is available, with every one of those characters in the path.

     The reference and distorted paths are `-i` arguments, not filter options, and must **not** be
     escaped — doing so would name files that do not exist.

2. **Gold-standard first-run setup wizard: complete** — turn a new, empty installation into safe,
   understandable libraries without hiding Docker-level mistakes or weakening Optimisarr's
   fail-closed defaults. This is the next independently actionable product item while the hardware
   validation matrix remains gated on access to non-Intel GPUs.

   - **Trigger, resume, and ownership: done.** A versioned `SetupState` now distinguishes
     a genuinely new database from an upgrade, persists each completed step, resumes after refresh or
     restart, accepts duplicate progress writes idempotently, and permits completion only from final
     review. Upgraded installations are marked complete and never forced into onboarding. Back retains
     applied choices, and **Settings → System → First-run setup** offers **Run setup again** without
     deleting configuration.
     Connections remain explicitly skipped on the final review and can be added later, so an optional
     provider can never block first use.
   - **Five stable, task-oriented steps: done, reshaped in the UI redesign (#519).** One heading
     and primary action drive: (1) this machine: readiness in plain sentences, with the tested
     encoder pre-selected; (2) your library: name, kind, folder and one preset, summarised from the
     values about to be saved, and read as soon as it is saved; (3) your other apps: Sonarr, Radarr
     and media servers, optional and skippable; (4) your files: replace after you press Replace or
     save elsewhere, how long originals are kept, and the dry-run lock; (5) try one file: suggested
     files that open a read-only plan, and a list of what was set up with a Change per line. The
     earlier shape was welcome, readiness, libraries, safety, review; the bullets below describe that
     first version where they mention the embedded rules editor, the VMAF and schedule
     recommendations, the representative preview and the review receipt, all of which the redesign
     removed. Setup now reads a library when it is saved, which scans but changes nothing, and the
     server refuses to finish while FFmpeg or ffprobe is missing. A
     stable step indicator shows “step N of 5”, current/completed/pending text, `aria-current`, and
     separate Back/Continue controls—the [USWDS step-indicator guidance](https://designsystem.digital.gov/components/step-indicator/)
     recommends this pattern for linear processes with three or more high-level sections.
   - **Prove the environment instead of merely collecting fields: shipped.** The readiness
     step runs the existing tool/capability checks and non-destructive probes for `/config`, `/work`,
     `/trash`, and the chosen media root: existence, effective read/write permissions, available
     space, and whether media, work, and quarantine remain below one container mount boundary for
     atomic replacement. It detects
     encoder support with the same real test encode used by Tools. Database connectivity,
     required/optional tools, detected hardware encoders, and effective read/write access for config,
     work, quarantine, and every configured library root are visible and gate progress. Each row now
     carries free/total capacity plus filesystem, mount, type, and boundary evidence; configured
     libraries state whether work and quarantine moves are atomic. Missing, unreadable, unwritable,
     and low-space states produce exact local, Compose, Unraid, and TrueNAS recovery steps. A
     loading/announced **Test again** action (first shipped as **Re-test system**) reruns the real probes and clears resolved advice.
     The container never pretends it can create a host bind mount or change host permissions. Docker
     documents that mounts must be explicitly granted to a service and recommends
     [secrets rather than environment variables for sensitive values](https://docs.docker.com/compose/how-tos/environment-variables/set-environment-variables/).
   - **Safe recommendations, not silent automation: done.** Start in dry-run
     mode, one concurrent job, auto-replace off, conservative free-space/quarantine settings, and no
     auto-enqueue until the user reviews them. Explain encoder-specific quality, preview one
     representative candidate when possible, and show the estimated effect before saving. The wizard
     may recommend hardware decode, a VMAF tier, and a schedule from detected capabilities, but every
     recommendation remains visible and reversible. It never scans, enqueues, transcodes, replaces,
     or deletes an original until the
     user confirms the review screen. The flow visibly applies dry-run/concurrency, creates
     every new library with auto-enqueue and auto-replace off; video re-encode libraries use the
     adaptive VMAF-first default selected in the full embedded rules editor. The wizard starts no work.
     Proved HEVC hardware support now drives a visible,
     reversible encoder/hardware-decode recommendation; the explicitly applied CPU recommendation
     selects Fixed with VMAF off, while a proved NVIDIA CUDA-VMAF path may recommend Adaptive with
     Balanced. The overnight window remains opt-in and never turns
     auto-enqueue on. A representative probed candidate can launch the established disposable preview;
     an honest empty state explains why a fresh, unscanned library has nothing to preview yet.
   - **Review before commitment: done.** The final form groups security, storage, library, encoder,
     quality, scheduling, integration, and replacement choices; each section has an accessible Change action
     that returns directly to that step with values pre-populated. GOV.UK's
     [check-answers pattern](https://design-system.service.gov.uk/patterns/check-answers/) uses this
     review to raise confidence and reduce submission errors. Applying the plan uses one validated
     database transaction, rolls back on failure, is idempotent after a lost response, returns a clear
     no-work-started receipt, and links directly to candidate review rather than starting destructive work.
   - **Accessible recovery: done.** Validate when Continue is pressed, preserve all
     user input, place a concise error summary at the top, move focus to it, and associate inline
     errors with their fields. W3C requires logical
     [keyboard focus order](https://www.w3.org/WAI/WCAG22/Understanding/focus-order.html) and recommends
     concise, actionable [form notifications](https://www.w3.org/WAI/tutorials/forms/notifications/);
     WCAG 2.2 also adds minimum target size, unobscured focus, redundant-entry, and accessible-
     authentication criteria. Status from readiness tests uses a polite live region without stealing
     focus, and progress never relies on colour alone.
   - **Gold-standard acceptance matrix: automated core shipped.** API/domain tests cover state transitions,
     ordered/idempotent progress, upgrade bypass, rejected and duplicate final apply, settings persistence,
     recommendation policy, and the no-source-mutation invariant. Browser tests cover
     Back/Continue/Change/Skip/Re-test and final apply across light/dark mode,
     all nine locales, keyboard and role/name semantics, reduced motion, the 320px WCAG 400%-reflow
     equivalent, 390px mobile width, and landscape. Readiness/policy tests cover missing, unreadable,
     unwritable and low-space paths, absent VMAF, and unproved GPU encoders; authentication tests cover
     every setup mutation. Optional integrations are not contacted during setup by design. The final
     apply transaction explicitly rolls back on an exception, and applying setup leaves a sentinel
     source file byte-for-byte unchanged while preview work remains disposable under `/work`.

3. **Phase 13 release hardening: done.** Dry-run mode, config-and-secrets backups, migration
   smoke coverage, synthetic-media integration coverage, GHCR publishing, README quickstart
  hardening, troubleshooting, and security notes are all shipped, and the exit criterion is met:
  a careful user can run Optimisarr against a real library with dry-run, verification, quarantine,
  and rollback available. Every deliverable in
  [`engineering/history.md`](engineering/history.md#phase-13-release-hardening) is marked done.

   Two deliverables are deliberately narrower than their one-line names suggest, and those bounds
   are the intended scope rather than outstanding work: config backup covers portable
   config-and-secrets snapshots, leaving raw SQLite state backup external and operator-owned; and
   migration testing covers empty-database smoke. Backups intentionally omit media, jobs,
   replacements, quarantine, and rollback history. CI stays on standard GitHub-hosted public-repo
   runners and avoids paid external services.

4. **First-class diagnostics & observability API: done.** "Why did this fail?" is answerable
   from the API alone, without SSH-ing the host or reading container logs. Failed-job detail was
   already reachable when this entry opened (`GET /api/jobs` carries `ErrorMessage`,
   `FfmpegArguments`, and the verification report per job), but it was unfiltered, unaggregated,
   and lossy. Every bullet below has since shipped. Scope:
   - **Status-filtered job queries: done.** `GET /api/jobs?status=Failed` narrows server-side so
     callers don't fetch every row and filter client-side.
   - **Failure aggregation endpoint: done.** `GET /api/jobs/failures` groups failures by classified
     reason (size-saving gate, container incompatibility, image-based subtitles, replacement
     collision, source/output missing, verification, other) with counts and recent sample jobs,
     largest first. Backed by a pure, shared `FailureClassifier` so the buckets drive both the API
     and (later) the UI.
   - **Process-log capture: done.** A failed ffmpeg run keeps its substantive stderr (stream mapping,
     warnings, the ending error; progress frames filtered, long logs head/tail-elided) on the job,
     served at `GET /api/jobs/{id}/log` as plain text. The rich stderr that explains a failure is no
     longer container-log-only. Stored only on ffmpeg failure to keep the DB lean (verification
     failures are explained by their report). Migration `AddJobProcessLog`.
   - **Structured failure category on `Job`: done.** The classified reason is written to a
     `FailureCategory` column the moment a job fails, so the summary groups in the database and the
     class survives an edited message (older rows fall back to on-read classification). Surfaced per
     job on `GET /api/jobs` too. Migration `AddJobFailureCategory`.
   - **Failures UI: done.** A Failures tab on the Queue page groups failed jobs by reason (count,
     description, recent samples) with an inline "View log" drill-in to the captured ffmpeg log —
     deliberately a Queue tab, not a sidebar entry, to keep job views together and the sidebar lean.
   - **Filters and pagination: done.** `GET /api/jobs` takes `libraryId`, `category`, `since`/`until`,
     and `page`/`pageSize` (total returned in the `X-Total-Count` header; body unchanged); the failure
     summary takes a `libraryId`. SQL-translatable filters run in the database, the date filter and
     ordering in memory (SQLite can't order/compare a `DateTimeOffset`). This completes the item.
   The classification then feeds back into the dashboards and reports rather than the eligibility
   logic, which now handles the "skip before we waste an encode" cases directly — see the
   *already-optimised sibling skip* and *already-efficient source skip* notes below.

5. **Full translation parity with YA-WAMF: done.** The Optimisarr UI and
   user-facing API/status strings, then provide complete translations for the same language
   set currently carried by YA-WAMF: English, German, Spanish, French, Italian, Japanese,
   Portuguese, Russian, and Chinese (`en`, `de`, `es`, `fr`, `it`, `ja`, `pt`, `ru`, `zh`).

   - **Foundation and completeness gate: done.** A typed locale system under `web/src/lib/i18n/`
     with English as the source of truth (`type Messages = typeof en`) and every other locale typed
     against it, so a missing or misspelled key fails `npm run check` — translation completeness is a
     compile-time CI gate, not something that can silently rot. A Svelte 5 runes store exposes the
     active locale's messages with a `t()` interpolation helper and a `plural()` helper; the choice
     is persisted to `localStorage` and falls back to the browser language, then English. A language
     selector lives in the sidebar footer.
   - **Every page migrated: done.** The app shell and navigation, plus Dashboard, Schedule,
     Quarantine, Inventory, Queue, Settings, and Libraries — including confirm dialogs, InfoTip help
     text, preset/profile/HDR label maps, empty states, and count-aware/pluralised strings. **German**
     ships complete across all of it as the first translated locale.
   - **Shared components: done.** `MediaCompare`, `FolderPicker`, `BottomSheet`,
     `FailuresPanel`, `ToolsPanel`, and `CandidateTable` now use the typed locale contract.
     `VerificationChecks` owns no prose (its names/details come from the backend), and
     `PreviewCompare` now translates its progress, errors, safety copy, comparison labels, stats,
     and verification summary too.
   - **Backend-originated UI messages and language parity: done.** JSON endpoint failures now
     carry stable machine-readable codes plus an English compatibility fallback; the web client
     resolves those codes through the same typed locale contract. This covers settings and query
     validation, filesystem/library/media/job errors, exclusions, replacements, and integrations.
     Persisted job failure categories likewise drive translated queue and diagnostics summaries,
     while raw encoder/backend output remains available only as explicitly labelled technical
     detail. **German, Spanish, French, Italian, Japanese, Portuguese, Russian, and Simplified
     Chinese are complete** across the same 832-message typed contract. CI audits interpolation
     placeholders across all eight translations so tokens such as `{count}` and `{path}` cannot be
     dropped silently. Locale modules remain lazy-loaded, keeping every translation out of the
     initial application chunk until selected. Native-speaker refinements remain welcome through
     normal issue reports, but no language is navigation-only or structurally incomplete.

6. **Packaging, app-store templates, and discovery** — make Optimisarr easy to find and
   install where Docker media-stack users already look. Keep the Docker contract stable and
   make every template expose the same core surface: image tag, web port, admin token,
   `/config`, work/output, quarantine, media-library paths, health check, optional hardware
   acceleration, update-channel guidance, and a smoke-test checklist.

   - **Unraid Community Applications template and discovery listing: shipped.**
     `unraid/optimisarr.xml` (volume mappings for config, media, work, and quarantine, the `8787`
     port, optional `OPTIMISARR_ADMIN_TOKEN`, PUID/PGID/UMASK, and an optional `/dev/dri` device),
     a repository-root `ca_profile.xml`, and `docs/setup/unraid.md` are shipped. The
     [Community Apps listing](https://ca.unraid.net/apps/optimisarr-0y5bjeh0aktq6l) is live. Keep the
     template, profile, icon and screenshot links on the default branch in sync at each release;
     `scripts/check_unraid_metadata.py` validates the local container/asset contract.

   - **TrueNAS custom-app docs, then catalog submission.** First document the low-friction
     TrueNAS Custom App path so users can deploy the existing container before catalog
     acceptance. Then submit a community-train app to `truenas/apps` with the expected
     Docker Compose catalog files: `app.yaml`, `ix_values.yaml`, `questions.yaml`, a Jinja2
     `templates/docker-compose.yaml`, `README.md`, and `templates/test_values/basic-values.yaml`.
     The TrueNAS wizard should expose the web port, private admin token, storage mappings,
     optional GPU/device settings, CPU/memory limits, a portal link, and a health check against
     `/api/ready` or `/api/health`. Validate with the TrueNAS apps CI render/deploy workflow
     before opening the PR, and open a draft PR early to catch catalog-review issues.

   - **Container registry discoverability.** Continue publishing GHCR images and add Docker Hub
     publishing once release tags are stable, with matching descriptions, labels, README text,
     supported architectures, and examples. Keep image names, environment variables, health
     checks, and permissions in sync across docs and templates.

   - **Additional self-hosting templates.** Add a Portainer app-template/stack example and
     evaluate CasaOS/ZimaOS packaging after the Unraid and TrueNAS paths settle. Consider YunoHost
     only if the install and upgrade model can be made appliance-like enough to avoid fragile
     maintenance.

   - **Project directories and community launch points.** Submit or announce Optimisarr in the
     places media-stack and self-hosting users already discover tools: Awesome Selfhosted,
     selfh.st/apps, AlternativeTo, the Unraid and TrueNAS forums, and relevant communities such
     as r/selfhosted, r/unRAID, r/truenas, r/radarr, and r/sonarr. Prioritise a short, honest
     positioning statement, screenshots, quickstart links, and clear safety guarantees over
     generic promotion.

7. **Blind quality calibration ("placebo panel"): video, audio, and image slices done** — help a user choose
   the most space-efficient quality that they cannot reliably distinguish from their own source,
   without revealing the setting or estimated saving early. The design is informed by the source,
   observer, presentation, repetition, and paired-comparison principles in
   [ITU-R BT.500](https://www.itu.int/rec/R-REC-BT.500-15-202305-I/en) and
   [ITU-T P.910](https://www.itu.int/rec/T-REC-P.910-202310-I/en); it is a personal calibration aid,
   not a standards-conformant laboratory study or a claim of perceptual equivalence.

   - **Shipped for SDR video.** A saved video library can use one chosen, probed source. Optimisarr
     prepares 12-second early, middle, and late clips for the four complete library-slider presets,
     presents the original as a fixed reference beside four shuffled anonymous candidates, and
     asks the user to classify each candidate once as Indistinguishable, Acceptable, or Visibly worse. The most
     compressed acceptable candidate is recommended; if none is acceptable, the current setting is kept.
   - **Bias and interaction controls are shipped.** The setting, encoder and saving remain hidden
     until every candidate classification is complete. The original is marked so every judgement has
     a stable baseline; candidate quality labels remain blind. The reference and lettered candidates share
     one large viewport and relative playback position, support mouse, keyboard, and touch controls,
     and native playback fails closed if any sample cannot be decoded. Video supports browser
     fullscreen for close inspection. Applying
     the recommendation is a separate, explicit action and is refused if the library's relevant
     settings changed during the session.
   - **Long-GOP reference alignment is shipped.** Video candidates retain each preset's complete
     output contract while their original-side references remain a bit-for-bit stream
     copy, including the preceding keyframe packets required to decode a mid-file scene; Optimisarr
     records that hidden pre-roll, verifies the intended 12-second window, and starts playback at
     the matching frame. References live for the session and are removed with its other disposable
     work. A shared accessible 0–12-second control hides raw container duration from the observer.
     This prevents false Duration/Tail failures without weakening either gate, revealing the
     original, or introducing a second-generation reference encode.
   - **HDR video is shipped with a fail-closed presentation contract.** Non-Dolby-Vision HDR is
     offered only when the library preserves HDR, the browser reports an HDR-capable display path,
     and the user confirms the intended display is presenting HDR. This follows the signal and
     viewing-condition principles in [ITU-R BT.2100](https://www.itu.int/rec/R-REC-BT.2100) and uses
     the W3C `video-dynamic-range`/`dynamic-range` capability signal. It does not silently tone-map
     or claim a laboratory-grade HDR result. Dolby Vision remains excluded because its RPU dynamic
     metadata cannot safely survive Optimisarr's current re-encode path.
   - **Level-matched audio is shipped.** Music and mixed libraries can test Opus, AAC, or MP3
     bitrate ladders using three repeatable 15-second excerpts. Each original-side excerpt is a
     lossless FLAC derivative; the full lineup is measured with EBU R128 integrated loudness and
     every version is attenuated to the quietest one in the browser, preserving files and avoiding
     clipping. Instant reference/A–E switching keeps relative playback position. This follows the
     hidden-reference and controlled-listening principles in
     [ITU-R BS.1116](https://www.itu.int/rec/R-REC-BS.1116-3-201502-I/en) and the measurement method
     in [EBU Tech 3341](https://tech.ebu.ch/publications/tech3341).
   - **Synchronized image comparison is shipped.** Photo and mixed libraries can test five output
     quality levels against a lossless PNG derivative in one shared viewport. Reference/A–E switching keeps
     zoom and pan identical, all streams preload and fail closed, and animated images are excluded.
     This follows the observer-controlled comparison principles in
     [ISO 20462-1](https://www.iso.org/standard/38330.html) without claiming laboratory compliance.
   - **Cheap and safe by construction is shipped.** Candidates are disposable jobs isolated under
     `/work/calibration`; they bypass normal candidate scheduling but still receive structural
     verification. Video candidates use each preset's concrete quality and one measure-only VMAF
     pass per completed scene rather than recursively running the library's adaptive per-title
     search inside every comparison clip. They cannot replace, move, or delete a source and are
     hidden from the normal queue. Every saved Film, TV, Music, Photo, and mixed library exposes the
     compatible personal check from its own configuration page. Leaving the full-page lab or
     restarting Optimisarr removes the session's database rows and scratch files. The original is
     only read.
   - **Next research and implementation.** Select representative sources using spatial/temporal
     complexity rather than file size alone and support a small multi-source result; correlate the
     revealed choice with sampled VMAF without turning the metric into a hint. Extend toward a
     multi-source result only after each media kind remains separately validated rather than
     stretching one perception method across unlike tasks.

8. **VMAF performance on modest hardware: done.** VMAF is the slow part of verification, and on a
   low-power host (e.g. an Intel N100) a full-file measurement is effectively unusable. Representative
   clip scoring made the adaptive VMAF-first path practical as the default for new video re-encode libraries.

   - **The honest hardware picture: done.** The only GPU acceleration for the VMAF computation itself is
     **VMAF-CUDA** (`libvmaf_cuda`, part of VMAF 3.0 / FFmpeg 6.1) — **NVIDIA only**. There is no
     Intel (QSV/VAAPI), AMD, Vulkan, OpenCL, or NPU/OpenVINO backend for the VMAF feature
     extractors; Intel/AMD silicon can hardware-accelerate decode and scaling but not the scoring.
     Document this plainly so users don't expect QSV/VAAPI/NPU VMAF that does not exist.
   - **Legacy CUDA VMAF: implemented; complete v1 CUDA deferred.** Detect the filter and switch to NVDEC
     decode + `scale_cuda` + `libvmaf_cuda` (CUDA frames end to end), falling back to the CPU path
     otherwise. The earlier ~4.4× result applies to the legacy model, not v1. Complete v1 lacks required upstream CUDA feature extractors and uses CPU scoring. `libvmaf_cuda` itself does not mandate `--enable-nonfree`; CUDA NVCC/SDK/NPP build routes do. An accelerated redistributable v1 artifact still requires a feature/parity/license audit. See the [practical plan](development/vmaf-v1-and-nvidia-plan.md).
   - **CPU-side wins for everyone else (the N100 case): done.** In impact order: score a short
     representative **clip** instead of the whole file (reuse the preview-clip mechanism — the
     biggest single win); optionally **hardware-decode the two inputs** with QSV/VAAPI to offload
     decode while VMAF stays on the CPU; expose an `n_subsample` setting (less scoring work by measuring every
     Nth frame, with the caveat that it can step over a bad frame the catastrophic floor exists to
     catch). The incidental PSNR/SSIM video measurements were dropped when only the VMAF gate decision
     is needed. All accelerated paths fall back to software, HDR stays on its established
     software colour pipeline, and `n_threads` remains bounded to the core count.

9. **Windows, macOS and Linux sidecars for distributed transcoding: available by default.**

   **Default decision, 2026-10-01:** following the tested application-review mitigations,
   the operator requested that workers be available without a preview opt-in. Fresh installations
   enable workers with strict sidecar verification; upgrades preserve saved enabled/disabled
   choices and materialise the old disabled choice where a historical key is absent. The existing
   `OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS=false` override remains a deployment-level disable.
   Availability never pairs a machine, changes library placement, enables automatic replacement
   or relaxes a quality gate. Physical Windows NVENC, Mac VideoToolbox and Linux/container
   acceptance, credential/lease cancellation tests and rollback/identity hardening are documented
   in the [tested mitigation review](reviews/2026-10-01-review-mitigations.md). This default does
   not imply that every GPU/format is certified or that unsigned Windows packages are signed.

   **Current status, 2026-09-17:** both platforms run the Compact Monitor UI, worker-side adaptive
   quality search and VMAF, and protocol-2 full verification without server media-tool
   fallback. Windows has an MSI-installed service/tray client with tested same-version preview
   upgrades; Mac has an anchored native popover and packaged media tools. Both use the Pulse
   application icon. Real hardware and container acceptance results are recorded under
   [hardware validation](setup/hardware-validation-matrix.md), including deliberate rejection and
   rollback checks. Windows packages remain unsigned development previews; distribution/signing
   and any release-specific acceptance requirements must be checked against the platform guides.
   The detailed dated milestones below explain how the feature developed; they are not a list
   of capabilities still missing. For current installation and settings, use the
   [remote worker guide](setup/remote-workers.md).

   Keep one Optimisarr container as the control plane and safety authority, while trusted desktop sidecars
   contribute otherwise-idle CPU/GPU capacity. A sidecar may receive a read-only source, transcode
   it, run the assigned VMAF policy, and return the candidate plus evidence; it can never replace,
   quarantine, move, or delete an original. One container remains a complete installation without
   any sidecar. The saved `workers.remoteEnabled` switch still refuses pairing and check-ins when
   disabled. Turning it off is non-destructive: paired records survive so operators can inspect
   and revoke them, and re-enabling restores them without a re-pair.

   - **Versioned worker protocol and explicit ownership: started.** Define a platform-neutral
     contract before either app: registration, capability discovery, heartbeats, leases, progress,
     cancellation, source/output hashes, the fully resolved encode and verification policy,
     structured FFmpeg evidence, and result acknowledgement. The main app owns job state,
     scheduling, rules, and every destructive transition. Protocol versions and worker capabilities
     must be negotiated so an upgrade cannot silently schedule a job onto an incompatible sidecar.
     **Landed so far:** version negotiation and capability matching as pure `Optimisarr.Core.Workers`
     logic — the control plane owns the contract and a newer sidecar falls back to what this build
     speaks, non-overlapping ranges are refused with a reason, and an assignment is offered only
     when the encoder, hardware decoder, VMAF mode, scratch space, and concurrency all clear, with
     every unmet requirement named. Registration, heartbeats, leases, progress, cancellation,
     hashes, the resolved-policy payload, evidence, and acknowledgement are now wired through the
     HTTP API, persistence, queue, and macOS sidecar work loop.
   - **Secure pairing and revocation: started.** Register a sidecar through a short-lived,
     single-use code displayed by the main app, then issue it a unique revocable credential. Bind
     every assignment and result to the registered worker and job lease; redact credentials from
     diagnostics and logs. Document TLS expectations, certificate trust, credential rotation, and
     the difference between a private LAN and an authenticated secure connection rather than
     treating LAN access as authentication.
     **Landed so far:** the pairing PIN and credential primitives as pure
     `Optimisarr.Core.Workers` logic. The operator reads an eight-digit PIN from Optimisarr and
     types it into the sidecar with this server's URL; the PIN lives five minutes, redeems once,
     and is destroyed after five wrong guesses rather than throttled, so a typed-length code stays
     safe on its attempt budget rather than its length. Credentials are stored only as SHA-256
     fingerprints and compared in constant time, which makes revocation total — discarding the
     fingerprint ends the worker's access. A sidecar can now actually pair: `POST
     /api/workers/pair` redeems a PIN, negotiates the protocol, records the worker, and returns its
     credential once, with issue/read/withdraw, list, and revoke routes alongside it and a `Workers`
     table behind migration `AddWorkers`. That pair route is the single worker endpoint outside the
     admin token, because a pairing sidecar holds only the PIN — it is inert unless an operator has
     just issued a code, and yields nothing without the correct one. The active PIN is held in
     memory and never persisted, so it stays out of the database and its backups. Settings has a
     Workers tab that issues a PIN, shows it grouped alongside the server address with a live
     countdown and remaining attempts, lists paired workers, and revokes them — a tab rather than a
     sidebar entry, following the same reasoning that kept Tools and Failures out of the sidebar.
     A paired worker now authenticates: `POST /api/workers/heartbeat` resolves the sidecar from its
     bearer credential, stamps the last-seen time from the control plane's own clock, and records
     the volatile numbers it reports (free scratch, current concurrency). A revoked worker fails
     there because its stored fingerprint is gone, so revocation needs no separate check and cannot
     be forgotten at a call site. Reachability uses one rule shared by the API and UI — a 30-second
     interval against a 2-minute threshold, deliberately different so one dropped beat cannot flap
     the status — and the Workers tab shows Online, Offline, Drained, or Revoked.
     Assignments, source access, evidence, and results are now bound to the credential and lease.
     **Still to build:** credential rotation and the TLS/LAN guidance.
   - **Efficient, integrity-checked media delivery: started.** Support resumable, bounded, checksummed
     streaming when the sidecar cannot see the library. Also offer an explicit shared-storage path
     mapping for SMB/NFS-mounted media so multi-gigabyte sources need not cross the network twice.
     Shared sources remain read-only; sidecar scratch stays isolated. The main app verifies source
     identity before dispatch and rejects an output, report, or resumed transfer whose hashes,
     lease, size, or policy no longer match.
     **Landed so far:** `GET /api/workers/leases/{leaseId}/source` streams an assigned original with
     `Range` support so a dropped transfer resumes, and returns the source SHA-256 so the worker can
     verify what it received. The route takes no path, filename, or library parameter — a worker
     presents a lease and the server resolves the file — so a paired sidecar cannot be induced to
     read anything other than the original already assigned to it. The source is opened shared and
     read-only, and access ends when the lease stops being held. The hash is computed once and kept
     on the job, which is what will later bind a returned candidate to the exact bytes encoded.
     `POST /api/workers/leases/{leaseId}/result` takes the candidate back, streamed and hashed as it
     arrives under a temporary name so a dead transfer never leaves something resembling a finished
     file. It is refused unless the worker still holds the lease, the declared source hash matches
     the one recorded when the source was fetched, and the upload matches the hash the worker
     declared — which together cover the late result, the duplicate delivery, the candidate encoded
     from the wrong original, and the truncated upload. An accepted candidate lands in the work
     directory a local transcode would have used and the job moves to `AwaitingVerification`, never to
     `ReadyToReplace`.
     **Landed on the evidence side:** `RemoteQualityEvidenceValidator` defines what makes a remote
     VMAF measurement admissible, failing closed on every path. Evidence is refused unless it names
     the exact source and candidate hashes, names the VMAF model — an unlabelled score cannot be
     compared to a threshold, since the same file scores differently under the HD and 4K models —
     and was measured against thresholds at least as strict as the library requires. Stricter is
     accepted: passing a harder test than the one set still passes the one set. Absent evidence is
     refused rather than read as "nothing objected".
     Resumable upload, worker-side evidence, and the local verification pass have since landed.
     Source downloads now resume in validated 64 MB ranges too, with a final whole-file hash before
     encoding. **Still to build:** the shared-storage path mapping for workers that can already see
     the library.
   - **Capability-aware leases and recovery: started.** Schedule only when OS, architecture, FFmpeg
     build, encoder, decoder, VMAF mode, free scratch space, and configured concurrency satisfy the
     job. Persist idempotent leases with expiry and heartbeats, expose drain/disable controls, and
     make retry after disconnect or restart safe. A lost, duplicated, late, cancelled, or partially
     uploaded result must never become replaceable.
     **Landed so far:** the lease state machine as pure `Optimisarr.Core.Workers` logic. A lease is
     one worker's exclusive claim on one job, and its duration is *derived* from the offline
     threshold rather than set independently, so a job can only ever be reclaimed after its holder
     has already been declared unreachable — never while it still counts as online, which is the
     case that would put two encoders on one original. Expiry is computed when the lease is read
     rather than stored, so correctness never depends on a sweeper having run and a control plane
     restarting after downtime cannot wake up believing a dead worker still holds a job. Renewing
     or completing a lapsed lease is refused, which is what makes a late result from a vanished
     worker unusable; release is idempotent so a worker retrying after a dropped response is not
     punished; and no worker can touch a lease it does not hold. Leases are now persisted and work is
     dispatched against them: `POST /api/workers/claim` offers one job at a time, only where the
     worker's proved capabilities satisfy it, and a claimed job moves from `Queued` to `Leased` so
     the local dispatcher — which selects on `Queued` — stops seeing it. That exclusion is
     structural rather than a check a future query could forget. A unique filtered index over held
     leases means two holders is a database error rather than a possible outcome. Lapsed leases are
     reclaimed whenever a worker asks for work, so recovery needs no background sweeper.

     **Corrected 2026-09-01: no job can currently be offered to a worker, so nothing is dispatched
     in practice.** The claim route names the required encoder from `Job.VideoEncoder`, which is
     written once during *local* dispatch to record what actually ran. A job sitting in the queue —
     the only state this route selects — has none, and the matcher correctly refuses an unnamed
     encoder as a malformed assignment rather than treating it as a wildcard. Every claim therefore
     falls through to `204`. The endpoint tests did not catch this because each hand-sets
     `VideoEncoder` on a queued job, a state the application never produces; a test now pins the
     real shape. The deeper reason is the same one the next bullet describes: the assignment carries
     no resolved encode policy, so there is nothing to name an encoder *for this worker* from.

     **Corrected 2026-09-04:** the assignment now carries a resolved encode contract and a claim
     can succeed; the same test asserts an executable command is returned. The verification pass
     for a returned candidate landed the same day. **Landed 2026-09-10: per-library placement.**
     A video library's Advanced options say where its work may run — *Here or on a worker*, *Only
     on this server*, *Prefer a worker* (held for an online, non-draining worker for up to ten
     minutes), or *Only on workers* — as one filter over the shared queue that the local dispatcher
     and a worker's claim both read from `WorkPlacementPolicy`, so a job keeps its priority and
     age wherever it is allowed to run. While remote workers are off every placement runs on the
     server, which is what keeps a library from stalling on a feature not in use. **Landed the same
     day: drain controls on the server.** `POST`/`DELETE /api/workers/{id}/drain` is a claim
     refusal and nothing more — held leases renew and deliver, the heartbeat answers `draining`,
     and a draining worker no longer counts as one a *Prefer a worker* library could wait for.
     **And the Workers tab now shows it:** one card per sidecar with status (Online, Draining,
     Drained, Offline, Revoked), proved capabilities, the jobs it holds with a stage and progress
     bar, load and scratch, last seen, last problem, and the Drain / Resume / Revoke controls.
     Progress reaches the server through lease renewals, which carry the stage and ffmpeg's
     encoded seconds at least every fifteen seconds; "last problem" is written by the server where
     it refuses or discards something the worker did. **And the queue says where a remote job is:**
     "encoding on Mac Studio…" with the worker's progress, "returned from … · waiting to be
     verified", and "waiting for a worker…" for a queued job its library keeps off this server.
     **Worker-side VMAF landed the same day:** the assignment carries the server's own libvmaf
     command per window with path placeholders, the sidecar runs them and posts the raw logs with
     both hashes, and the server parses, pools and judges them with `RemoteQualityEvidenceValidator`
     at verification — accepted only when bound to the delivered hash and a policy at least as
     strict as now required, otherwise measured again here with the reason on the worker's card.
     **Sidecar lifecycle, same day:** an activity assertion while a job runs (no App Nap, no
     idle sleep), the job handed back before the Mac sleeps or the app quits, check-ins resumed on
     wake, and a Start-at-login toggle via `SMAppService`. **Hardware decode on the worker:** a
     proved VideoToolbox decoder is used for VideoToolbox encodes with frames left in system
     memory, recorded on the lease, and a corrupt result requeues the job for software decode
     (`Job.PreferSoftwareDecode`). **Resumable upload:** chunked delivery at server-confirmed
     offsets with a completion carrying both hashes; the sidecar resumes from the server's offset
     after a dropped chunk. **Several jobs at once** on the sidecar (operator-chosen, one to four),
     and a probe on every launch, which fixed a relaunched sidecar reporting itself drained.
     **Still to build:** an "on a worker"
     placement for adaptive libraries once selection can hand the final encode over.
   - **The next four pieces, in dependency order (recorded 2026-09-01).** Everything below waits on
     the first, and the first two are server work of similar size to a normal feature slice.

     1. **A resolved encode policy in the assignment: landed 2026-09-04.** Before it, `AssignmentDto` carried
        `LeaseId, JobId, SourcePath, SourceBytes, VideoEncoder, Vmaf, ExpiresUtc,
        RenewWithinSeconds` — no quality, container, encoder effort, audio codec or bitrate, HDR
        treatment, track removals, encoder tuning, or VMAF thresholds. A worker holding one cannot
        know what to encode. This slice must also resolve the encoder *for the worker* from its
        proved capabilities (which is what makes a claim possible at all — see the correction
        above), and stop sending `job.MediaFile.Path`, since the source route deliberately takes no
        path.

        **Open design decision.** Either send a declarative policy and let the sidecar build its own
        FFmpeg arguments — which duplicates `FfmpegCommandBuilder`'s ~589 lines of container,
        subtitle, VFR and tone-map subtleties in Swift, and invites drift — or send the argument
        array the server already builds for that encoder, with placeholders for input and output,
        and have the worker validate it against an allowlist before substituting. The second keeps
        one tested source of truth for the encode contract and suits a design where the *output* is
        judged rather than the command; it needs care that a compromised or buggy server cannot
        direct a worker's FFmpeg at anything but its own scratch paths. **Decided 2026-09-04: the
        argument array.** The worker validates it against an allowlist and substitutes only its
        own scratch paths.

        **Landed:** `QueueDispatcher.PrepareRemoteWorkAsync` runs the dispatcher's own preparation
        with the encoder chosen from the worker's proved list (`WorkerEncoderCatalogue` feeding
        `EncoderSelector` in Auto order), software decode, no thread limit, and `{{input}}` /
        `{{output}}.<ext>` placeholders (`WorkerProtocol`). The assignment carries the argument
        array, the output extension, and the VMAF requirement (measure, model, subsample, clip,
        thresholds); it no longer carries a server path. Refused with a logged reason: remux, audio
        and image jobs, and adaptive-VMAF libraries whose per-title quality has not been chosen,
        since selection runs on this machine's encoder and does not transfer. The VideoToolbox
        family is now known to the selector, the quality, preset and tuning policies, and the
        command builder (`-q:v` on a linear map from the CRF scale; **real-hardware calibration of
        that line is still owed**). Hardware decode, the VMAF command, and worker-side allowlist
        validation have since landed. Adaptive selection on the worker remains.

     2. **A verification pass for a delivered candidate: landed 2026-09-04.** Before it,
        `POST /api/workers/leases/{id}/result`
        accepted an upload, bound it to the lease and source hash, and set the job to `Verifying`
        — where nothing picks it up. `QueueDispatcher` only ever selects `Queued`. Worse, the
        startup recovery sweep treats any `Verifying` job as interrupted, deletes its work output
        and requeues it, so a returned candidate is silently discarded at the next restart. That is
        an acceptable interim only because nothing can be delivered today; it becomes a race that
        destroys a finished encode the moment a drainer exists, so both must land together.

        `VerifyAndFinishAsync` reads only eight of `JobWork`'s twenty-four fields — `Spec`,
        `Original`, `VerificationPolicy`, `VideoEncoder`, `VideoQuality`, `IsCalibration`,
        `IsDisposable`, `UsedHardwareDecode` — and none is a local-transcode artefact, so extracting
        a verification input that both paths build is tractable. `RemoteQualityEvidenceValidator`
        (already merged, still unwired) judges the returned VMAF evidence.

        **Open design decision.** A delivered-and-waiting job is currently indistinguishable from
        one mid-verification locally. Either add a `JobStatus` such as `AwaitingVerification` —
        honest, visible to operators, correct recovery semantics, but a migration, nine locales, UI
        states, and a wider enum that sidecars observe — or a nullable marker on `Job`, which is one
        column and no translation surface but hides the distinction. **Decided 2026-09-04: the
        status.** The recovery sweep's mistake is a state-semantics one, and a hidden marker would
        paper over exactly the distinction it gets wrong.

        **Landed:** `JobStatus.AwaitingVerification` (string-converted column, so no migration).
        Delivery sets it; `DispatchAsync` drains it ahead of new encodes under the same cap and
        activity policy; `VerifyDeliveredAsync` rebuilds the contract for the delivering worker
        (`LoadWorkAsync` with the remote placement) and hands the candidate to the same
        `VerifyAndFinishAsync` a local encode uses, so replacement, auto-replace, VMAF retry and
        failure handling are shared. Restart recovery (`RecoveryActionFor`) keeps a delivered
        candidate found mid-verification, recognised by its `remote-<job>` name (`RemoteCandidate`),
        and requeues local work as before. Enqueue de-duplication, timed cleanup, stats, queue
        clearing, cancel and the queue page all know the two remote statuses. A result for a job
        that is no longer `Leased` (cancelled, say) is refused. Worker-side VMAF evidence has since
        landed and is accepted only when its hashes and policy satisfy `RemoteQualityEvidenceValidator`;
        otherwise the server measures locally.

     3. **The sidecar's work loop: landed 2026-09-04.** Claim, renew, release, source download
        with a hash check, transcode with progress, and result upload are implemented
        (`SidecarClient`, `JobRunner`, `AssignmentCommand`), and `SidecarSession` claims one job
        per healthy check-in while idle. The command contract on the worker side is an explicit
        allowlist of the options the server's builder emits, the two placeholder tokens as the only
        input and output, and no path-like value; a refused command hands the job back naming the
        token. Losing the lease cancels the encode; forgetting the pairing cancels the job; scratch
        is removed on every exit path. Worker-side VMAF and resumable uploads landed on 2026-09-10.
        On 2026-09-12 source downloads also became resumable in validated 64 MB ranges, and the
        runner gained a fail-closed free-space recheck immediately before fetching a claimed source.

        **Real-hardware evidence (2026-09-04, Apple Silicon Mac, local server built from dev):**
        `LiveWorkLoopTests` paired with proved capabilities, claimed a queued 1080p60 H.264 job,
        received `hevc_videotoolbox` with the 30 fps cap applied, encoded with the bundled ffmpeg,
        and delivered; the server verified the candidate through every gate including VMAF
        (harmonic mean 97.74 against a floor of 93) and marked it ready to replace. The VMAF
        retry also crossed the boundary: a first candidate failed the gate, was requeued at
        higher quality, claimed again and delivered again. The run found four defects, all fixed
        in the same change: Kestrel's 30 MB body cap refused the candidate; the delivering worker
        was looked up by ordering a `DateTimeOffset` in SQLite; the candidate was named after the
        source's extension rather than the contract's container (the replacement takes the final
        extension from that name); and the frame-rate cap's `fps` filter and the verification's
        reference preparation kept different frames on an exact 2:1, scoring 48 for a 97 encode —
        both sides now thin by frame index. The worker-side allowlist also refused the new filter
        for its escaped comma until taught to tell an escape from a Windows path, which is the
        fail-closed behaviour it exists for.

     4. **Productionisation.** Drain controls, launch-at-login, sleep/wake, App Nap,
        cancel-on-quit, and a pre-transfer low-disk refusal have landed. The 0.2.24
        coordinated release adds Developer ID signing and notarisation on Mac,
        checked Windows upgrades, matching sources and selected installed-fleet acceptance.
        Windows remains an unsigned preview; wider lifetime and hardware coverage remain open.

   - **Preserve the verification boundary: implemented in both modes.** New installations default to
     strict verification, which delegates media measurements to a protocol-2 worker; the server
     validates the contract and hashes and evaluates every required gate from complete evidence.
     Missing or inconsistent strict evidence fails without local media-tool fallback. Replacement
     authority always stays on the server. Existing installations retain their verification choice;
     the opt-out mode repeats structural/decode checks on the server and uses remote VMAF only for
     matching bytes and policy. See the [strict verification review](engineering/hardware-validation/2026-09-17-strict-sidecar-verification.md).
     This default does not turn on remote workers or change per-library placement. When an operator
     does enable them, requiring a complete, hash-bound worker report keeps the container from
     silently taking over media verification and makes missing evidence a visible failure.
   - **Windows sidecar application.** Ship a self-contained background service with a small tray UI
     for pairing, availability, concurrency, current work, logs, updates, and removal. Package and
     test unattended startup, clean upgrades, cancellation, sleep/resume, low-disk handling, CPU
     encoding, and only the hardware encoders/decoders proved available on that machine. NVIDIA
     CUDA VMAF may be advertised when the bundled tools prove it; CPU VMAF remains the portable
     fallback.
   - **macOS sidecar application: released; broader qualification continues.** The signed and
     notarized menu-bar app supports Apple Silicon with probed VideoToolbox capabilities
     and CPU VMAF. Broader lifecycle acceptance covers launch-at-login/background operation,
     sleep/wake, App Nap, low-disk handling, upgrades, cancellation and permission prompts
     without requiring broad access to the user's filesystem.
     **Landed so far:** `sidecars/macos`, a Swift package (not an `.xcodeproj`, so the build is
     reviewable as text) building a menu-bar app that pairs by URL and PIN, keeps its
     credential in the Keychain, and checks in on the interval the server states. It now bundles an
     ffmpeg built from pinned source and reports what this Mac proves it can do — each VideoToolbox
     encoder confirmed by a real throwaway encode, hardware decode by an encode-then-decode round
     trip — because every Apple build lists VideoToolbox whether or not a machine can open it. A Mac
     that proves nothing still reports nothing, and the fail-closed matcher never offers it work. Revocation, an incompatible protocol,
     and the feature being switched off server-side are each surfaced distinctly rather than as a
     generic failure. A live test suite runs the real client against a running server, which is how
     this contract gets a second implementation holding it honest. It now claims work, fetches the
     source by lease in resumable ranges, validates and runs the server's command with the bundled
     ffmpeg, keeps the lease renewed, measures VMAF, and delivers the candidate with both hashes in
     resumable chunks (see piece 3 above), and has
     done so end to end on real Apple Silicon hardware against a server built from `dev`, with the
     candidate passing every server gate including VMAF. Launch-at-login, sleep/wake, App Nap,
     drain controls, concurrent jobs, and a pre-transfer low-disk refusal have landed too.
     Every long-running stage renews the lease and cancels its transfer or process if the lease
     is lost. Packaging and native UI have since landed; the current Mac uses `NSStatusItem` and an
     anchored `NSPopover`, including resize regression tests. Consult the current platform release
     guides for signing/notarisation status rather than treating historical development builds as
     certified releases.
   - **Operational UI and acceptance evidence.** The main app shows each worker's trustworthy name,
     platform, version, capabilities, health, load, active lease, transfer progress, and last error;
     worker removal immediately prevents new assignments. Automated contract and end-to-end tests
     cover tampered data, stale credentials, incompatible versions, duplicate delivery, network
     interruption, main/worker restarts, cancellation, and a sentinel source remaining byte-for-byte
     unchanged. Real Windows and macOS hardware evidence is required before either platform is
     described as supported.

10. **Adaptive per-title VMAF quality targeting: validate the experimental implementation.** The
    implementation of Mike's issue #26 workflow now runs a bounded set of short
    representative encodes at different encoder-specific quality values, measures them with the
    library's VMAF policy, and selects the smallest actually encoded passing candidate. This
    complements the personal blind-quality check: one calibrates the person's library-level
    preference, while this feature adapts that chosen target to the complexity of an individual
    title.

    - **Default for new video re-encode libraries, with an honest cost.** Existing libraries retain
      their saved path and Fixed remains available. The per-library radio path states the upper bound
      of four qualities across three 40-second scenes and the Queue uses its
      probing stage during preparation. Cancellation follows the normal active-job control.
    - **Defaulting an Experimental path on is a deliberate, recorded exception.** It is the one
      accepted departure from "defaults should be conservative" below and from the same rule in
      [`CLAUDE.md`](../CLAUDE.md) §1, taken with the prototype-acceptance evidence below still
      outstanding on every encoder family. The reasoning: the safety model is unchanged, because the
      search falls back to the fixed quality whenever evidence is missing or non-monotonic, and the
      finished output still clears every structural, decode, duration, tail, stream, size, and
      configured VMAF gate before any replacement. What is unproven is cost and predictability —
      probing time and the stability of the selected quality — not whether an original can be lost.
      The blast radius is bounded to newly created libraries, existing saved choices are untouched,
      and Fixed stays one selection away. Defaulting it on is also what produces the real-world
      evidence this entry needs; left opt-in, too few libraries would exercise it for the acceptance
      comparison to ever arrive. The Experimental label stays until that evidence does, so the
      default is an evidence-gathering decision rather than a claim the path is proved.
    - **Representative evidence, not a favourable frame search.** Reuse deterministic early, middle,
      and late windows selected before any scores are known. Apply the complete picture contract
      (codec, bit depth, resolution, HDR treatment, encoder effort, and relevant filters) to every
      video-only probe so a cheap surrogate encode cannot select a value the real job does not
      reproduce and unrelated copied tracks cannot distort the size comparison.
    - **Bounded search that does not assume perfect monotonicity or output size.** Use
      encoder-family-specific safe bounds and at most a small fixed number of probes. Bracket the
      gate, retain every measured candidate's encoded video bytes and VMAF result, and fail back to
      the library setting when noisy hardware scores, unsupported values, or a non-monotonic result
      make the choice ambiguous. Never loop until a preferred answer appears.
    - **Do not share a decision.** The prototype deliberately does not cache across work. Its
      selected raw value is bound to the job only so recovery retries remain anchored to it; another
      title always gathers its own evidence.
    - **The final output still has to prove itself.** A sampled search chooses a candidate setting;
      it never authorises replacement. The resulting full encode still runs the structural, decode,
      duration, tail, stream, size, and configured final VMAF gates. The existing single
      higher-quality retry and fail-closed exclusion remain the backstop if the prediction does not
      hold for the complete title.
    - **Prototype acceptance.** Compare total work, selected quality, size, VMAF, and repeatability
      against the fixed-setting path across CPU, QSV, NVENC, and VA-API evidence where hardware is
      available. Promote it from experimental only if the bounded search saves meaningful space or avoids failures without
      creating surprising encode time, unstable choices, or weaker verification.

11. **Tell an operator a newer version exists, without telling anyone anything.**
    Sidecar-versus-server release-version comparison is implemented using existing check-ins.
    External discovery of a newer server release remains planned. The external-release design below
    remains proposed; its privacy posture matters as much as the mechanism.

    - **What YA-WAMF does, and which parts to take.** `backend/app/utils/version.py` keeps the
      comparison pure and free of I/O, so "is a newer release available?" is deterministic and
      unit-testable without a network; it compares only the numeric release core, so a dev build of
      the same version is not an update, a dev build ahead of stable does not nag, and an
      unparseable version never reports one. `backend/app/version.py` composes `base-branch+hash`
      from a `VERSION` file, the branch, and the git hash, omitting the branch for release
      channels. `backend/app/services/update_service.py` is channel-aware — a branch install
      compares commit hashes against its own branch, a release install compares semver against
      stable — and wraps the fetch in a single-flight lock with a fifteen-minute success cache and a
      five-minute failure retry, never blocking a request and degrading to the last known good
      answer or to "no update". It is a notification only: YA-WAMF never updates itself, and
      pulling a new image stays the orchestrator's job. Take all of that.

    - **Default off.** Running Optimisarr is not itself a thing anyone need be coy about — it
      optimises media, and that is all it says about anyone. The reason to default the check off is
      narrower and better: it is a network request the operator did not ask for, on a machine whose
      whole job is to sit quietly next to a media library, and the polite default for that is not to
      make it. Opt-in, with the exact request shown before anyone turns it on.

    - **Reuse YA-WAMF's Worker shape, with its logging turned off.** A project-operated Cloudflare
      Worker reading a D1 table is the right mechanism: it edge-caches, it avoids GitHub's rate
      limits, and it is the only way to answer the branch channels, since GitHub's releases API
      knows nothing about a dev build's commit. YA-WAMF's `/version` already does exactly this — a
      D1 read, no writes, nothing taken from the caller, `Cache-Control: no-store`. What must differ
      is `wrangler.jsonc`: YA-WAMF sets `observability.enabled: true` with `logs.enabled` and
      `invocation_logs` at a 0.1 head sampling rate, so one request in ten is recorded with its
      metadata. Optimisarr's route wants observability off, no Logpush, no Tail Worker, no Analytics
      Engine binding, and no `console.log` of anything from the request.

    - **Disclose what is recorded and for how long, including the part we do not control.** Honest
      disclosure means not overclaiming. We can say truthfully that we log nothing and store
      nothing, and that the response is a static read no request of ours writes to. We cannot say
      Cloudflare sees nothing: any hosted endpoint terminates the connection, and Cloudflare keeps
      its own aggregate edge analytics as any host would. The setting should name the destination,
      say what our side records (nothing) and for how long (not at all), say plainly that the
      connection itself is visible to the host as with any request to any server, and let the
      operator decide. A setting that calls itself "anonymous" and stops there is the thing to
      avoid.

    - **Nothing in the request that identifies an install.** No installation identifier, no version
      in a query string, no counting, no cohorts, no install totals. YA-WAMF's community
      install-count rides the same switch as its update check; that must not come across — it is the
      one part that needs an identity, and this feature should need none.

    - **Three states, not two.** Off (the default), check only when asked, and check periodically. A
      person pressing "Check now" is not a beacon, and that middle state is likely the one most
      operators actually want. Honour the proxy configuration the rest of the app uses, so an
      install that reaches the internet through one egress does not quietly open another.

    - **The sidecars are covered by the same entry, and must not each phone out.** A sidecar needs
      to know a newer sidecar exists just as the controller does, and sidecars are released on their
      own tags. The obvious implementation — every sidecar asking GitHub for itself — is the wrong
      one: it turns one disclosure into one per machine, from machines whose owners may not have
      been the ones who chose to enable anything, and it needs egress from hosts that often have
      none. A sidecar already talks to exactly one peer it trusts. So the controller makes the
      single check, when its operator has enabled it, and hands the answer back in the heartbeat
      response a sidecar is making anyway. A sidecar makes no outbound internet request of its own,
      ever, and a worker machine behind a firewall with no route out still learns it is behind.
      With the check disabled, the heartbeat carries no such field and nothing is asked of anyone.

    - **Sidecar version skew is implemented without external requests.** Sidecar-versus-server
      release-version comparison is implemented using existing check-ins. External discovery of a
      newer server release remains planned.

    - **Evidence to call it complete.** A test that boots with no configuration and proves no
      outbound request is attempted; a test that the enabled check makes exactly one request
      carrying no identifying payload; pure comparison tests covering same-version, dev-ahead-of-
      stable, and unparseable input; a degradation test proving a failed fetch keeps the last known
      answer and never blocks or surfaces an error into a page; the Worker deployed with
      observability disabled and no log or analytics binding, proved by its own configuration in
      review; sidecar skew shown in the Workers
      tab and proved to involve no network call; a test proving a sidecar makes no outbound request
      of its own in any configuration, and that the heartbeat carries no update field while the
      controller's check is off; the sidecar surfacing "a newer version is available" in its own
      menu from what the heartbeat told it; documentation stating exactly what is sent, to whom, how
      often, and what enabling it reveals; and the new strings in all nine locales.

12. **Run the controller natively on Apple Silicon.** The published image is amd64 only, so on an
    Apple Silicon Mac it runs emulated or not at all — which is the wrong answer for a transcoder,
    where emulation is not a mild tax. The work is smaller than it looks, and the honest limitation
    needs saying as loudly as the capability.

    - **The image is closer than the pipeline is.** Every base the Dockerfile uses already publishes
      arm64: `mcr.microsoft.com/dotnet/sdk:10.0`, `mcr.microsoft.com/dotnet/aspnet:10.0`,
      `node:26-bookworm-slim`, and the digest-pinned `mwader/static-ffmpeg:9.0.1`, whose pin is a
      manifest list carrying `linux/arm64` rather than a single-architecture manifest. The Jellyfin
      Debian repository publishes `amd64 armhf arm64`, and the sources entry already derives its
      architecture from `dpkg --print-architecture` rather than hard-coding one. So the build is
      expected to work largely as written; what does not exist is a pipeline that produces it.

    - **What actually blocks it is the publish step.** CI runs a plain `docker build`, so only the
      runner's own architecture is ever tagged and pushed. This needs buildx and a manifest list per
      tag. Prefer native arm64 runners to QEMU: an emulated build of this image is slow enough to
      matter on every push, and — more to the point — a container smoke test executed under
      emulation proves much less than one executed on the architecture it claims to support.

    - **Say plainly that there is no hardware transcoding.** Under Docker on macOS the container is
      a Linux VM: no VideoToolbox, no `/dev/dri`, no VA-API or QSV, no NVENC. An Apple Silicon
      controller is software encoding only. That belongs in the documentation and in what hardware
      detection reports, so nobody discovers it by watching a 4K encode crawl. Detection must
      degrade to a clear statement of what is available rather than erroring on absent devices.

    - **The fast path on a Mac is the sidecar, and the docs should say so.** The macOS sidecar
      already encodes with VideoToolbox natively, because it is not in a container. So the shape
      worth recommending is the controller running where the media and the `*arr` stack already
      live, with the encoding handed to a paired sidecar — which is what the work-placement setting
      exists to express. Apple Silicon support for the controller is about running the control
      plane there, not about making the container the fastest encoder on the machine.

    - **Evidence to call it complete.** A manifest list published for both architectures on every
      tag, with the existing container smoke test run natively on each rather than emulated;
      hardware detection on arm64 reporting software-only cleanly instead of failing on missing
      devices; documentation stating what acceleration is and is not available on Apple Silicon and
      recommending the sidecar for encoding; and one real end-to-end run on an Apple Silicon host
      that transcodes, verifies, and replaces a file.

13. **Run the per-title quality search where the encode runs.** Implemented: compatible workers
    perform the bounded per-title VMAF search and full encode under one lease. The server owns the
    search bounds, validates the evidence and retains final replacement authority. The constraints
    and qualification criteria below describe that implementation and its acceptance boundaries.

    - **One lease covers the search and the encode.** The worker downloads the source once, uses
      it for the bounded sample search and full encode, and returns evidence under that lease.

    - **A versioned search contract is implemented in Swift and C#.** Assignments carry the
      search bounds and per-sample measurement commands. Workers return raw evidence, and the server
      returns the next step or a frozen full-encode command.

    - **The control plane still owns the decision.** It sends the bounds, the sample windows and the
      thresholds; the worker measures and reports. A worker proposing a value the server did not
      offer, or reporting evidence that does not match the policy it was given, is refused — a score
      taken under an easier policy is evidence about something else. The server records the chosen
      value against the job exactly as it does now, so a recovery retry stays anchored to it.

    - **Final verification still governs replacement.** A search chooses a setting; it cannot
      authorise replacement. The full encode must pass structural, decode, duration, tail, stream,
      size and configured VMAF gates on the assigned verification host. The server validates strict
      worker evidence and retains replacement authority.

    - **Search evidence belongs to one job and encoder.** Experimental per-title search does not
      reuse another job’s chosen value; a recovery retry remains anchored to the recorded decision.

    - **Evidence to call it complete.** A worker that searches and encodes under one lease with the
      source transferred once, proved by counting the transfers; a worker's proposed quality refused
      when it is outside the offered bounds or its evidence was taken under a different policy; the
      server falling back to its own search when no worker can take the job and placement permits
      local execution, while worker-only jobs wait for compatible workers; both sidecars implementing the same contract
      against the same tests; and a real adaptive job completing end to end on a worker with the
      chosen quality and its evidence recorded against the job as they are today.


14. **Perceptual quality for audio and still images: experimental workflows released in 0.2.24 and 0.2.25; complete for the supported domain with recorded limits, 2026-11-05.**
    Optional quality evidence complements structural, timing, loudness/clipping,
    SSIM and metadata checks. Reporting can be used without enabling a gate.
    An opt-in Zimtohrli gate uses an operator-selected maximum distance. Since 2 January 2027
    turning it on starts from a suggested 0.002, because a blank limit left people to guess at numbers
    that either refused nearly every file or passed everything. The suggestion comes from
    [36 measured soundtracks](engineering/hardware-validation/2027-01-02-soundtrack-limits.md); it can
    be changed before saving, the gate itself stays off by default, and saved limits are never changed. Every assessed channel/sample must pass; unavailable evidence blocks
    replacement. Coverage and supported inputs are documented in
    [configuration](setup/configuration.md#audio-quality-reports-and-gates-development).
    Broader coverage and a calibrated default remain future work.
    The [research and implementation plan](development/perceptual-audio-image-quality-plan.md)
    records the sources, tradeoffs and platform qualification still needed.
    Track delivery in [issue #332](https://github.com/Jellman86/optimisarr/issues/332).

    - **Image status:** experimental server and compatible-worker SSIMULACRA2 reports and separate explicit gates
      are released for bounded same-size 8-bit sRGB PNG/JPEG/WebP stills. Animation, other
      profiles/depths and orientation transforms fail closed. Native tools are packaged across
      platforms; compatible protocol-11 image worker placement is enabled. Broader photographs, colour
      and human-viewing calibration remain planned. Compare against the
      current SSIM and Butteraugli on photographs, edges/text, gradients, colour and alpha.
      Preserve existing SSIM choices and metadata/animation safety. Do not claim unproved
      HDR or transparent-image fidelity from one perceptual score. Since 2 January 2027 turning the
      gate on starts from a suggested 80, because a blank limit left people to guess. The suggestion is
      the point where the metric's authors say most people see no difference side by side, and
      [23 measured pictures](engineering/hardware-validation/2027-01-02-image-limits.md) show what each
      limit takes. It can be changed before saving, the gate stays off by default, and saved limits are
      never changed. The same measurements show that the default SSIM floor of 0.95 refuses 19 of 23
      pictures at the default JPEG quality of 80. The page now says so. Changing either default is a
      separate decision and has not been made.
    - **Audio direction:** Google's newer Zimtohrli is implemented for the documented
      mono/stereo coverage. Extend qualification using free speech, music,
      mixed soundtracks and stereo/5.1 fixtures with actual Opus/AAC/MP3 encodes. ViSQOL is
      an optional offline comparator, not a required shipped dependency or runtime fallback.
      This selection does not claim a universal benchmark winner. Mono aggregation must not hide
      missing/swapped channels or override timing, loudness and clipping checks.
    - **Encoding presets:** codec-aware bitrate starting points are released
      for standalone audio and explicitly re-encoded video soundtracks. They preserve existing
      settings and never choose a quality gate limit. A bounded sample search for a suitable
      bitrate is released for standalone audio, with measured candidates,
      bounded execution, source/size checks and independent final verification. Implemented on
      0.2.25: opt-in per-soundtrack bitrate selection for local and compatible worker video encodes,
      including supported stereo-downmix references. The search runs on the server; the final
      candidate still passes the configured soundtrack gate. See the
      [closing checkpoint](development/adaptive-audio-image-parity.md#closing-checkpoint-5-november-2026)
      for the limits that stay.
    - **Native Mac lifetime:** app/session/runner wiring now restores independently anchored
      accounting before claims and uses scoped helper execution with positive writer/RAM retirement.
      Signed release-library trials cover AAC/Opus/MP3, actual RAM, busy delivery and parent-kill/
      same-identity replay. The selected 0.2.24 installed-package workflows are qualified;
      broader restart and reboot/remount behaviour stays unqualified. See the
      [runtime evidence and limits](engineering/hardware-validation/2026-10-15-native-work-runtime.md).
    - **Video soundtracks:** opt-in reporting and a separate explicit gate support up to eight
      retained re-encoded tracks, with up to 90 seconds of assessed coverage each. Frozen removals
      map source tracks to output order with timing checks. Retained tracks map in frozen source
      order and must preserve language identity. Title and commentary identity must also match,
      except that their absence in an MP4 output is accepted because that container cannot retain
      them through this path.
      Assessment supports retained mono/stereo tracks and, when the library downmixes to
      stereo, mono and known-layout surround references through the same downmix. Retained surround
      without downmix, unknown surround layouts, and downmixed tracks with an explicit audio filter
      remain unassessable. Plain soundtrack evidence uses `audio-f32le-48k-video-timeline-v2`;
      downmix evidence uses `audio-f32le-48k-video-timeline-stereo-downmix-v2`.
      Strict worker assessment requires protocol 14 and full-verification contract 3;
      unavailable evidence blocks a configured gate. Copied audio retains existing preservation
      checks. Broader timing/lip-sync qualification and calibrated defaults remain future work. See
      [coverage and limits](setup/configuration.md#assess-re-encoded-video-soundtracks).
    - **Dependencies:** pinned native tools/models and notices, bounded TDD-backed providers,
      additive/idempotent evidence storage and a versioned worker capability/evidence contract.
      Strict sidecar-only verification must complete the required metric on the worker, with
      no server fallback. New per-library reporting starts off; existing saved choices survive.
    - **Evidence to call it complete:** real good/bad encodes and rollback/cancellation/resource
      tests on supported Windows, macOS and Linux hosts and final supported container images; offline
      installer/bundle and parity checks; a second-order review of alignment, sampling, colour
      and channel preparation; clear UI/tooltips separating unmeasured, measured and failed.
      Thresholds are explicit policies, not a conversion from VMAF or SSIM's numeric scale.
      No listening-panel programme or promised release date is required.

15. **Duplicate detection and safe dedupe for every library type: exact-copy review, reversible
    D3 quarantine/restore, and opt-in Film/TV daily exact-copy cleanup shipped; D4 to D6 perceptual
    matching remains planned (reconciled 2026-12-30).** The
    [Exact copies review](usage/exact-copies.md) hashes same-sized inventory files within explicitly
    selected libraries (including cross-library scope, physical-reference deduplication, hard-link
    preservation, and generation-bound keeper/ignore preferences). Released support includes durable
    results, versioned incremental hashes, completed-file checkpoints, explicit full-content
    refresh, original read dates, result pagination, D3 journal-backed reversible quarantine/restore
    (`ExactDuplicateEndpoints`, `DedupeQuarantineService`, `DedupeCleanupRunner`), and opt-in
    scheduled daily exact-copy cleanup (`AutoDedupeService`), which is limited to Film and TV
    libraries, off by default, skips Music/Photo/Other libraries, and quarantines spare copies
    before normal retention expiry. Quality/size keeper strategies and non-identical perceptual
    matching (D4 images, D5 audio, D6 video) remain planned in
    [#397](https://github.com/Jellman86/optimisarr/issues/397). The historical
    [journal foundation and D3 gates](development/exact-copy-journal-foundation.md)
    record the concurrency and safety groundwork that qualified exact-copy cleanup.
    The [research and delivery plan](development/perceptual-audio-image-quality-plan.md#duplicate-detection-for-all-library-types)
    records the candidate tools, resource costs and safety requirements for D4 to D6.

    - **Shared foundation:** cached full-file SHA-256, file-size filtering, change detection,
      incremental indexing and cancellable background work. Keep exact copies, matching
      content and related versions clearly labelled. Recheck identities before acting.
    - **Images:** qualify PDQ perceptual hashes with one consistent image-decoding path.
      Evaluate optional copy-specific SSCD/RDCD features for harder candidate searches, then
      verify visual correspondence. Semantic embeddings are not the default duplicate verifier. Protect bursts, crops, edits, RAW/JPEG pairs, Live Photos,
      animation, colour profiles and metadata. A similar scene is a suggestion to review.
    - **Audio:** qualify local Chromaprint matching for near-identical recordings, backed by
      duration, channel/track and metadata checks. Protect remasters, live performances,
      different mixes, album versions and spoken material with unproved coverage.
    - **Video:** evaluate TMK+PDQF and vPDQ for candidate retrieval, with ordered timeline
      checks and audio/stream comparisons. Protect alternate cuts, episodes sharing an intro,
      clips, HDR/SDR editions, languages and subtitles. A matching poster is insufficient.
    - **Review and cleanup (D4 to D6 non-identical matching):** show previews, differences, paths,
      estimated recoverable space and why each file is suggested for keeping. Allow keeping several
      versions and ignoring a group. Require explicit selection, a verified retained copy and a
      recorded rollback path before quarantine, and respect read-only libraries and connected
      media-manager records. Non-identical detection never starts an automatic deletion or hard-link
      conversion (unlike opt-in Film/TV daily exact-copy cleanup above, where identical-byte spare
      copies quarantine automatically and age out under Quarantine retention once explicitly
      enabled).
    - **Evidence to call it complete:** TDD-backed matching and safe-action policies; measured
      false positives, scan cost and incremental performance on representative media; platform
      parity and cancellation/recovery tests on available hosts; no unintended removal in
      changed-file, linked-file, cross-filesystem or concurrent encode/replace cases. Models
      run locally, with pinned tools, audited licences and explicit RAM/storage budgets.

16. **Run AI super-resolution on workers: implemented on `dev` for Windows and Linux, not yet
    released (PR #724).** A run on a Windows PC with an RTX 4070 proved every model of both engines
    and delivered short films encoded with NVENC. **Further work remains:** a Linux worker with a real
    GPU, an Intel or AMD GPU, a machine with two GPUs, the installed Windows service, a full-length
    film with its measured speed, and the Mac sidecar. The plan it was built to follows.
    Experimental super-resolution (#465) ran on the server only. On an Intel Arrow Lake integrated
    GPU, 2× from 1080p to 2160p measured about 6 seconds per frame, so practical use needs a fast GPU.
    Workers often have one, for example a desktop NVIDIA card.
    - **Protocol:** a super-resolution assignment kind (a protocol after 15) carrying the frozen engine
      options and expected upscaled size. Workers advertise the capability only after a real
      sample run proves the engine, models and Vulkan device. Older workers never receive these
      jobs, and a worker-only library waits rather than falling back silently.
    - **Execution:** move the bounded batch pipeline (decode, engine batches, encode, attachment
      checks, owned processes, pause-aware watchdog, per-attempt scratch) into the shared worker
      core, so the Linux container and the Windows sidecar use the same tested code. The Linux
      worker image bundles the engine as the server image does. The Windows installer ships the
      pinned Windows release and its licences. The Mac sidecar needs a Swift implementation and
      the macOS (MoltenVK) release; it follows once Windows and Linux are proven.
    - **Safety:** unchanged. The server verifies every candidate and owns replacement and
      quarantine. The size-saving gates stay off for upscaled candidates and every other gate
      applies. Results are larger (4K candidates), so upload limits and scratch budgets are sized
      for them.
    - **Evidence to call it complete:** TDD coverage for the assignment, capability proof and
      pipeline in the shared core; a physical run on an NVIDIA Windows worker and a Linux worker
      with measured speed; cancellation, crash recovery and server-restart reconnection; and
      mixed-version fleets. Additional models are tracked in #491.

## Guiding principles

- Safety beats savings.
- No original file is deleted until verification has passed.
- Every destructive action must have a rollback path.
- Defaults should be conservative and understandable. Adaptive per-title VMAF defaults on for
  new video re-encode libraries while still labelled Experimental. Fresh installations also
  enable remote workers with strict verification and explicit pairing. Both decisions and
  their upgrade behavior are recorded in their roadmap entries above.
- The app should feel familiar to Docker media-stack users.
- One container should be enough for normal use.


## Engineering history and phase detail

The dated record of what has shipped, the per-phase implementation plan, and the current
phase-by-phase status now lives in [`engineering/history.md`](engineering/history.md), to keep this
roadmap focused on what is next.
