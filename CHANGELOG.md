# Changelog

## Unreleased

- Settings now only offer what can work. **What does the encoding** greys out encoders that did not pass this server's own test, says which video formats the chosen one can make, and warns when a saved choice is not there any more. AI super-resolution offers only the sizes and noise levels that the chosen Real-CUGAN model has; the other combinations used to be refused when you saved. A combination that came in with a restored backup is shown as it is, also while upscaling is off, with a warning that nothing can be saved until you choose another. A number that can be switched off now has a choice beside it, so nobody has to know what 0 means: **Keep replaced originals** is **Until I approve each one** or **For a number of days**, and free disk space and the CPU thread limit work the same way. An emptied box brings the last number back; it used to save 0, which switched the free-space check off. The number for worker results is only shown while workers are on. In a library, the upscaling model and its check are now cards with a line about each, and all upscaling texts are in plain words in all 11 languages. Saved settings and defaults stay as they are. The long explanations of VMAF, its samples, hardware decoding, library scans, the saving limits and missing tracks are shorter and plainer too, and several now say what was missing: hardware only turns HDR into SDR in libraries that do not check the picture, upscaling fails for files a library would crop, shrink or slow down, and in a library set to **Only on workers** clean-ups without a re-encode and most photos wait until you choose something else. The one about VMAF still said the check was off by default, which has not been true for new video libraries for some time. No migration.
- Explain the settings in plain words. Every setting was checked against what the server does, and about 70 labels and sentences are new in all 11 languages. Several were wrong: keeping originals for "0 days" keeps them until you approve each one, choosing an encoder this server does not have fails its video jobs, files you queue yourself also wait for a library's hours when it queues by itself, a library set to **Only on workers** still runs AAC music, deinterlacing and noise reduction on the server, and setup said that no token is ever sent to the browser. **Skip video that is already small** now says that the AV1 preset tries those files anyway, and the library overview no longer claims otherwise. A library that does not check the picture says so beside that choice. No setting or default changes. No migration.
- Make the photo settings easy to understand. **Images** now says in plain words which pictures a library converts, and warns when that is none, which is how a new photo library starts. **Image quality** asks one question with four plain answers: do nothing, show the result, refuse images that look too different, or choose the quality for you. The limit is a slider with named stops, from Excellent to Fair, and it says what each stop takes in JPEG or WebP, from measurements of 23 pictures. The page also warns when the older SSIM check can refuse much of what the library makes, as it does at the default JPEG quality, and when images are resized. It says which images cannot be measured, and that captions, ratings and keywords (XMP and IPTC) are not carried over, as before. Saved limits stay exactly as they are and no default changes. See [Convert photos](docs/setup/configuration.md#convert-photos). No migration.
- Make the sound checks easy to understand. **Soundtrack quality** and the music **Audio quality** now ask one question with four plain answers: do nothing, show the result, refuse files that sound too different, or choose the bitrate for you. The limit is a slider with named stops instead of a list of numbers, and it says what each stop takes in your codec, from measurements of 36 real soundtracks. It warns when a limit would refuse many files, when your bitrate is probably too low for it or can't be searched from, and when copied or surround soundtracks can't be measured. Long names under a slider are hyphenated on a phone. Turning the check on suggests a limit of 0.002. Saved limits stay exactly as they are. No migration.
- Choose per-title quality faster on the server. Each sample was compared with the source three extra times to check its alignment, but all three ran the same command and could not change the result. They are now skipped. On a 1080p film, testing one quality level took 90 seconds instead of 186, with identical scores. Workers already skipped them. No migration.
- **More about this** now opens in a popover over the page instead of unfolding inside it, so nothing moves while you read. It closes with Escape, its close button or a press outside. On a phone it is a sheet along the bottom. No migration.
- Add an About icon to the row at the foot of the sidebar, beside theme, language and keyboard shortcuts. Until now only the version number under the name opened the About page, which was easy to miss and is hidden when the sidebar is collapsed. No migration.
- Run AI super-resolution on Windows and Linux workers. Both packages now include Real-CUGAN and Real-ESRGAN with their models, and a worker upscales a small picture with each model on its own GPU before it is offered any upscale (software Vulkan does not count). The job uses the same batches, limits and settings as on the server, and the server still runs every check, keeps the original until the result passes and you accept it, and refuses a file that lost its fonts. Libraries set to **Prefer a worker** or **Here or on a worker** can still upscale on the server. **Upgrade note:** upscaling libraries set to **Only on workers** used to run on the server anyway and now wait for a worker that can upscale, so change their placement if you have none. The queue and the job's page say when no available worker can do a waiting upscale. Update workers alongside the server: upscaling needs worker protocol 18, and older workers keep taking other jobs. The Windows installer adds about 100 MB on disk. The Mac worker cannot upscale. Migration: `AddWorkerSuperResolutionCapabilities` (adds one column).
- Speed up AI super-resolution on fast GPUs. The engine now saves its pictures on half of the processor threads, from two to eight, instead of always two. On an RTX 4070 with 16 threads, upscaling from 1080p to 4K with Real-ESRGAN `animevideov3` took 73 seconds instead of 128, and with Real-CUGAN about 127 instead of 138. The results were identical. It applies to the server, where the **CPU thread limit** counts too, and to Windows and Linux workers. Pictures larger than 4K use fewer threads. At 4K a job can use about 300 MB more memory. Real-CUGAN's CPU mode is unchanged. No migration.
- Windows and Linux workers now keep a running job for up to five minutes while the server is away, which is as long as the server holds the job for them. They used to give up after 30 seconds, so a server restart or update that took longer threw away the work. What a job finishes in that time is reported once the server is back: its scores, its checks, a result that is too big or too small, or a failure and its reason. One unanswered report used to throw the finished work away and leave the job stuck for up to five minutes. A download that is cut off, or brings nothing for a minute, carries on from what has already arrived. A proxy's own "not found" page during a restart no longer ends the job either. If a quality score can never be sent, the finished file is still delivered to a server that measures for itself. Stopping and removing a job in the queue still ends it on the worker at the next check. No migration.
- The Mac worker now does the same: it keeps a running job for up to five minutes while the server is away, instead of giving up after 30 seconds. A stage that finishes in that time is reported once the server is back, and so is a job that failed. An audio or image job whose engine could not start, or stopped unexpectedly, is still left for the server to take back, which can take five minutes. A proxy's own "not found" page during a server restart no longer ends the job either, and the job's log says when the Mac lost touch with the server and when it came back. If the server stays away for longer, the Mac takes new work again when it returns; it could refuse every job until the app was restarted. No migration.
- Workers on Windows, Linux and Mac no longer lose a very large film on a slow disk. A worker reads the whole film back to confirm that it arrived intact, and reads the finished file the same way, but it did not tell the server that it was still working on the job meanwhile. If either read took more than five minutes, the server took the job back, and the same happened at every attempt. Update the workers to get this. No migration.
- The Mac worker no longer fills its memory while it confirms a large film. It kept every part it had read until the end, so it needed as much memory as the size of the film. It now keeps about 1 MB. No migration.
- A Linux worker that runs several jobs at once now holds each job's working space while it runs, as the Windows worker does. Two jobs that each fitted could together fill the disk. No migration.
- Windows and Linux workers no longer lose a finished file, or get stuck sending it, when the server turns it down for a moment. If the server was busy with the same file, for example during a clean-up, the worker sent the same part again and again without a pause, or threw the finished encode away at the very end. It now waits and tries again for up to five minutes. When waiting cannot help, it hands the job back at once. Update the workers to get this. No migration.
- A Windows or Linux worker that you stop or restart now hands back the job it was working on. The server used to hold that job for up to five minutes before anyone could have it. Now it can start again at once, on the same worker or another, and the stop is not counted as a failure of the file. If the server cannot be reached, the worker still stops in time. Update the workers to get this. No migration.
- A Linux worker that is short of working space no longer counts as having refused the file. Each time made the server wait longer before it offered that file to the worker again, and three workers in that position ended the offers to all workers for good. It now checks the same working space as the server and Windows worker (one and a half times the source instead of twice), and is offered a job that no longer fits again after ten minutes, as a Windows worker is. Update the worker to get this. No migration.
- Windows and Linux workers behind a reverse proxy keep their logs when the server restarts. They took the proxy's own "not found" answer for an answer from the server, so the waiting lines of a job were thrown away and the worker's own log was not sent again until the worker was restarted. Update the workers to get this. No migration.
- Fix workers refusing AV1 jobs from libraries with **Extra care for dark and flat areas** on (called **Stronger adaptive quantisation** before this release). The software AV1 encoder needs an option (`-svtav1-params`) that no worker accepted, so the job was handed back. Windows, Linux and Mac workers now accept exactly the value Optimisarr sends, and refuse any other. This needs worker protocol 19: the server no longer offers these jobs to an older worker, and its card says to update. Older workers keep all their other work. No migration.
- Fix quality measurement when the temporary or work folder has an apostrophe, comma, semicolon, square bracket or backslash in its path, for example a Mac home folder named `O'Brien`. FFmpeg reads the VMAF log path twice and could not open the log, so the measurement failed. The server, Windows and Linux now share one escaping rule for VMAF logs and image SSIM statistics, and the Mac sidecar follows the same rule for its measurements and its start-up VMAF check. Colons are also handled on the Mac now. No migration.
- Remote workers now respect each library's optimise window. Previously, worker claims ignored the window, so a library scheduled for overnight hours could still be encoded on a worker during the day. Workers now follow the same local-time window rule as this server: normal jobs wait until the library's window opens, a job already running on a worker finishes after the window closes, libraries with **Optimise automatically** off still run at any time, and previews and Personal quality check samples still ignore the window. While a library's window is closed, its queued jobs no longer show as waiting for a worker. **Upgrade note:** if you got used to workers running a scheduled library all day, its jobs now wait for its hours; to let it run around the clock again, open **Libraries → Configure → Schedule & replace** and set **When** to **Any time** (or widen the hours, or turn **Optimise automatically** off). No migration.
- Record who measured VMAF in every verification report. When a worker supplied the scores and the server ran the other checks, the report said only `verificationLocation: Server`, with the worker mentioned in the sampling text. `vmaf.measurementLocation` now says `Server` or `Worker`. It is empty when VMAF was skipped and in reports saved before this change. The [remote worker guide](docs/setup/remote-workers.md#what-you-trust-a-worker-with) now explains what a compromised worker can and cannot do, and [safe replacement](docs/operations/safe-replacement.md#who-checked-the-file-and-what-quarantine-is-for) explains why Quarantine is a way to recover and not proof that a file is good. No migration.
- Line up the handle of the **Audio bitrate** slider with the choices under it. At **Default** it sat half its own width too far right, and at **Custom** as far left.
- Pin every external GitHub Action to its exact commit and every base image in the `Dockerfile` to its exact multi-architecture digest, so neither can change under the same name. Dependabot keeps both current: it now refreshes the .NET 10 images instead of offering only .NET 11. The build no longer downloads a separate Dockerfile interpreter, and CI tests VMAF seeking with the same FFmpeg the image ships. New tests fail if a workflow, local action or Dockerfile names an action or image that is not pinned. No migration.
- Seek directly to sampled VMAF windows during local verification when the source and output are constant-frame-rate Matroska (`.mkv`) files with equal decoded frame counts and exact identical stored sorted video packet presentation timestamps (#671). Both inputs pass `-seek_timestamp 1 -ss` at half a frame before the window's first picture so seeks follow absolute stream timestamps independent of container `format.start_time` (covering audio-before-video layouts and AAC-primed MKVs across `ffprobe` 7.1 and `ffmpeg-vmaf` 9.1), and trim the exact same frame count as sequential decode. Each seek verifies both inputs' landed first-frame `pts_time` and falls back automatically to sequential decode from frame 0 on any landing mismatch (such as a wrong Cues entry), missing telemetry, timeout, decode failure, or gate miss (including CPU H.264 intra-refresh streams) so no candidate is ever rejected on an exact-seek score. Non-MKV files, VFR, VC-1, HDR, temporal reference filters, missing stored source PTS, and any mismatched or rounded timestamps stay on the existing sequential path. Proposed and benchmarked by [@ModestoHagney](https://github.com/ModestoHagney). No migration.
- Keep the GPU's count of the output's frames on Intel Quick Sync servers (#665). Intel's video driver library prints `libva info` lines when it starts, and verification treated them as decode errors, so it discarded a good GPU count and counted the output again on the CPU. On a two-hour 1080p film that repeat took 17 minutes 36 seconds. The count now asks the library to print only errors, and any other message still discards the count. Contributed by [ModestoHagney](https://github.com/ModestoHagney). No migration.
- Bound remote worker candidate uploads per lease and upload generation across both single-shot (`POST /api/workers/leases/{leaseId}/result`) and resumable (`PATCH /api/workers/leases/{leaseId}/result`) transfers. Each lease enforces a server-owned cumulative byte budget derived from its frozen job contract (`CandidateUploadBudget`), replacing unbounded `[DisableRequestSizeLimit]` with a finite 512 GiB route ceiling: size-saving jobs are bounded to the size gate plus 1% container headroom (4–64 MiB), while jobs with the size-saving gate disabled or disposable runs use a generous duration/resolution/frame-rate ceiling (or the finite ceiling when timing is unknown) so high-expansion compatibility and high-bitrate encodes succeed cleanly. Over-budget uploads (`413 Payload Too Large`) fail unsealed jobs, release the lease, and clean unreserved staging in one fenced transaction (while never disturbing already-sealed D3b5 completions, which return `409 worker.result.uploadChanged`). Remote claims (`/api/workers/claim`) enforce per-job staging headroom after subtracting active held-lease commitments and the configured free-space reserve (including when the reserve is zero), skipping oversized queued jobs for smaller ones that fit, recording throttled operator-visible worker problems that refresh while persisting and clear on recovery. Uploads check staging free space directly outside SQLite write transactions (`507 Insufficient Storage`, recording worker problems, crediting reclaimable unsealed partial bytes on single-shot retries, and releasing unsealed leases back to `Queued` via `CapacityUnavailable` with bounded non-blocking staging cleanup and exiting-upload orphan cleanup after consecutive refusals so both updated and already-deployed sidecars stop without looping). Uploads also enforce a per-read idle timeout (`408 Request Timeout`, flushing already-received resumable bytes and reporting Kestrel minimum transfer-rate timeouts accurately) while preserving D3b5 staging, seal, deduplication-reservation, and reserved-directory fences. No migration.
- Verify re-encoded videos without decoding the output twice to count its frames. The decode health check already decodes every frame of the output on the CPU, so verification now uses its total when it matches the source's. When the two differ, the output is counted again separately on the CPU, and that count decides. When the health check gives no total, the output is counted as before. On servers with 16 or more processors, the source's frames are also counted while the health check runs, and that count stops if the output fails the check. On a 28-thread server and a two-hour 1080p film, those two steps went from 31 minutes 52 seconds to 17 minutes 28. The source is still counted independently on the CPU, and every gate is unchanged. Remote workers are unchanged. Contributed by [ModestoHagney](https://github.com/ModestoHagney). No migration.
- Fix **Image quality** refusing ordinary photos it can measure. Two kinds came back as not supported, so a library that requires a limit refused them: a new JPEG made from a picture with no colour profile, which also stopped **Choose the quality for me** (called **Image quality first** before this release) from finding a quality for it, and photos that carry Apple's older Display P3 profile, as many iPhone photos do. Both are now measured. HDR, CMYK and damaged profiles are still refused. Workers carry their own copy of the tool, so update them too. No migration.
- Fix **Image quality** trusting a colour profile's label or checking only a handful of shades. A faulty or altered profile could hide heavy damage behind a short `cicp` colour tag (for example claiming linear colours beside sRGB curves), a nearly flat tone curve, or a curve that only looks right at the few points libjxl samples, letting a ruined picture score close to 100 and pass this check. The measuring tool now checks every embedded profile across all 256 8-bit levels, refuses profiles that flatten shades or declare HDR (PQ or HLG), and ignores non-HDR `cicp` tags during scoring so the real curves and primaries always decide (fixing tagged greyscale photos too). Ordinary SDR photos, including linear, Display P3, Adobe RGB, greyscale, and tagged profiles, keep measuring as before. Workers carry their own copy of the tool, so update them too. No migration.
- Fix the Mac crash report left behind by every picture the image quality check cannot measure, on a Mac worker or a Mac build of the server. The tool now ends normally, and the job shows the plain reason instead of a line about an uncaught exception. Which pictures are refused does not change. No migration.
- Fix `.ts` and `.m2ts` videos failing the **Picture retention** check every time. FFmpeg 7 and 8 print a transport stream's picture count twice, and verification could not read the answer, so it refused every such job and kept the original. Verification now accepts repeated lines when they all agree. Lines that disagree still count as no answer. Workers read a source's frame rate the same way, so a `.ts` source no longer falls back to 25 fps when they line up a VMAF measurement. Fixed on the server and the Windows, Linux and Mac workers; update the workers too. No migration.
- Fix **Exclude paths** doing nothing for music and photos. The page promises it for any file, but only videos were checked, so music and pictures in an excluded folder were converted anyway. Files that are already done stay as they are, and a waiting job in an excluded folder is now cancelled before it starts. **Minimum file size** is now shown only for libraries with video, because music (4 MB) and photos (200 KB) have a fixed size of their own. An empty box shows the number that applies, and clearing the box now really goes back to it. It used to save 0, so small videos were converted too. The library overview names the size that is really used instead of saying "All video files". No migration.
- Harden HTTP responses across the Optimisarr server and Linux sidecar web dashboard with `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`, `Permissions-Policy`, and a tested `Content-Security-Policy` (`script-src 'self'` without `'unsafe-inline'`, `connect-src 'self'`, `media-src 'self'`, `font-src 'self'`, `img-src 'self' data:`, `frame-ancestors 'none'`, `object-src 'none'`), including unhandled `500` error responses. Because `X-Frame-Options: DENY` and `frame-ancestors 'none'` disallow framing, embedding Optimisarr or the Linux sidecar inside third-party dashboard iframes is now blocked. The pre-paint theme boot script now loads from `/theme-boot.js` in both `index.html` and `sidecar.html`, and unauthenticated `/api/ready` failures return a generic `503` response while logging detailed causes server-side and reporting full structured readiness details (database, config/work/quarantine paths, and required tools) on admin-protected `/api/diagnostics`. No migration.
- Fix several remote-worker upload and integration import issues. Remote music and photo jobs in libraries with video saving percentages set no longer apply those video limits to their upload budget, size floor or staging space check, so valid results are no longer refused as too large; video re-encodes keep the same limits. A single-shot worker upload without a declared length that runs out of staging space partway through now counts toward the five-refusal cap and returns the job to the queue with a fresh timestamp, instead of clearing the count after the first chunk and holding the lease indefinitely. When a worker hands back an interrupted job, the server now removes its unfinished partial upload straight away instead of leaving it on disk, while still leaving sealed or reserved files alone. A worker that reports late about a job it no longer has can no longer put that job back in the queue, or mark it failed, while another worker is busy with it. Saving or importing an activity watcher, notification target or Sonarr/Radarr connection now refuses addresses containing embedded control characters such as tabs or line breaks so credentials in an address cannot slip past log redaction, while outer whitespace is still trimmed as before. Restoring a backup that changes an integration's provider at the same address without giving a new token or key now clears the stored secret and names the entry so you can enter it again. No migration.
- Move macOS sidecar capability probes out of the shared user `$TMPDIR` root into a dedicated `OptimisarrSidecar/capability-probe` directory beside `work` under Application Support, preventing unrelated `$TMPDIR` clutter (>4,096 entries) from tripping native scratch recovery's `ScanLimited` guard and avoiding macOS's periodic temp cleaner removing `.optimisarr-native/root.lock` (#713). Upgraded installs still perform a best-effort legacy sweep of `$TMPDIR` that pauses claims only if an old-version helper is actively busy, while the full fail-closed 4,096-entry guard remains active on Optimisarr's own scratch and capability-probe directories. No migration.
- The Mac worker no longer sends a whole film in one piece when the server restarts behind a reverse proxy just as the upload begins. It mistook the proxy's own "not found" page for a very old server, and an upload in one piece cannot carry on after a break. It now waits for the server and continues from what has already arrived. If the job was removed in the meantime, the Mac stops instead of sending the film anyway. No migration.
- The Mac worker no longer throws away a finished file when the server turns down a part of the upload. After a break in the connection the two could disagree about how much had arrived. The server said where to carry on, but the Mac took that for a lost job: it dropped the finished file and did not say so, and the server held the job for up to five minutes. It now asks again and continues from there. If the server is busy with the same file, for example during a clean-up, the Mac waits and tries again for a few minutes. When waiting cannot help, it hands the job back at once. No migration.
- The Mac worker now gives a job up five minutes after the server last confirmed it, which is as long as the server holds it. Every new step of the job, and handing it back, used to start the five minutes again, so the Mac could go on working, and keep its memory and disk space in use, for a job the server had already taken back. No migration.
- Quitting the Mac worker, unpairing it or putting the Mac to sleep now gives a running video job back to the server at once. That message never left the Mac, so the job stayed reserved for up to five minutes, and the Mac could refuse new work for as long after it woke or was paired again. Stopping does not count against the file, so the same Mac can take the job again straight away. If the server does not answer, the Mac waits only a few seconds, for audio and image jobs too. No migration.
- If the server offers the Mac worker a job that it is still busy stopping, and the Mac cannot hand the second offer back, it now says so and takes no new work for up to five minutes, because the server may still be holding that job for it. It used to ignore the failed hand-back. When the server answers that the job is no longer reserved, the Mac carries on at once. No migration.
- A reverse proxy's "not found" page during a server restart no longer makes the Mac worker throw away the job log lines it has yet to send, or stop sending its own log until the app is restarted. No migration.
- Importing a backup now applies the same rules as saving an activity watcher, a notification target or a Sonarr/Radarr connection in Settings. A backup with a bad address, Telegram chat or Telegram bot token used to import and then fail later. It is now refused before anything is changed, and the page lists each bad entry by its number and field instead of only saying the file is invalid. The rules for saving have not been tightened for these three, so every address and chat you could already save still imports. A backup with its tokens and keys removed keeps the ones already stored, including where they were blanked rather than left out, which used to wipe them. If a backup gives an entry a new address without a token or key, the stored one is now removed and the page names the entry to enter it for again. Before, it was kept and sent to the new address, so a backup from someone else could have collected it. A Telegram target keeps its bot token when only the chat changes, and changing a target's provider still drops the old token. A different service under a name you already use is added beside the saved entry instead of overwriting it, and the page says so. Watchers, targets or connections that share a name are now told apart by provider and then address. Before, restoring a backup could merge two of them and leave one's token on the other's address. One that still cannot be told apart is added as new, and the saved ones are left alone. Two libraries with the same folder, or an unknown work placement, are now refused with a reason. Before, a new folder listed twice or an unknown name ended in a server error, and an unknown number was saved. Logs also hide a user name without a password in an address, since some services take a token there. A backup with a whole section missing imports the rest instead of failing. Out of range general settings in a backup still import and read as their defaults, as before. The library API also refuses a numbered media type, rule profile, HDR handling or image resizing choice that does not exist, since a backup containing one could not be imported. No migration.
- Tidy small things on the library pages. A message about trimming silence now shows on the **Audio** page, which has both settings, and no longer leads to **Checks**. A mixed library that only cleans up tracks no longer lists checks for images it never touches. The schedule now says that files you queue yourself wait for the library's hours too, and **Only on workers** says that music with its silence trimmed can't go to a worker. Help opened by pointing at an icon closes with Escape. No migration.

## 0.2.32 - 2026-12-29

- Drop the three empty legacy diagnostic capture tables (`DiagnosticEvents`, `DiagnosticWorkerReceipts`, and `DiagnosticCaptureSessions`) and remove their unused EF Core entities now that 0.2.31 has shipped the replacement per-job and worker log files (#677). Rolling back one release to 0.2.31 continues to work; rolling back directly to 0.2.30 or earlier is no longer supported after this migration. Migration: `DropDiagnosticCaptureTables` (idempotent).
- Make it plain in first-run setup that the three presets aren't the only options. The small print under them is now a note as large as the presets, saying what **Libraries → ⋯ → Configure** adds after setup: cleaning up files without re-encoding them, removing audio and subtitle languages, one more preset and every individual setting. Thanks to [@SickProdigy](https://github.com/SickProdigy) for describing where setup lost them (#519). No migration.
- Tidy the About page. The language list is now one tab stop that the arrow keys move through, the space freed reads correctly in Polish, Russian and every other language, **Full version** is now **Exact version** so it can't be taken for a paid edition, and when a browser blocks **Copy diagnostics** the text appears already selected in a box you can close. If a language can't be loaded, the page now says so and keeps the current one. The credits now include [@snellejelle99](https://github.com/snellejelle99), and a test keeps them in step with this changelog. No migration.
- Give form fields and coloured notes a visible edge in high-contrast mode, where they had none, and make the sidebar version easy to tap on a phone. No migration.
- Add an About page under Settings (also opened from the sidebar version) with version, build commit, server reachability, diagnostics copy with HTTP fallback, live safety pipeline counts, detected tool versions, credits, links, and language switching. No migration.
- Translate the sidecar's own page (`web/src/Sidecar.svelte`) into every language the app ships: its ~130 strings (worker state, pairing form, in-flight job card, helper diagram, working storage, media hardware, recent work, footer) now live in a new `sidecar` namespace in the shared catalogue and are translated into all ten locales (`de`, `es`, `fr`, `it`, `ja`, `pl`, `pt`, `ru`, `vi`, `zh`), reusing the app's existing names for **Settings → Workers**, draining, candidates and the four job stages, sharing the app's theme labels instead of duplicating them, and letting each script end the revoke sentence with its own punctuation. Worker-state and stage copy is built from the catalogue in `sidecar-view.ts`, so a locale cannot ship a page with English left in it. No migration.

- Make the language selector searchable (matching endonyms, English names, locale codes, and diacritic-free queries) and add crisp inline SVG flags next to each language, with an explicit no-matches state and pinned search bar. No migration.
- Add Vietnamese (`vi`, **Tiếng Việt**) language support across the web interface, including the language selector, automatic browser locale detection and locale completeness checks. No migration.

## 0.2.31 - 2026-12-21

- Skip jobs whose post-verification auto-replace is already in progress during the periodic auto-replace reconciliation sweep, remove the redundant `already completed by another caller` debug log entry from job logs, and use compact icon buttons for **Copy** and **Download** in the log dialog. No migration.

- Replace native OS checkboxes, radio buttons, range sliders, and emoji-rendered table sort arrows across the web interface with custom theme-styled controls and inline SVG icons so iOS Safari, macOS, Windows, and Linux all match the active Optimisarr colour scheme and never render bright-blue colour emoji tiles for sort indicators. High-contrast (`forced-colors`) fallbacks are preserved. No migration.

- Calm the Dashboard and explain its figures. Each card (**Total space saved**, **In flight**, **Fleet**, **Saved per day**, **Recent results**) now has an information button beside its name that says what the card shows and what grey and colour mean in its bars; it opens on hover, focus, or tap, closes with Escape or a second tap, and stays inside the window on desktop and phones. Pointing at a bar with a mouse shows its own figures in words, such as "127 GB kept (grey) · 171 GB saved (colour)", "68% done (colour) · 32% to go (grey)", or "CPU 62% busy (lit) · 38% spare (grey)". **Total space saved** gains an **On disk** / **Freed** key under the Originals and Now bars, clearer **Saved in 7 days**, **Saved in 30 days** and **Avg saved per file** labels, and a visible **By library** heading with a **Share** column, and drops the peak label from its sparkline because **Saved per day** already names the busiest day. **In flight** no longer repeats a quality mode that its quality chip already names (for example "ICQ" beside "ICQ 24"), and **Fleet** hides its CPU and GPU column headings where each row already labels its meters. Polished English copy and all nine non-English translations (`de`, `es`, `fr`, `it`, `ja`, `pl`, `pt`, `ru`, `zh`) with consistent register, terminology, and placeholder parity. No migration.

- Audit and polish all eight existing non-English translations (`de`, `es`, `fr`, `it`, `ja`, `pt`, `ru`, `zh`): verify full key and placeholder parity against English, unify register and domain terminology (including formal/informal consistency in German and Spanish, Brazilian Portuguese phrasing in `pt`, and concise Dashboard, Queue, Quarantine, Worker, Appearance, and HEIC/SSIMULACRA2 labels), and fix machine-translated errors and split-sentence spacing across pages. No migration.

- Add full Polish (`pl`, **Polski**) language support across the web interface (`web/src/lib/i18n/pl.ts`), language selector, automatic browser locale detection (`pl` / `pl-*`), locale completeness checks, and unit and Playwright layout verification. No migration.

- Redesign the Dashboard around the work in hand. On a laptop, **Total space saved** and **Fleet** now form a rail beside **In flight**, **Saved per day** and **Recent results**, and decisions waiting on you sit beside the page title. The total compares **Originals** with **Now** on one scale. The first job in flight leads with its film frame, stage and progress, and shows encoding speed and time left only once the encoder has reported them. Fleet shows each machine's CPU and GPU as segmented meters. Recent results shows the latest five files and no longer lists the encoder or machine, which remain on each job's detail page. Phones stack the same cards in one column without sideways scrolling, down to 320px. No migration.

- Support HEIC/HEIF photos, EXIF-rotated JPEGs/WebPs/PNGs (orientations 1 through 8), Display P3 / SDR RGB ICC profiles, and up to 26-megapixel still images in SSIMULACRA2 perceptual image quality (`optimisarr-image-quality` and `ImagePerceptualQualityService`), fixing **Adaptive image quality** on modern iPhone photo libraries (#688). No migration.

- Animate the top-left Pulse header logo while working in both the macOS menu popover and the Windows tray monitor window (following the server's active colour scheme, light/dark appearance, and system reduced-motion preferences), and render a subtle frosted box-art backdrop behind the active job card on both sidecars using `GET /api/workers/leases/{leaseId}/artwork` with a soft live-frame fallback when no poster is available (omitted under reduced transparency / Windows High Contrast). Also raise the Windows monitor preview cap to 32 KiB and sample preview frames during quality measurement and verification for parity with macOS. No migration.

- Fix blank preview thumbnails during macOS sidecar quality measurement and verification: pass `-q:v 8` on video preview grabs, raise the per-frame preview cap from 8 KiB to 64 KiB so detailed 1080p frames are no longer dropped, sample frames periodically while the menu popover is open during libvmaf scoring and verification, and allow the active job subline (`Quality & verification · <encoder>`) to wrap cleanly onto two lines instead of middle-truncating. No migration.

- Enrich the Dashboard **Total space saved** card with a subtle theme-aware accent wash, 7-day and 30-day savings velocity with a mini sparkline, average saving per file, a clickable **Reclaimable** quarantine shortcut, and a per-library savings breakdown (`byLibrary` on `GET /api/stats`), while tightening **In flight** job rows so parallel encodes sit cleanly beside the summary without large empty voids. **Settings → Remote workers** now shows the **Remove** button on revoked sidecars once they hold no leases, and the macOS sidecar now uses the configured RAM disk for adaptive quality-search encodes whenever a candidate size limit fits in the shared memory budget (enforcing the budget and cleaning up each sample clip as it goes). No migration.

- Stream on-device operational logs from paired Linux, Windows, and macOS sidecars to the main server (`POST /api/workers/log`), stored with automatic rotation, deduplication, secret filtering, and retention alongside the server log. View, filter, search, copy, or download any worker's operational log from **Settings → Workers** or **Settings → System → Logging** (`GET /api/workers/{id}/log` and `/entries`). No migration.

- Clarify in library **What happens to files** settings that saving optimised outputs to another folder leaves originals untouched and sends nothing to Quarantine, and add a side-by-side **Compare** panel on **Job details** for completed save-elsewhere jobs whose saved output still exists in its target folder. No migration.

- Add **Sort** (Queue order, Newest finished, Newest queued, Biggest saving, Largest file), **Search**, and **Library** filter controls to Queue, with **Completed** and **Failed** defaulting to **Newest finished** so recently finished jobs appear immediately at the top. Quarantine review pages now include the **Job log** card with an **Open log** button and a **View job details** link, and completed job detail pages link directly to **Review in Quarantine** when a replacement record exists. No migration.

- Choose **Green** or **Blue** alongside the default **Pulse** in **Settings → System → Appearance**. The colour scheme persists on the server and syncs across browsers and paired Linux, Windows, and macOS sidecars, updating the web UI, browser tab favicon, Windows tray icon and monitor window, and macOS menu-bar icon, app icon, and popover in light and dark mode. Colour-blind mode remains local to each browser. No migration.

- Fix tiled HEIC/HEIF photos being silently cropped to a single tile and EXIF-rotated portrait photos failing dimension verification. `MediaProbeService` now inspects `stream_groups` for HEIF `Tile Grid` dimensions and applies quarter-turn Display Matrix orientation swaps (from Tile Grid side data or decoded still-frame headers) so still images record their true display geometry. Tiled still images now route through FFmpeg's stream-group filtergraph (`[0:g:N]`) across encoding, downscaling, SSIM verification, blind-calibration references, and thumbnails using the bundled FFmpeg 9.1 static toolchain (with `ffprobe-vmaf` shipped alongside `ffmpeg-vmaf` in Docker), so full-resolution rotated HEICs and EXIF-rotated JPEGs encode upright and pass dimension and SSIM checks cleanly while older decoders fail closed rather than passing a single tile. No migration.

- Lift NVIDIA NVENC's hidden default bitrate ceiling on uncapped constant-quality encodes (`-rc vbr -cq <Q> -b:v 0`) by passing an explicit high `-maxrate 500000k` whenever the library has not configured a maximum bitrate (#666). Previously, omitting `-maxrate` caused NVENC to enforce an internal ~10-12 Mbps cap on complex or grainy titles so adaptive quality candidates (such as CQ 17 and CQ 11) and quality retries produced identical output sizes and VMAF scores. Libraries with an explicit **Maximum bitrate** setting continue to use their configured `-maxrate` and `-bufsize` unchanged. Reported by [skeketo](https://github.com/skeketo). No migration.

- Speed up Queue, Dashboard, and detail views by caching and downscaling oversized artwork on the server and reducing redundant background polling. Poster, playback, and backdrop images larger than 64 KB are now downscaled on the server to display resolution and cached in a bounded in-memory thumbnail cache (sharing one cached poster across episodes of the same show and coalescing cold Radarr/Sonarr library lookups), while cached film frames and active playback stills send short private `Cache-Control` headers so browsers stop re-downloading megabyte images on every view. The Queue page now polls only lightweight queue status on its 10-second timer while live SignalR updates are connected instead of reloading the full job list, and job detail views skip redundant log-summary re-fetches when the job has not changed. No migration.

- Every job now writes its own readable log file from the start across all attempts on the server and protocol 17 Windows, macOS, and Linux workers, with **Normal** and **Verbose** levels, automatic retention, and secret filtering. Open any job's log from Queue (or the server log from **Settings → System → Logging**), filter to problems, search, follow live, copy, or download as text or JSON, with **Hide file names** applying across the view, copy, and download together. Each logging setting (`OPTIMISARR_LOG_LEVEL`, `OPTIMISARR_LOG_DIR`, `OPTIMISARR_LOG_KEEP_DAYS`, `OPTIMISARR_LOG_MAX_MB`) and the remote-workers switch (`OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS`) can be changed in Settings unless locked by its environment variable. Diagnostic capture and the worker "Export local diagnostics" actions have been removed; `GET /api/diagnostics` remains and now reads recent failed job logs from the job log files (with fallback to legacy `ProcessLog` for pre-upgrade jobs). **Upgrade note:** saved diagnostic captures are deleted on upgrade (download any you want to keep before upgrading); their three empty tables stay intact for one release cycle so rolling back one version does not break worker check-ins (#677). Migration: `ClearDiagnosticCaptures` (idempotent).

- Queue jobs and Inventory files now open as dedicated detail pages with one shared breadcrumb trail (matching Quarantine), keeping dialogs for focused overlays like the log viewer. The Dashboard Fleet card now shows OS icons, live machine activity, and a single **Issues** popover for worker problems, and active processing cards show tasteful cached film frames behind the card at the encode's current position. No migration.

- Success ticks and the bars shown while a file is measured or verified now use the Pulse violet in the web app and all three sidecars. They were still blue, which clashed with the violet stage name beside them. Every tick keeps its check mark and words, so nothing relies on colour alone. Installed sidecars change when you update them. No migration.

- Deleting a library now stops its unfinished jobs and discards their files in `/work`. They were previously left behind, and only a server restart at least a week later could clear them. A library that has replaced files can now be deleted once none of its originals can still be restored; before, the request always failed with a server error. While originals are still in Quarantine, the library is kept and the message says how many to approve or restore first. No migration.

- The replacement confirmation now says how long the original is kept, or that replacing cannot be undone. It previously promised a rollback at any time, even when Quarantine was set to delete originals after a number of days. One slow or failed answer no longer holds up the rest of the dashboard: a failed first load offers **Try again**, and history that cannot be read says so. The phone menu keeps keyboard focus while it is open and is skipped while closed, more phone controls are 44px tall, errors are announced once, and the selected **Quick jump** option is visible in high contrast. The Linux worker page no longer flashes **Cannot reach this sidecar** during a refresh. No migration.

- Pages now hold still while they load. The status strip keeps its height, and the Dashboard, Queue and Quarantine draw their panels together instead of rearranging as each answer arrives. The Dashboard also asks for its figures at once rather than one after another, and no longer shows **Needs attention** before the first health check has answered. No migration.

- Pulse highlights now carry through navigation, filters, file previews and the worker panels on Mac, Windows and Linux. Colour-blind mode underlines selected filters and tabs, outlines choices and distinguishes warnings from errors with dashed and solid outlines. Quality Lab marks recommendations with a star. The Queue’s **Remove** button is easier to read in dark mode. No migration.

- The dashboard now highlights reclaimed space consistently across the lifetime total, last finished file and recent results. The daily chart uses Pulse colours and keeps the average label clear of the bars. Colour-blind mode uses a solid chart and striped savings. Tap a day to inspect it, or tap **Last problem** to read a worker’s full message. Offline machines no longer show old load readings on the dashboard or in Settings. No migration.

- Pulse is now the application icon across the web app, sidecars and installation artwork. Violet highlights actions such as **Save**. The colour band shows encoding progress, violet also marks verification and successful results, gold indicates pauses and warnings, and raspberry flags errors. **Settings → System → Appearance → Colour-blind mode** adds striped encoding bars, heavier outlines and distinct stage markers in this browser. Older saved icon choices are accepted automatically. Already installed sidecars keep their bundled artwork until updated. No migration.

- Update the bundled Windows and macOS sidecar ExifTool pin from 13.55 to 13.69 (updating its SourceForge Windows archive SHA-256, GitHub source commit SHA, macOS metadata tarball SHA-256, and installer smoke test) after SourceForge removed the archived 13.55 Windows zip. No migration.

- Fix adaptive quality search falling back to raw library quality with `FileCleanupDeferredException` and stranding `.optimisarr-owner` scratch directories whenever an unrelated file is being replaced concurrently (#666). `OwnedScratchWorkspace` and `QueueOutputCleanup` now acquire per-media/path scoped claims via `FileMutationGuard.TryAcquireScopedAsync` instead of the global exclusive recursive-cleanup lock, while keeping full same-media, global recursive-cleanup, and deduplication safety checks intact. `OwnedScratchWorkspace.DisposeAsync` now prunes empty parent work directories after cleanup, and `StartupWorkRecovery` reclaims previously stranded `.optimisarr-owner` scratch workspaces belonging to terminal jobs and prunes their empty `/work/<mediaFileId>` folders. Reported by [skeketo](https://github.com/skeketo). No migration.

- Allow retrying or removing a failed or cancelled job when another job shares its `WorkOutputPath` and the work file no longer exists on disk, or when the sibling row is `Cancelled` or `Completed` without a held lease (#657). Previously, two jobs for the same file that retained the same deterministic `/work` path mutually blocked each other with HTTP 409 `job.workCleanupFailed` even when `/work` was empty. Active or failed sibling rows still protect existing files on disk, and shared directories are still kept from pruning while referenced. No migration.

- Count the output's frames for verification on the GPU when a local server job already decodes there, while the source is counted on the CPU at the same time (#663). A server job whose encoder runs on Intel Quick Sync (QSV), VA-API, or NVIDIA (NVENC) with hardware decode now counts the output with the server's FFmpeg on that GPU (with `-xerror`, demux timebase passthrough, QSV/VA-API extra hardware frames, bounded stderr checking, and a 5-minute progress stall watchdog). The source stays on the CPU because it is the independent reference: a GPU decoder that dropped pictures during the encode could drop the same ones while counting. If the GPU count fails, reports decode errors, stalls, drops or duplicates frames, or reports no positive total, the CPU `ffprobe` count runs as before. CPU-only jobs and software-decode retries stay sequential on the CPU, and remote worker deliveries never apply a worker's GPU family to server-side verification. Contributed by [ModestoHagney](https://github.com/ModestoHagney). No migration.

- Update web development dependencies (`@playwright/test` 1.66.0, `@types/node` 26.6.12, `vite` 8.4.2) and keep sticky action bars 1px clear of the scrollport bottom so Chromium's integer sticky-offset snapping does not clip the bottom edge when content above ends on a subpixel. No migration.

- Fix large-file replacements losing their verified output and staying stuck in **Ready to replace** when an HTTP request times out or disconnects mid-verification (#657). Manual replacement, below-target acceptance, bulk replace, and rollback endpoints now follow server shutdown (`ApplicationStopping`) instead of HTTP `RequestAborted`, so a reverse-proxy timeout or closed browser tab cannot interrupt an in-flight replacement. Fixed `FileMover.CanMoveAtomically` probing with distinct filenames so cross-filesystem staging actually runs and keeps the verified work copy intact until commit. On non-staged rollbacks after the output moved into place, Optimisarr now moves the verified output back to `/work` instead of deleting it (falling back to deleting only if `/work` cannot accept it so original restoration is never blocked), and transitions any `ReadyToReplace` job whose verified output is missing to a retryable `Failed` state. Reported by [skeketo](https://github.com/skeketo). No migration.

- Update the Windows worker MSI's bundled .NET and Windows Desktop runtimes to 10.0.16 and align the server and sidecar Microsoft NuGet packages to the December 2026 10.0.16 servicing release. No migration.

- Group the macOS worker's **Jobs at once** (1 to 4) control with its work-location settings inside **Preferences** so the Activity panel stays focused on live jobs and matches the Windows Preferences layout. No migration.

- Configure the Windows worker's work folder and concurrent job limit (1 to 4) directly from the tray app without editing files or environment variables by hand. Open **Preferences** and choose **Change work folder & jobs…** (or **Work folder & jobs… (administrator)** from the tray menu) to pick a local folder and job limit, write administrator-locked `work-location` and `concurrency` files under `%ProgramData%\Optimisarr\Sidecar`, restart the service, and report back what the restarted worker actually accepted (or why a setting was refused). The service reads `%ProgramData%\Optimisarr\Sidecar\concurrency` with the same single-handle owner, access-list, and link checks as `work-location`, taking precedence over `OPTIMISARR_SIDECAR_CONCURRENCY`. Inspired by and carried over from [gnolnos](https://github.com/gnolnos) in [#603](https://github.com/Jellman86/optimisarr/pull/603). No migration.

## 0.2.30 - 2026-12-11

- Detect black bars in 10-bit and 12-bit video, such as HDR or 10-bit HEVC (#644). FFmpeg's `cropdetect` now receives the black threshold as a fraction of the pixel range. New jobs with **Remove black bars** enabled use a threshold matched to the video's bit depth. Thanks to [maxs-rose](https://github.com/maxs-rose) for reproducing the issue and identifying the threshold that led to the fix. No migration.

- Verify eligible 12-bit HEVC outputs when FFprobe reports the profile as `Rext`. The decoded pixel format must confirm 12-bit output, and chroma and the other verification checks still apply. No migration.

- Build the macOS worker with .NET 10.0.16. That runtime's `libclrgc.dylib` carries a Microsoft signature whose signing time is 182 seconds after its own secure timestamp, and macOS 15's `codesign` refused to re-sign it, so the macOS worker could not be packaged. Each bundled binary's upstream signature is now removed just before Optimisarr signs it, which leaves the final signature unchanged. No migration.

- Measure images on a Windows worker when the sample's path is 260 characters or longer. The bundled SSIMULACRA2 tool could not open such a path, so with a long custom work folder the image quality search stopped and used the library's own quality setting. Final verification still ran and no original was at risk. The default `C:\OptimisarrWork` folder is short enough that it was not affected. The audio tool already handled long paths. No migration.

- Update the web tooling's WebSocket dependency `ws` to 7.5.14 (#643).

- Expand release verification to cover black-bar cropping, preview and calibration on the physical worker fleet, and both server and strict worker verification. Generate edited FLAC fixtures at a fresh path so the test container can open them on shared filesystems.

## 0.2.29 - 2026-12-05

- Fix three false encode and verification failures. The decode stall watchdog now also counts advancing `frame=` lines, so a Matroska file whose `out_time` stays at zero (such as one with an embedded cover image) is no longer cut off. An encode with `-xerror` under hardware decode that aborts on a backward timestamp in a copied audio stream is retried with software decode. A source AVI that declares a start time of zero while leading padding delays its first packet no longer triggers a false A/V sync drift failure, including when verified on a macOS worker. No migration. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#636](https://github.com/Jellman86/optimisarr/pull/636).

- Avoid re-hashing settled files in full after a same-filesystem replacement rename. A rename advances a file's change time, so the original moving into quarantine and a settled output moving into place were previously read in full again afterwards. Optimisarr now carries a settled proof locally across a same-filesystem rename when the file's atomic identity, size, and modification time are unchanged; a newly staged cross-filesystem copy, any write, a copy, or a file changed within the last two seconds is still read in full. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#633](https://github.com/Jellman86/optimisarr/pull/633). No migration.

- Keep the library path filled while a cross-filesystem replacement copies the new file. When the work folder and the library sit on different filesystems and the library folder supports atomic rename, the verified output is copied and verified beside the original as a hidden `.optimisarr-incoming-<job>.partial` file before moving the original, so Plex or Sonarr do not see the title missing while the copy runs. The original is re-checked before moving, the work output is kept until the replacement is verified and committed, and any staged copy left by a failure or crash is discarded. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#632](https://github.com/Jellman86/optimisarr/pull/632). No migration.

- Fall back to software decoding when a remote worker's GPU refuses to decode a source. Some files, for example a 720x576 H.264 DVD rip under NVDEC (`cuvidCreateDecoder` invalid argument), cannot be decoded by the worker's hardware decoder and previously failed repeatedly on handback. When a worker reports a hardware-decode setup refusal on a hardware-decoded lease, the server now archives the failed attempt and marks the job to decode in software on its next claim while keeping the worker's hardware encoder. This works across Windows, Linux, and macOS workers without updating existing workers. No migration. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#638](https://github.com/Jellman86/optimisarr/pull/638).

- Make the Queue much lighter on large libraries. `GET /api/jobs` no longer sends the verification report, FFmpeg arguments, attempt history and search evidence of waiting, finished and cancelled jobs; add `?full=true` for the old output. The new `GET /api/jobs/{id}` returns one job in full, and the job details read it when a row omits those fields. JSON, scripts, styles and pages are now sent compressed (Brotli or gzip) over HTTP (and behind a reverse proxy), and live changes that arrive together share one refresh. No migration. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#634](https://github.com/Jellman86/optimisarr/pull/634).

- Stop worker claims from timing out behind a running automatic replacement (#620). Automatic replacements and worker claim commits previously shared one exclusive lock with pause transitions, so hashing a multi-gigabyte file blocked every worker's 30-second claim request. Automatic actions now exclude only pause transitions, while replacements stay serialized among themselves, worker claim commits serialize on their own short lock (avoiding SQLite write-upgrade contention), and a pause still waits for all in-flight actions. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#639](https://github.com/Jellman86/optimisarr/pull/639). No migration.

- Move files on the same filesystem without copying on Linux filesystems that reject `RENAME_NOREPLACE`. Unraid user shares (shfs, FUSE) answer that call with `EINVAL`, turning same-filesystem moves (quarantining originals, placing outputs, rollbacks, and duplicate moves) into full copies. Optimisarr now falls back to a hard link followed by removing the old name: the link never replaces an existing file, the data stays on its disk, and if removing the old name fails the new link is removed only while it still refers to the same file (reporting any cleanup error). Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#631](https://github.com/Jellman86/optimisarr/pull/631). No migration.

- Decode uncommon video codecs such as XviD and DivX (MPEG-4 Part 2) in software on this server instead of attempting hardware decoding first. Most local GPUs cannot decode those formats in hardware, leaving frames in system memory where a hardware-decode encode fails or wastes a first attempt. Local hardware decoding now applies only to common hardware-decodable codecs (`h264`, `hevc`, `av1`, `vp8`, `vp9`, `mpeg2video`, `vc1`, `wmv3`, `mjpeg`), while remote workers keep their own proved decoder choices. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#637](https://github.com/Jellman86/optimisarr/pull/637). No migration.

- Stop the decode check from holding seconds of uncompressed frames in memory. FFmpeg's null muxer buffered up to ten seconds of decoded 4K pictures when a file's video and audio packets sit far apart, which can run to several GiB. The check now passes `-max_interleave_delta 1`, so every checked picture is dropped at once on the server and all workers. Contributed by [Sonnyvitus](https://github.com/Sonnyvitus) in [#635](https://github.com/Jellman86/optimisarr/pull/635). No migration.

- Keep an MP4, M4V or MOV video's own tags and cover art when it is re-encoded, remuxed or cleaned of tracks into MP4 or MOV (#598). Until now FFmpeg rewrote every tag as a QuickTime key, which Apple's apps and iTunes-style taggers such as Subler may not read, and dropped the cover art, so these files were skipped. Now FFmpeg writes no tags, and once the new file exists the server copies the original's in, byte for byte: every iTunes item (title, description, show, season and episode, media kind, HD flag, ratings and other freeform items) and the cover art, plus Apple camera tags such as make, model and location, and the rest of the file's user data, such as QuickTime text tags, a Windows `Xtra` box, 3GPP tags and a camera's own boxes. Only the encoder name and Optimisarr's marker are new. This also happens for work done on a worker, on the server before the result is checked. A new **Movie tags** check compares both files' tags box by box and keeps the original if anything was lost, changed or added; **Embedded artwork** still checks the cover. The tags are read when a file is probed and again before its job starts, so a file whose tags can't be copied exactly, that has more pictures marked as cover art than its tags hold (such as Subler's chapter pictures), or whose cover art is stored ahead of its video is decided before any work: with cover art it is skipped with the reason, and without it its tags are written by FFmpeg as before, so a file that was optimised before still is. An MP4-family file whose cover art used to be skipped is otherwise offered again; one going into Matroska, including an MP4 whose copied TrueHD or LPCM audio or picture subtitles move it into Matroska, or a non-MP4 file with cover art, is still skipped, with the reason *Embedded cover art — only an MP4, M4V or MOV re-encoded into MP4 or MOV can keep it*. Remote-worker protocol is unchanged. Existing files are checked at their next probe or job. Migration: adds `MediaFiles.Mp4TagRefusal` (empty for existing files).

- Make AV1 encoding through VA-API follow the library's quality (#605). FFmpeg's `av1_vaapi` encoder has no `-qp` option, so it ignored the quality Optimisarr sent and encoded every file at its own default. On an Intel Arc GPU, a 24 MB test clip came out at 47 MB whatever the setting, so many results were refused for being too large, and quality retries and the adaptive quality search changed nothing. Optimisarr now sends the quality as `-global_quality` on AV1's 0–255 scale, four steps per quality step, the same mapping SVT-AV1 uses for its own CRF. Measured on two 1080p clips with Intel's GPU, output size and VMAF now follow the setting and land close to SVT-AV1. Jobs show this control as **AV1-Q**. A job that picked its quality with the adaptive search before this fix may have chosen a poor value, because every candidate came out the same; retrying it from the queue starts a fresh search. HEVC and H.264 through VA-API are unchanged, and older workers need no update. AMD's VA-API AV1 encoder takes the same option but was not tested. No migration.

- Add an Unraid template for the Linux worker, `unraid/optimisarr-sidecar.xml`, so a second Unraid server can run one without writing a Compose file. It uses the `:latest` sidecar image, keeps its pairing key in `/config` and its job copies in `/work`, in separate `appdata` folders so a backup of the config leaves job copies out, and has fields for the worker name, jobs at once, the optional server address and pairing code (masked, shipped empty), and an encoder restriction. The template check now validates it too, including that every variable it sets is one the worker reads and that the sidecar image still uses the template's port, folders and pairing page. The Linux worker guide and the Unraid guide explain how to install it. Contributed by [gnolnos](https://github.com/gnolnos) (#617). No migration.

- Update the FFmpeg that measures VMAF, in the server and Linux worker images, to 9.1 (#622). It still embeds libvmaf 3.2.1 and the thresholds are unchanged, but decoding and scaling before the measurement now come from FFmpeg 9.1 (dav1d 1.5.5 for AV1), so a score can differ very slightly; the acceptance VMAF check passed with it. Also updates Microsoft.OpenApi to 2.13.1 (#561), and Svelte, Vite and other web build tools to their latest minor or patch releases (#623). No migration.

- Count frames for verification on four decode threads (#626). ffprobe decoded the whole source and output on a single thread, so on a 30-minute 1080p H.264 episode counting both took about 21 minutes; with four threads it took about 8 and found the same 42,965 frames. The server and the Windows and Linux workers use the same command; the macOS worker is unchanged. Contributed by [ModestoHagney](https://github.com/ModestoHagney). No migration.

- Trim silence from many more MP3s without converting them, keeping their own tags (#595). With **Also trim files that aren't converted** on, an MP3 used to be left alone whenever FFmpeg would have rewritten its tags: comments, lyrics, ratings, play counts, MusicBrainz IDs, URL frames, a numeric genre such as `(17)`, a frame that appears twice, text in an old code page such as CP1251, a second ID3v2 tag, or an ID3v1 tag next to the ID3v2 one. FFmpeg now writes the trimmed audio with no tags at all, and Optimisarr puts the original file's own ID3v2 tag (or both, when there are two in a row) back in front of it and its ID3v1 tag behind it, so those files are now trimmed. Each kept frame is copied exactly, the ID3 version stays the same, and the tag keeps its size by using its padding when there's room. In an older ID3v2.3 tag that uses unsynchronisation, the encoding is rewritten in its shortest form, which can drop a redundant byte without changing any value. Only `TLEN` and the iTunes `iTunSMPB` gapless figures are left out, because they describe the untrimmed length, and Optimisarr's marker is added. The cover art comes back with the tag. The **Tags kept unchanged** check still reads both files and fails the job, keeping the original, if anything else is lost, changed or added; an MP3's own encoder name now has to match too. Still left alone, with the reason in Candidates: an MP3 with synchronised lyrics, chapters or another frame that points at a moment or position in the audio (`SYLT`, `ETCO`, `SYTC`, `MLLT`, `POSS`, `CHAP`, `CTOC`, `ASPI`, `SEEK`, `RBUF`), which a trim would move; an ID3v2 extended header with a checksum or tag restrictions; and, as before, APE, Lyrics3 or enhanced ID3v1 tags and compressed or encrypted frames. A file refused before this update keeps its old reason until the file changes or you select it and choose **Re-probe**. FLAC, Opus and WAV trims are unchanged, and trimmed files are still made on this server, never on a remote worker. Requested by [Blorti](https://github.com/Blorti). No migration.

## 0.2.28 - 2026-11-29

- Skip a video with embedded cover art before rewriting it (#598). Neither a re-encode nor a stream copy can keep cover art yet: MP4 output leaves it out, and Matroska output turns it into an ordinary video track. So the new **Embedded artwork** check would refuse every such result after the work was done, and three refusals would exclude the file. A video library now leaves these files untouched with the reason *Embedded cover art — a re-encode can't keep it yet* (or *copying the file can't keep it yet* for remux and Track cleanup); a job already queued for one is skipped when it starts. No migration.

- Keep inventory and jobs when a library's storage becomes unavailable (#616). Scans leave those entries alone when the library folder is missing, unreadable, or left empty by a dropped share. This also covers a missing episode behind an empty subfolder, even when other parts of the library still scan. The scan says which folders to check. Local jobs and delivered worker results report the outage without counting it towards auto-excluding the file.

- Recover from an inventory path collision during a replacement or rollback (#589). A scan or import could record the newly moved file before the operation saved its own inventory row, causing the operation and every subsequent startup to hit the same database error. Recovery now reconciles a duplicate row with no history. A path owned by another file with history blocks a new move, or triggers restoration of the original during interrupted replacement recovery. If recovery cannot finish an operation, it logs the pending record and lets the server start.

- Keep the original when video output drops embedded cover art (#598). Verification now checks that the output has at least as many pictures marked as cover art as the original. A cover copied as an ordinary video stream fails that check. An older job whose inventory records video cover art needs a retry if its verification report lacks the artwork check. Preserving native iTunes-style tag layout is tracked separately within #598.

- Skip a file that Sonarr, Radarr or another media manager replaced while its job waited, instead of failing it (#610). If the file has gone when its job starts but its library folder is still there, the job is now skipped with the reason *The file is no longer there. A media manager may have upgraded or renamed it; the new file is picked up by the next scan or import.*, and no failure notification is sent. This replaces the raw "Fresh source probe … failed: File does not exist" error. Workers are no longer offered such a job, and a result a worker sends back for a file that has since gone is skipped before it is checked, so it can never replace anything. A search a worker is running for a file that goes is stopped rather than answered with an error. If the library folder itself is missing, empty or can't be read, for example because a network share dropped, the job still fails and names the folder to check; a job waiting for a worker stays queued until the folder is back. No migration.

- Make Mac-encoded video much smaller at the same quality setting (#612). With **Keyframe interval** left at **Encoder default**, Apple VideoToolbox put a keyframe every 12 frames, about two a second, because FFmpeg gives it no default of its own. It now puts them 250 frames apart, in line with FFmpeg's defaults for NVIDIA and AMD. On a 1080p test clip that made the file about 38% smaller for under one VMAF point. A library's own keyframe interval still wins, and other encoders are unchanged. Adaptive VMAF libraries adjust by themselves, because their test encodes use the same spacing, and every result still goes through the same checks. The docs now say that VideoToolbox puts keyframes only at the interval, not at scene cuts. A Mac worker older than protocol 15 is no longer given VideoToolbox work and uses its other encoders instead; its card says it needs an update. The keyframe help in the library settings says the same in every language. Remote-worker protocol is unchanged. No migration.

- Name the account that owns a refused Windows work folder (#611). When the Windows worker won't use its work folder because an ordinary account owns it, the message now names that account, such as `PICARD\scott (S-1-5-21-…-1001)`, instead of giving only its security ID. The ID is still shown alone if Windows can't name the account. The message is also logged once at start-up instead of twice in different words. Which folders are trusted is unchanged. No migration.

## 0.2.27 - 2026-11-27

- Move a Windows worker's working files off the system drive, including onto a RAM drive. Each job downloads its source and writes its candidate under `C:\OptimisarrWork` by default. An administrator can now set another folder in a one-line `work-location` file in `%ProgramData%\Optimisarr\Sidecar`, which upgrades and uninstalls keep, or with the machine-wide `OPTIMISARR_SIDECAR_WORK` variable the Linux worker also reads; the file wins, and either takes effect when the service restarts. Existing installations keep their current folder until one is set. The folder must be a full path on a local drive, not a drive root, network share or quoted path, and the service trusts the file only when Administrators or SYSTEM own it and no other account can change it, because it decides where a LocalSystem service creates and deletes folders. A setting that cannot be used stops the worker taking jobs instead of falling back to `C:`: it stays connected, reports no free working space, and the Event Log entry written at start says what is wrong. That entry otherwise names the folder in use, where the setting came from, and whether Windows reports its volume as a RAM disk. **The work folder is now for SYSTEM and Administrators only.** Windows lets any signed-in account create folders at a drive's root and change what lies beneath, so before this any of them could replace the work folder, or a job's folder inside it, with a junction and have the service write and delete elsewhere with SYSTEM's rights; that applied to the existing `C:\OptimisarrWork` too. The service now creates the work folder with only SYSTEM and Administrators allowed and nothing inherited from the drive. An existing folder that other accounts can change, owned by SYSTEM or Administrators and holding only the worker's own leftovers (`.optimisarr-native`, `job-*`, `native-*`), as every existing `C:\OptimisarrWork` does, is rebuilt when the service starts, with an Event Log note: the leftovers and the folder are deleted without following any link, and the folder is created again locked. Resetting only its access would leave everything inside open to other accounts, and keep working any handle one of them already held on it. A folder that also holds anyone else's files is refused and left untouched, with the files named; a folder another account owns is refused with the `icacls` commands that fix it; so are a folder reached through a junction, symbolic link or mounted folder, and a folder on a FAT32 or exFAT drive, which cannot be protected against other accounts changing a job's files, the VMAF log included, unless the machine-wide `OPTIMISARR_SIDECAR_WORK_ALLOW_UNPROTECTED=1` accepts that risk. While it runs it holds the work folder and the folders above it open so none can be renamed or replaced, opens each of them inside the one before rather than by name, and keeps a `.optimisarr-work-folder` file open inside the work folder so it is never empty, because an empty folder can be turned into a junction in place; it checks the folder again before every check-in and every job. Each job's folder is created only where nothing exists; a plain folder an earlier run left, that no other account can change, is cleared first, listing and opening everything inside it through the folder's own handle so that nothing turned into a link part-way through is followed, and anything else hands the job back. The worker's own native-workspace folder and files are checked for an owner and writers it trusts before each use. A pairing prompt run before the service has first started now says the work folder will be created when the service starts. A work-location file another program holds open is retried briefly and then reported, with no work taken. A refused folder means no working space and no job slots are offered. The work-location file is now checked on the same handle it is read through, and refused if it is a link, has a second hard link, or grants any other account more than read access; the path may not name a device such as `NUL` or `COM1` or exceed 200 characters; and pairing reads `OPTIMISARR_SIDECAR_WORK` from the machine's environment, as the service does, never the user's. Quality-first audio and image work needs a service restart after a RAM drive is remounted. To work in memory, mount a RAM drive with a tool such as ImDisk and point the work location at it; the drive's size limits the jobs the worker is offered, as a sized tmpfs does on Linux. A missing RAM drive, for example after a restart before it is remounted, means no jobs until it is back, never work on another drive. The installer tests now check that an upgrade keeps the file, and that after install and start the work folder is owned by Administrators or SYSTEM and open only to them. Remote-worker protocol is unchanged. Contributed by [gnolnos](https://github.com/gnolnos); the maintainers made an unusable setting stop work rather than fall back, added the path and file-access checks, the start-up entry and the upgrade check, and made the tests run on Linux as well as Windows. Neither the RAM-drive path, the file-access checks nor the work-folder protection have been run on Windows hardware yet; the Windows-only tests that cover the access lists and junctions run in the Windows test suite. No migration.

- Show GPU load on Windows workers with AMD or Intel graphics, and let a Windows worker run more than one job at a time. The Windows sidecar now reads GPU load from the Windows `GPU Engine` performance counters, the source Task Manager uses, so an AMD or Intel GPU no longer shows no GPU load while AMF or Quick Sync encodes. The figure is the busiest encode, decode, video-processing, 3D, compute or copy engine on any GPU in the machine, adding together every program using that engine; it is read in the background every five seconds while the worker is checking in or the tray is open, so the tray and check-ins never wait for it, and it shows a dash when it cannot be read or is more than fifteen seconds old. A worker that reports CPU load without GPU load now shows no GPU load on the server, instead of the last GPU figure it managed to read. On NVIDIA machines the counters are now used too, so the figure matches Task Manager rather than `nvidia-smi`'s utilisation and can differ from before, especially during NVENC encoding; `nvidia-smi` is still used where the counters are unavailable. GPU load is only displayed and does not affect which jobs a worker gets. A Windows worker still takes one job at a time unless the machine-wide `OPTIMISARR_SIDECAR_CONCURRENCY` is set to a whole number from 1 to 4; any other value is ignored with an Event Log warning. Older NVIDIA consumer drivers cap simultaneous NVENC encodes, so keep the number within what the driver allows. A worker now takes at most one new job per check-in, so each job is offered against free space that already counts the jobs started before it; this applies to Linux sidecars too. With more than one job allowed, each job holds its working-space estimate until it finishes, and a job that fits on its own but not beside the others is handed back to the server without being fetched, with the reason: other running jobs, too little free space, space that could not be read, or a job of unknown size. Jobs are not assigned to a particular GPU. No protocol change: workers already report their job slots and GPU load. Contributed by [gnolnos](https://github.com/gnolnos), who measured GPU load with the counters during an `hevc_amf` encode on an AMD Radeon RX 6600; the counter aggregation, cached reading, concurrency limits and working-space hold were adapted and unit-tested by the maintainers, and have not yet been checked on Windows hardware by them. No migration.

- Encode with AMD's own AMF encoders (`h264_amf`, `hevc_amf`). AMD AMF is a new encoder family: **Settings → Encoding** offers an **AMD AMF** encoder mode, and **Auto** prefers it after NVIDIA NVENC and before Intel QSV and VA-API. It is chosen only where a real test encode proved it: on a remote worker by the worker's own test, or on this server under **Settings → System → Tools**, and the setup wizard can recommend it. Quality uses AMF's constant quantisation (`-rc cqp` with the same `-qp_i` and `-qp_p`) with the same headroom as the other hardware encoders; **Encoder effort** resolves to `speed`, the driver default and `quality`; a library's keyframe interval is passed as `-g`. AMF encodes software-decoded frames, so **Hardware decoding** does not apply, and the setup recommendation does not turn it on. AV1 AMF is not used, because it reads its quantiser on a 0–255 scale. On Linux, AMF also needs AMD's proprietary AMF runtime, which the Optimisarr and Linux sidecar images do not include, so there it is reported unavailable and Auto chooses as before; use VA-API for an AMD GPU on Linux. Workers need protocol 16 for AMF jobs: Windows and Linux sidecars now accept `-qp_i` and `-qp_p` as whole numbers from 0 to 51, and an older sidecar that proved AMF keeps receiving work for its other encoders. The Windows sidecar's bundled FFmpeg must now include `h264_amf` and `hevc_amf`. Every output goes through the same checks before an original is replaced. Validated by the contributor on an AMD Radeon RX 6600 through the Windows sidecar; untested on AMD hardware by the maintainers. After updating, an AMD worker's video jobs move from the CPU to AMF under Auto; choose **CPU only** to keep the previous behaviour. Contributed by [gnolnos](https://github.com/gnolnos). No migration.

- Pick up a file as soon as Sonarr or Radarr imports it (#580). Each download manager connection can now have an import webhook: under **Settings → Download managers**, edit the connection, choose **Create webhook password**, and add a **Webhook** connection in Sonarr or Radarr (**Settings → Connect**) with **On File Import** and **On File Upgrade** turned on, using the URL, username and password Optimisarr shows. When a file is imported or upgraded, Optimisarr checks just that file as a library scan would, probes it, and queues it only if the library optimises automatically, is inside its schedule and its rules select it: the same decision automatic optimisation makes every minute. A file still within the two-minute settling period is looked at again once it settles, and a file whose library is being scanned is looked at again shortly afterwards instead of holding the delivery. A file is recorded under its name as spelled on disk, so a manager on a case-insensitive mount cannot give it a second inventory row. A file outside every enabled library, an event Optimisarr does not use, and the manager's **Test** all succeed, so the manager keeps the connection healthy; a path containing `..` or a link out of the library is refused. If the manager sees the library under another folder, set the connection's new **Path mapping**. The webhook has its own 32-byte password per connection, sent with HTTP basic authentication rather than in the URL, and does not need the admin token; use Optimisarr's HTTPS address for it where you can. Only the password's fingerprint is stored, so it is shown once; **Replace password** and **Turn off webhook** revoke it. A backup carries the path mapping but never the webhook password, so a restored connection's webhook is off until you create a new one. The connection shows when the last delivery arrived and what Optimisarr did with it. Deliveries are limited to 1 MiB and handled one at a time. The library scan carries on as before. Requested by [Sonnyvitus](https://github.com/Sonnyvitus). Migration: adds `ArrConnections.WebhookSecretFingerprint`, `RemotePathPrefix`, `LocalPathPrefix`, `WebhookLastReceivedAt`, `WebhookLastOutcome` and `WebhookLastDetail`.

- Set how far apart keyframes are in a re-encoded video (#577). A video re-encode library has a new **Keyframe interval** under **Configure → Video → Encoder**: blank for the **Encoder default** (the default, which sends nothing new and encodes exactly as before) or a whole number of seconds from 1 to 20. A longer interval saves a little space but makes seeking slower. Each job turns the seconds into frames from the file's own frame rate, read just before it encodes, at the reduced rate when a frame-rate cap applies and at the average rate for variable-frame-rate files, and passes it as FFmpeg's `-g`. libx264, libx265, SVT-AV1, Intel Quick Sync and VA-API were checked with the bundled FFmpeg 7.1.4, and their keyframes landed on the set interval; NVENC and VideoToolbox read the same option. No minimum is set and scene cuts still add keyframes. A file whose frame rate can't be read keeps the encoder default. Every result goes through the same checks. **Optimise this file…** and the library overview name the interval, and backups carry it. Remote workers need protocol 15 for these jobs: the Windows, Linux and macOS sidecars accept `-g` only as a whole number of frames from 1 to 20,000, and an older worker is not offered the job and says it needs an update. Requested by [Sonnyvitus](https://github.com/Sonnyvitus). Migration: adds `Libraries.KeyframeIntervalSeconds` (empty, so existing libraries keep the encoder default).

- Prove a copied Dolby Vision file keeps its Dolby Vision (#579). When the video is copied rather than re-encoded (Track cleanup, a remux, or a remux that re-encodes only the audio), verification adds a **Dolby Vision kept** check for a Dolby Vision original. It compares the original's Dolby Vision configuration record with the output's (version, profile, level, the RPU, base-layer and enhancement-layer flags and the base-layer compatibility), and fails, keeping the original, if the output has none, any of them changed, or the original's record cannot be read. The probe now reads every field of that record. FFmpeg keeps the record when copying into Matroska but, as Optimisarr runs it, writes none into MP4 or MOV, so a Dolby Vision file whose copy would be an `.mp4`, `.m4v` or `.mov` is now skipped with the reason instead of being rewritten and refused: this covers Track cleanup of an MP4 and a remux into MP4. The configuration guide now says that a Track cleanup library processes Dolby Vision files without the re-encode opt-in, and that a re-encode library skips them, track removal included, unless opted in. Requested by [Sonnyvitus](https://github.com/Sonnyvitus). No migration.

- Stop the worker acceptance harness failing when a job's folder is removed while it is being listed. `find` exits 1 for that race even with `-ignore_readdir_race`; only that error is now treated as an empty listing, and any other `find` or Docker error still fails the run. Test-only; no migration.

- Keep converted AAC music's tags readable, and keep its cover art (#593). Optimisarr asked FFmpeg to keep its marker tag in `.m4a` files, which made FFmpeg write every tag as QuickTime keys: FFmpeg reads those, so verification passed, but Apple Music, TagLib-based servers such as Navidrome and taggers such as Picard show the file as untagged, and the cover art was dropped. Now FFmpeg writes the standard iTunes atoms (title, artist, album, track and so on) and copies the cover art into `covr` unchanged. Optimisarr then adds the tags FFmpeg has no atom for into the file's tag list before verification: track and disc totals, sort names, MusicBrainz and AcoustID IDs under the names Picard uses, the language tag (`LANGUAGE`, or an MP3's `TLAN`) as Picard's `LANGUAGE` item, a track or disc "number" the number atoms can't hold (such as `A1`) as text, any other tag under its own name, and its marker. An ALAC `.m4a` converted to AAC keeps all of its own atoms byte for byte, apart from the encoder name, gapless figures and encoder settings. The **Audio metadata and artwork** check now reads the M4A's atoms itself: it fails a file whose tags are QuickTime keys, a file without its source's language, and, for an M4A source, any atom that was lost, changed or added. FLAC and other sources with cover art are no longer skipped in an AAC library. A JPEG, PNG or BMP cover is kept; GIF or WebP cover art fails with a reason that says so. AAC music is now always converted on this server, because that last step runs here; Opus and MP3 music can still run on workers. Files converted to AAC before this fix keep their QuickTime keys and are still recognised as optimised. An AAC file a worker delivered before you update, still waiting to be verified, now fails verification because its tags are QuickTime keys; its original is untouched and it can be queued again. Tag them again with your tagger, for example with Picard's lookup, or see [the configuration guide](docs/setup/configuration.md#tags-and-cover-art-in-converted-files). Video MP4 outputs are unchanged. Fixes #593. No migration.

- Trim silence from music files that are not converted (#535). With **Trim silence at the start and end** on, a music library can also turn on **Also trim files that aren't converted** under **Configure → Audio** (off by default). Files the library would otherwise leave alone, such as MP3s at or below the target bitrate, files already in the target codec, or FLAC with cover art in an Opus library, are then trimmed and keep their format, name, bitrate, tags and cover art. FLAC and PCM WAV are decoded, cut to the exact sample and written again with the same lossless codec. MP3 and Opus are never re-encoded: their audio frames are copied, so the cut falls on a frame, up to 50 ms before the planned start and inside the quarter second of silence that is kept. An MP3 keeps its ID3 version and its ID3v1 tag, FFmpeg writes the cut's own encoder delay in a new LAME header, and the stale iTunes `iTunSMPB` gapless figures and `TLEN` length are removed. M4A (AAC and ALAC) is left alone, because it has not yet been proved that its audio and tags come through a trim unchanged; so are other formats, raw `.aac`, and Opus or WAV files with embedded cover art. Tags must survive unchanged: Optimisarr reads each file's tags itself when it probes it and before a job starts, and leaves alone, naming the tags in Candidates, any file with tags FFmpeg is known to lose or rewrite, such as MP3 comments, lyrics, ratings, play counts and MusicBrainz IDs, a FLAC or Opus field with more than one value, a FLAC `APPLICATION` block, a genre that starts with a number or a bracket, or a picture whose MIME type FFmpeg would respell (`image/jpg`). It also leaves alone files with tags it can't fully see: a second ID3v2 tag straight after the first, an APE, Lyrics3 or enhanced ID3v1 tag, a tag after a FLAC stream, and chained Opus files with more than one stream. ID3 text marked as ISO-8859-1 but holding non-ASCII bytes is left alone too, because old taggers often wrote local character sets such as CP1251, GBK or Shift-JIS that way and FFmpeg would rewrite it as different Unicode text; genuine Latin-1 accents written that way are left alone as well. Each trimmed file passes the existing checks, a new **Kept audio matches the original** check (lossless audio must decode to the source's exact samples between the cuts, and copied audio must be an unbroken, unchanged run of the source's own frames) and a new **Tags kept unchanged** check, which reads both files' tags byte for byte and fails on any tag lost, changed or added, or on a changed ID3 version or ID3v1 tag. Only FFmpeg's encoder name, Optimisarr's marker and, for an MP3 with only an ID3v1 tag, the same fields copied into a new ID3v2 tag may be added. A file measured with no silence to trim stops without writing anything and is not offered again until it or the library's silence settings change; a file that could not be measured stops with its own reason and is offered again. These jobs run on this server, never on a remote worker. Migrations: add `Libraries.TrimSilenceWithoutConverting` and `MediaFiles.TrimOnlyTagRefusal`. Suggested by [Blorti](https://github.com/Blorti).

- Set a minimum saving for track cleanup (#578). A track cleanup library, or a remux clean-up library for files already in its target container, can set **Minimum saving** under **Configure → Which files**: a share of the file in percent, a size in GB, or both (a file must then meet both). A file is rewritten only when the tracks it would lose add up to at least that much; below it, the file is skipped with the reason, for example *Removing these tracks would save about 120 MB (0.19%), below this library's minimum of 5%*; a saving below the minimum is rounded down so it never reads as reaching it. Each track's size comes from the probe: the `NUMBER_OF_BYTES` statistics tag that mkvmerge writes into Matroska files, or otherwise the track's bitrate × its length. Statistics FFmpeg copied into a file it wrote, Optimisarr's own output included, are not trusted unless mkvpropedit recounted them, nor are statistics adding up to more than the whole file. While a minimum is set, a file whose removed tracks report neither is skipped with that reason, never rewritten on a guess, and a file probed before this version needs Re-probe first, which **Optimise this file…** says. The fresh probe taken before each job is checked against the minimum again. **Optimise this file…** shows the estimated saving and whether it meets the minimum, the library summary names the minimum, and backups carry it. Off by default, so existing libraries behave exactly as before; the checks on the new file are unchanged. Requested by [Sonnyvitus](https://github.com/Sonnyvitus). Migration: adds `Libraries.MinimumTrackRemovalSavingPercent`, `Libraries.MinimumTrackRemovalSavingBytes`, `MediaFiles.AudioTrackBytes` and `MediaFiles.SubtitleTrackBytes`.

- Retry the image build's downloads, so a brief GitHub or package-mirror outage no longer fails the whole build: the Real-CUGAN and Real-ESRGAN archives and the Jellyfin signing key retry up to four times (their checksums are still verified, and the key is saved before it is imported), and package-list updates retry up to five times. An unreachable Jellyfin repository now fails at the update that reaches it, not later as a missing package. No migration.

- Stop **Browse** getting stuck when a library's or target's saved folder no longer exists or can't be opened. The folder picker now says why and opens the default folder instead, so you can choose another. If a subfolder can't be opened, it says so and stays where it was. Contributed by [arbaleast](https://github.com/arbaleast). No migration.

- Show which files are interlaced (#548). A file's details in the Inventory now carry an **Interlaced** tag, and its information button says which field comes first (top or bottom) and ffprobe's field order. An **Interlaced** filter beside the Inventory filters lists only interlaced files, with their count, and works with the library, search and verdict filters. `GET /api/inventory` gains an optional `interlaced=true` query parameter and an `interlaced` count, and each file now includes `fieldOrder`. A file probed before field order was recorded needs Re-probe to show up. Requested by [Blorti](https://github.com/Blorti). No migration.

- An information button's help now opens next to the button on a tablet or desktop, including inside a dialog such as a file's or a job's details, instead of in the bottom-right corner of the window; it opens above the button when there is no room below and scrolls when it is longer than the window. A phone keeps the full-width help along the bottom of the screen. No migration.

- Explain how to install the NVIDIA driver and container toolkit on a Debian or Ubuntu host with Secure Boot left on, including signing the driver module and enrolling its key, and which driver branches still support GeForce 10-series cards (#548). Requested by [Blorti](https://github.com/Blorti). Documentation only.

- Final UI consistency and accessibility polish across the web app and Linux sidecar: disabled library cards now dim only their content so skipped-count help tooltips and action menus stay at full opacity; Inventory's Size and Rule verdict headers keep enough width at 768px so German and Italian labels no longer overflow; dark-mode primary button hover contrast (`--accent-fill-hi`) now clears WCAG 4.5:1 everywhere instead of relying on a Quality Lab override; all remaining stroked container edges (`border-line`) across Setup, Quality Lab, Find duplicates, Settings, Preview, Usage graphs, Action menus, Files choice, and Confirmation dialogs are replaced with quiet hairlines and sunken wells (lowering the stroked-edge drift budget to zero and page-scoped CSS lines to 573); Find duplicates, Quality Lab, and Remote workers keep a single primary button per view; non-clickable labels, badges, figures, and icons no longer wear clickable accent blue; Setup's step circles, Technical details disclosure triangle, and info callouts render cleanly; checkboxes, focus rings, pagination icons, diagnostic download alignment, and non-interactive card hover behaviour are unified; and the Linux sidecar fixes header button spacing, Recent item line wrapping, and footer alignment. Wording that pointed at screens which no longer exist now names the right place (Settings → System → Tools, the library's Configure page and its ⋯ menu), the Queue no longer claims originals are never touched (it says each result is verified before it can replace its original), media servers are no longer called “watchers”, the Personal quality check no longer calls itself “calibration”, counts of one read as one replacement or one file, and the live stage is called Encoding everywhere. No migration.

- Open the app faster and move with one set of speeds: each page now loads the first time it is visited instead of with the whole app, so the first load parses the shell and one page rather than every page (the main script drops from about 1 MB to about 380 kB), with a quiet Loading… that appears only if a page takes long enough to notice, and a Reload button if a page cannot load because the server was updated while the tab stayed open; every transition now takes one of three shared speeds, all of which stop when reduced motion is requested; and the blurred poster glow now appears only behind a job's or a replacement review's header, not behind Dashboard's last finished title. Documentation captures are regenerated (dark). No migration.

- Show what a control does, and why one is unavailable, on screen or a tap away instead of in hover-only tooltips, which a touch screen cannot show: the status strip's Pause queue, Queue's Clear completed and Clear errored, a library's ready and all-optimal counts, Dashboard's server health, a worker's GPU reading, media server and download manager badges, and Quarantine's copied and purged states each gain an information button; a disabled batch Retry, and Scan or Find duplicates held by unsaved library edits, say why beside the button; a library menu's Enqueue states what it queues under its name; a job back from a worker reads "Waiting for this server's verdict" in Dashboard's In flight; the worker sidecar names its GPU engine and labels a job's time as time on this worker; and the collapsed sidebar, its activity dot, the icon-rail Now encoding link, the preview's minimise and close controls and the quality lab's recommended sample now have accessible names. Tooltips that only repeated a confirmation or the button's own words are removed. A development-only pseudo-locale renders every string at least 40% longer, and a new Playwright audit runs it across the main pages and first-run setup at 375, 768 and 1440px. Its findings are fixed: the Plex token field no longer collapses beside Sign in with Plex, sortable column headers break between words rather than letter by letter, and Inventory drops its Format column by the table's own width, so a tablet with the sidebar open keeps the verdict readable. No migration.

- Make lists and the status strip fit a phone: on a phone, Queue, Inventory, Quarantine, library candidates and Dashboard recent results show each row as two lines, with the file on the first and its status, size or verdict on the second, starting under the title rather than under its artwork, instead of squeezed columns; the header still sorts, selects every row and stays in view, a header with only plain labels steps aside (screen readers still hear the column names), each row's checkbox answers a tap anywhere in a 44px square, Quarantine's list scrolls with the page, and `j`/`k`/`x`/`Enter` still work. The status strip stays on one line on a phone, at the same height when playback artwork shows, with the state, as much of its reason as fits and the pause button, and a button beside it opens the figures and the full reason. A failed pause opens it, and it can be closed again. Help tips and the minimised preview panel now sit above the home indicator, and tests check that bars pinned to the bottom stay above it and never hide the content before them. Tablet and desktop layouts are unchanged. No migration.

- Keep Queue and Dashboard in sync through one live connection. Queue tells you when it is refreshing periodically while the connection recovers. Rows keep their space while they load, and reordered jobs move into place when reduced motion is off. A burst of job events now folds into a single follow-up Dashboard refresh instead of stacking overlapping reads, and the activity indicator re-reads once the live connection is up, so an event sent while it connected is not missed. Local browser tests no longer send unmocked requests to a server running on the same machine. No migration.

- Add global keyboard navigation, list shortcuts, a shortcuts reference sheet, and a navigation-only Quick Jump menu: press `g` followed by a letter (`d`, `l`, `i`, `q`, `r`, `s`, or `,`) to move between pages, `/` to focus Inventory search, `j`/`k` to step through rows, `x` to toggle selection while keeping row focus, `Enter` to open the focused item, `?` (or the desktop sidebar button) to open the keyboard shortcuts sheet, and `Cmd+K`/`Ctrl+K` to jump to any page, Settings room, or library. Single-key shortcuts and Quick Jump never trigger destructive or state-changing actions, stand down inside form fields, ARIA widgets, open dialogs, and active Quality Lab comparisons, and are translated across all nine locales. No migration.

- Keep a single primary action on the Libraries list and align the Linux sidecar UI onto the shared primitives: library cards now use default buttons for Scan so Add library is the sole accent action on the page, card footers use quiet hairlines instead of dark strokes, ready counts render in semibold ink beside a quiet icon and "All already optimal" pairs with `OkMark`, Excluded and Last run dates use humane `<time>` formatting, and Libraries now renders explicit loading and error states without flashing a false empty state. The Linux sidecar now shares the main app's `.status-strip` CSS (wrapping state reasons without truncation), uses `PanelHeader` and `OkMark`, formats counts, elapsed times, and storage figures in sans-serif tabular numerals (reserving monospace for machine strings), and uses lit fills with ink labels on active workflow steps. No migration.

- Unify verification evidence and quality reports and make the Queue job detail dialog outcome-first: verification checks across Queue, Quarantine, Preview, and attempt timelines now render through a shared body-sized `EvidenceList` with drawn check and cross glyphs (and remove duplicate typed check marks from the Queue verification column across all nine locales); Audio, Soundtrack, Image, Perceptual Search, and Soundtrack Search reports share a flat hairline-separated `MeasureReport` shell with sans-serif tabular metric wells and lit-fill chosen probes instead of nested bordered cards; and the Queue job detail dialog now leads with outcome and proof above encoder specs, execution path, FFmpeg command disclosure, and lazy-loaded captured diagnostic history. No migration.

- Rework Settings into two grouped lists with body-sized state summaries, a single room heading, and consistent `SettingRow` layouts: the Settings overview now presents Processing & protection and Connections & system as two calm grouped list cards (with quiet monochrome icons, 14px state summaries, inset focus rings, and trailing chevrons instead of seven accent-tiled cards); opening any room shows a single `PageHeader` heading with an `All settings` breadcrumb instead of stacked headers; Encoding and Files & safety migrate their remaining controls onto `SettingRow` with always-visible explanations, changed-row highlights, and one-click revert; container borders in Settings are replaced with hairlines and sunken wells (and the page-scoped stylesheet is removed); and the Settings Save bar uses the shared `.sticky-actions` bar when unsaved changes exist. No migration.

- Flatten the Library editor navigation from five layers to three and improve wide-screen readability: the editor now pairs the breadcrumb and Settings/Candidates/Excluded tabs with a single sticky left stage rail using calm lit fills (with Video's in-page section links tucked directly beneath Video on desktop, scrolling and moving keyboard focus to the jumped-to heading, and wrapping into finger-sized pills on narrow screens and enlarged text); "What this library does" summary lines, Find duplicates, and setting rows cap their text measure near 72 characters with Edit buttons and controls right beside them instead of stretched across ultrawide displays; and the Save bar uses the shared sticky action bar when unsaved changes exist, surfacing why Save is disabled with a jump link when another section needs attention. No migration.

- Add Inventory search, column sorting, and compact rows, make Quarantine's review decision bar sticky, and format timestamps cleanly across the web UI: Inventory now includes a debounced search field (with Enter, Escape, and clear button), sortable File, Size (largest first), and Rule verdict columns (`GET /api/inventory` gains an optional `sort` query parameter: `name_asc`, `name_desc`, `size_asc`, `size_desc`, `verdict_asc`, `verdict_desc`), and compact row density so more files fit on screen at once; Quarantine's review screen keeps the Approve and Roll back decision bar (with its full explanation of what each action does) reachable at the bottom while you compare media and inspect verification checks; and timestamps across Quarantine, Queue, Dashboard, Libraries, Schedule, Duplicates, and Diagnostics use a single humane formatter (relative within 24 hours, medium date and short time without seconds after that). No migration.

- Improve Dashboard hierarchy, clarity, and keyboard accessibility: "Needs you" now leads at the top of the page whenever files await replacement, review, or failure inspection (adapting across 1, 2, or 3 balanced columns on wide screens) and yields to Total space saved and In flight when nothing is waiting; Total space saved is the sole Display figure; In flight uses container-responsive columns so titles stay readable at laptop width, labels quality modes clearly instead of showing bare encoder codes like `icq`, and separates live, paused, failed, and waiting states by dot and tone; Fleet adds Machine, Load, and Free space column headers (showing this server's work-disk free space and fixing the worker-pairing link to Settings); and the Saved per day chart supports Left/Right/Home/End/Escape keyboard stepping with polite announcements and a permanent plain-text summary strip. No migration.

- Put the Queue job list first so at least six job rows sit above the fold on a 1440x900 display: the Queue/Failures switcher moves into the page header, the four workload lane cards collapse into one expandable row of chips (collapsed by default), the active-job hero shrinks into a compact two-row strip without the ambient poster glow (with live, waiting, and paused status dots), the filter and batch-action toolbar sticks above the table header while scrolling on larger viewports, and Queue rows use compact density with smaller thumbnails. No migration.

- Standardise page headers, browser tab titles, navigation focus, and live status display across the web UI: every page now uses a shared `PageHeader` layout with consistent spacing and narrow-screen wrapping, browser tabs name the current page and section in the active language, keyboard focus moves to the new page heading when navigating (while preserving unsaved drafts across Settings rooms, Quarantine reviews, and Library editor tabs), the top status strip wraps long status reasons visibly instead of truncating them with an ellipsis, and the sidebar omits the duplicate "Now encoding" card on Dashboard and Queue where active work is already on screen. No migration.

- Unify banners, panel headers, detail dialogs, and Settings rows across the web UI: inline banners now render as flat callouts (with graphite styling for neutral info banners instead of clickable blue), dashboard and modal headers use quiet hairlines instead of dark strokes, Inventory and Queue inspection dialogs share a single responsive dialog shell, and Encoding and AI super-resolution settings now use the same `SettingRow` layout as Libraries with larger body-sized explanations and highlighted changed rows. No migration.

- Unify operational tables across Inventory, Queue, Quarantine, Candidate lists, and Recent results onto a shared `DataTable` layout: every list now shares the same panel header, hairline row dividers, body-sized text, hover and selection highlight, and consistent loading/empty/error states (a failed Quarantine load no longer shows the empty-list message below the error banner). Recent results now renders as a semantic table with non-wrapping figures, and column headers are ready for sorting. No migration.

- Unify view switchers, filter pills, and metadata chips across the web UI and Linux sidecar: Queue, Inventory, Libraries, Quarantine, and Candidate tables now share the same segmented controls and calm lit-fill filter pills, keeping the solid primary accent fill reserved for primary actions like Save and Replace. Encoder, worker, language, and media-fact chips now use borderless filled capsules with tabular numbers for quantities and monospace reserved for machine identifiers. Also removes unused sidebar placeholder code and adds accessible group labels for screen readers. No migration.

- Standardise text sizes, corner radii, labels, form fields, and button sizes across the web UI and Linux sidecar: typography now uses six `rem`-scaled roles that scale together on large displays, form fields and section labels share one consistent look across pages, and buttons use three clear sizes (compact, default, large) that automatically expand to 44px touch targets on touch screens and narrow phones. No migration.

- Improve contrast and visual clarity across the web UI and Linux sidecar: input edges, off toggle tracks, and focus rings now clear WCAG 3:1 contrast in both light and dark themes, and focus rings in action menus, language selection, info tooltips, the sidebar mark, audio presets, and Quality Lab now share the same 3:1 outline. Passed, saved, healthy, and eligible states now render as ink text beside a solid check mark rather than bare blue text, keeping blue text reserved for clickable actions, and job stage trackers distinguish completed, actively running, waiting or paused, and pending stages by shape as well as spoken screen-reader status. No migration.

- Include `libegl1` (`libEGL.so.1`) in the server container image so NVIDIA's injected Vulkan ICD (`libGLX_nvidia.so.0`) can expose `vkCreateInstance` for AI super-resolution (#548). Without `libegl1`, Docker containers on NVIDIA hosts with `NVIDIA_DRIVER_CAPABILITIES=compute,video,utility,graphics` still failed to initialise the NVIDIA Vulkan driver and fell back to CPU `llvmpipe`. No migration. Reported by [Blorti](https://github.com/Blorti).

- Show Vulkan driver diagnostics under **Technical details** after the AI super-resolution sample test (#548). Device detection now reads past loader messages and checks every reported device. If the container still falls back to the CPU with NVIDIA `graphics` enabled, enable Vulkan loader tracing to see which driver manifests were found and any errors loading them.

- Warn when AI super-resolution falls back to CPU software Vulkan (`llvmpipe`), and show progress for Matroska videos that omit a frame count (#548). In Docker with NVIDIA, setting `NVIDIA_DRIVER_CAPABILITIES=compute,video,utility` lets NVENC work while hiding the GPU from Vulkan, so Real-CUGAN and Real-ESRGAN silently used Mesa's CPU renderer (`llvmpipe`) and ran for hours on CPU even though the Settings sample test showed green. The sample test now names the detected Vulkan device and shows an amber warning when software rendering is chosen instead of a GPU, telling you to add `graphics` on NVIDIA or map `/dev/dri` on Intel/AMD. Super-resolution jobs also log their chosen Vulkan device (warning immediately on `llvmpipe`) and each completed batch, and fall back to estimating expected frames from duration and frame rate when a Matroska file has no `NUMBER_OF_FRAMES` tag so progress no longer sits at 0%. Adds `detectedDevice`, `usingSoftwareVulkan` and `warning` to the super-resolution probe responses. No migration. Reported by [Blorti](https://github.com/Blorti).

## 0.2.26 - 2026-11-20

- Keep sound and picture together in an upscaled Matroska file that has attachments, such as subtitle fonts. When the encode also copied the source's attachments, FFmpeg 7 stopped keeping the source's audio in step with the upscaled pictures and wrote nearly all of it first: a 90-second file had 80 seconds of audio before its first picture. It played, but badly over a network. Attachments are now copied in after the encode, so the audio stays in step with the picture; the existing check that every attachment survived still applies. Found by the release acceptance run with the CPU encoder; the earlier hardware run, on FFmpeg 8 with NVENC, did not show it. The acceptance check also no longer fails a square-pixel upscale for having no display ratio recorded, which libx265 leaves unset. No migration.

- Trim silence from the start and end of music files (#535). A music library can now turn on **Trim silence at the start and end** under **Configure → Audio**, with a silence level (-60 dB by default) and a shortest silence to trim (2 seconds by default). Before encoding, the server measures the file's silence and cuts only what touches the very start or end, keeping a quarter of a second at each edge; silence inside a track, and a hidden track after a long gap, are never cut. A file with more than one audio stream, or whose audio is not the length its container says, is left alone, and a file with synchronised lyrics, a cue sheet, chapters or a sidecar `.lrc` file only loses silence at the end. The silence is measured at the start of every attempt. Verification expects the shorter length, and a new **Silence trimmed as planned** check measures the output again: the length must match the plan, and each trimmed edge must keep its quarter second of silence, neither more nor less. It is off by default, applies only to files that are converted anyway, cannot yet be combined with the audio quality measurement, and keeps trimmed files off remote workers. The one-file plan and the library summary say when a library trims silence. Migration: adds `Libraries.TrimAudioSilence`, `Libraries.AudioSilenceThresholdDb`, `Libraries.AudioSilenceMinimumSeconds` and `Jobs.DetectedSilenceTrim`. Suggested by [Blorti](https://github.com/Blorti).

- Accept a file that only just missed its picture-quality target (#519, #507). A video that scored, say, 94 against a library target of 95 used to fail with no way through, even when it looked fine, and lowering the target did not help when the retry also came in just short. A failed job whose only failed check is a measured picture-quality score now offers **Accept anyway…**. It opens the same side-by-side comparison as Replace, headed "Scored 94, target was 95", and **Accept and replace** moves the original to Quarantine and puts the file in its place. Every other check stays a hard stop, and so does the safety floor for the worst moment of the picture, a score that could not be measured, audio and image scores, super-resolution, and libraries that save to another folder. It is one file at a time, always by hand, and locked while replacing is locked. The source and output must still be the exact files that were measured: verification now keeps their hashes whatever the result, so jobs that failed before this release need a retry first. The job is shown as **Accepted below target** in the Queue and in Quarantine and keeps its scores. This is the one recorded exception to "every check must pass"; see the roadmap. Adds `POST /api/jobs/{id}/accept-below-target`, `acceptedBelowTargetAt` and `belowTarget` on jobs, and lets `GET /api/jobs/{id}/output/content` serve an output that can be accepted. Migration: adds the nullable `Jobs.AcceptedBelowTargetAt` column. Suggested by [Blorti](https://github.com/Blorti).

- Upscale DVDs and other video with non-square pixels instead of refusing them (#548). Super-resolution used to stop with "needs square pixels" on a widescreen DVD, which stores 720x576 and is shown at 1024x576. It now upscales the stored picture as it is (1440x1152 at 2x) and writes the original's pixel shape on the result, so it plays with the same shape. Super-resolution jobs now also pass a **Picture shape** check, which refuses a result whose pixels lost their shape, because neither the size check nor VMAF would notice it playing squashed. No migration. Reported by [Blorti](https://github.com/Blorti).

- Stop a worker upload test failing at random on slow CI runners, and update the Windows worker's hosting packages to 10.0.15. The test gave a lease one second to live before the upload began, so a slow runner could see it expire before the test renewed it. It now gives five seconds and waits until they have passed, so it still proves a lease renewed during an upload is honoured.

- See the original and the optimised file side by side before you replace (#536). Pressing **Replace original** on one file now shows both, playing together, with their sizes, in the dialog that asks you to confirm. Before, the comparison only appeared in Quarantine, after the original had already been moved. **Replace all** still asks without one. Adds the read-only `GET /api/jobs/{id}/output/content`, which serves only a verified output that is waiting to replace its original. Jobs now include `mediaKind`. No migration.

- Try a failed file again from where you find it (#507). A file whose last job failed is held back, so it does not fail over and over. Before, its details said "Previously failed — retry from the Queue page", and **Optimise this file…** was off, with no way back from there. Now the file's details and its plan offer **Try again**, which puts that failed job back in the queue, with a link to why it failed. The reason now reads "Failed last time, so it isn't tried again by itself". A file skipped for any other reason no longer says the library's rules skip it. The inventory and `GET /api/media/{id}/plan` now include `retryJobId`. No migration.

- Allow AI super-resolution to finish with NVIDIA NVENC instead of failing when the queue selects it (#507). H.264, HEVC and AV1 use NVENC's constant-quality controls, with the selected preset and tuning; supported 10-bit sources remain 10-bit. Upscaled results still require verification and manual replacement. Other hardware encoder families remain unsupported for this pipeline.

- Keep the Windows tool-probe timeout test independent of temporary script-file locks. The timeout and bounded-output checks still run against a real child process.

- Make setup five steps with one thing in each, ending on one file to try (#519, #507). **This machine** says in a sentence what was tested and what it means, such as whether replacing a file is a fast rename or a slower checked copy, and keeps filesystem ids under **Technical details**, which opens by itself when something needs fixing. A hardware encoder that passed its test is pre-selected, with **CPU only** as the other choice, and setup no longer offers to turn the picture quality check off or to set a schedule. **Your library** is a name, a kind, a folder and one of three presets, with a summary of what the library will do worked out from the values about to be saved; the full editor no longer opens inside setup. Saving a library looks through its folder straight away, which only reads files, so the last step has real files. **Your other apps** is new and optional: it says what Sonarr, Radarr, Plex, Jellyfin and Emby each prevent and opens their existing settings forms in place. **Your files** asks what happens after a file passes (replace after you press Replace, or save in another folder; automatic replacement is not offered here), how long originals stay in Quarantine and whether replacing starts locked. **Try one file** suggests a typical, a small and a large file from those found, each opening its plan with **Optimise this file…**, and lists what you set up with a **Change** per line. A Continue button that is off now says why. The server now refuses to finish setup while FFmpeg or ffprobe is missing (`setup.tools.required`); before, only the page blocked it. A music or photo library can be added in setup; the form used to keep a picture-quality setting only video can have, which the server refused. A connection saved in the open form is counted at once. Continue is off, with the reason, while a started library or a typed connection has not been saved. Whether replacing is locked and how long originals are kept are no longer restored from a draft in the browser, so an old draft cannot switch dry-run off when setup is run again. When setup is run again on a server with a hardware encoder already saved, keeping it is offered and is the default, and the summary names the encoder that will really be used.

- See what would happen to one file before queueing it, and read a job's result in plain words (#519, #507). **Optimise this file…** in a file's Inventory details replaces **Queue**. It opens a plan worked out from the file and its library's settings: video, audio, subtitles and the file name, each shown as now and after, with a tag where a setting changes the picture, removes a track or renames the file. Size reads "Not known until it's encoded", with Preview as the way to find out. Opening the plan changes nothing; **Queue this file** queues that one file. A file the rules skip keeps the button, off, with the reason and a link to the library page that decides it. A job that passed every check now says what replacing does next to the button: where the original goes, how long you can put it back, and when the space comes back. On a fresh install replacing is locked, so Replace is off, says why, and **Unlock replacing** turns dry-run off in one click, stating that this applies to every library and that libraries set to replace automatically will then replace without asking. While it is locked the queue list no longer offers a Replace that the server would refuse. A job that missed a check says what you can do: retry at higher quality, change the library's quality target (which changes the check for every file), or exclude the file. There is no "replace anyway". Each check is named in plain words, with the name logs use as a tooltip. The plan comes from the new read-only `GET /api/media/{id}/plan`, which uses the same rules as the queue. The plan uses the library's settings; changing them for one file is not part of this change. **Unlock replacing** says everything dry-run was holding back, not only the Replace button: automatic replacement, permanent deletion of quarantined originals and duplicate copies past the time limit, and daily duplicate clean-up. When any of that would act straight away it shows the server's counts (new read-only `GET /api/settings/dry-run-unlock`) and needs a second press; with nothing pending, one press is enough. A retry at higher quality is no longer offered when the quality search already tried its highest setting, and a lower target is no longer advised when picture quality could not be measured at all. The plan no longer states what only the job can measure: a frame-rate cap and a black-bar crop are given as rules, the exact new size is given only when no bars are still to be measured, AI upscaling is shown only when the server would run it and its sound is shown as copied, an MP4 library says MKV up front when the inventory already shows audio MP4 cannot carry, and image plans say their format, resize and whether an image is compressed a second time.

- Replace the library editor's fourteen rooms with a summary and one page per topic (#519, #507). **Configure** now opens an overview that says what the library does in plain sentences, worked out from its settings: which files, video, audio and subtitles, checks, and what happens afterwards. A line gets a tag when a setting changes the picture, renames files, removes tracks or deletes originals after a number of days. **Edit** opens one page with every control for that line: **Which files**, **Video**, **Audio & subtitles**, **Images**, **Checks** and **Schedule & replace**. There are no Advanced pages, and old links to them still land on the right page. Each setting has a sentence that is always visible and a longer explanation that opens in the page instead of a hover bubble. A control that cannot apply stays in view, disabled, with the reason: a bitrate cap under Intel Quick Sync, the schedule while automation is off, AI upscaling while it is off in Settings. Several pairs of controls that were one decision are now one control: how quality is chosen with its target, how much of the file is checked, must be smaller and by how much, the three kinds of quality measurement, the schedule's "any time", and shrinking or skipping tall video. A preset is a starting point: each value says whether it came from the preset or was changed, with a reset, and **What each preset sets** lists them side by side. "Custom" and "Profile default" are gone. Saved values and the API are unchanged, with one exception in what the editor sends: choosing **Require a limit** for audio, soundtrack or image quality now also turns its report on. No migration. The overview and the rows say only what the server will do: “Same as source” is described as keeping MKV and MP4 names and renaming the rest, and is tagged **Renames some files**; music and photo conversions are tagged **Renames files**; AI upscaling is not mentioned while it is off for the whole server; and if the server's settings cannot be read, the line warns that originals may be deleted instead of saying nothing. A clean-up (remux) library keeps its **HDR files** and **Skip files above** choices, which the server always applied, and choosing a clean-up clears a video codec that would otherwise make it re-encode; a library already saved that way is shown as re-encoding until the clean-up is chosen again. Switching the picture check off and on keeps your own floors and sampling, clearing the bitrate cap clears the floor that depended on it, typing a start time equal to the end time no longer hides the time inputs, a link from one page to a section on another scrolls to that section, and a mixed library on a clean-up still has the surround choice for its audio files. The “N changes” count covers only settings marked **Changed by you**.

- Close the last ways a save folder could slip into a library, and stop worker jobs before they encode for one. A relative link reached through another link (for example `save → mnt/out`, `mnt → pool/snap`, `pool/snap/out → ../../media/tv`) is now followed from where it really sits, as the kernel does, instead of collapsing `..` as text, so it is refused like any other folder inside a library. A blank or relative save folder (such as `.`) is refused instead of saving into the server's own folder, and an existing link at the file's destination is never replaced, because the file would land where the link sits rather than where it points. A library with no usable path, which only a hand-edited backup can create, no longer breaks the check for the others. A job sent to a remote worker is refused before the worker downloads and encodes it when its library's save folder is inside a library, the working space or Quarantine, the same as a job run here. A library's card only says its files are not encoded for those reasons; a save folder that is just missing or not writable yet still encodes, and is created or reported when the file is saved. No migration.

- Ask one question about what happens to your files, and refuse a save folder that would cause trouble (#519, #507). A library's **Schedule & replace** page now has one choice of three under **After a file passes its checks**: replace the original after you press Replace, replace it automatically, or save optimised files in another folder. Each says where the original and the new file end up, and when the space comes back. Saving in another folder existed before as a switch at the bottom of the page. Nothing changes for saved libraries, except one that had both automatic replacement and a folder switched on: the folder already won, so it shows as saving elsewhere, says so, and stores automatic replacement off the next time it is saved. A save folder inside any library, the working space or Quarantine is now refused with the reason, before you save and again by the server. A folder inside a library would be scanned and its files optimised again. The rule is checked once more when a job finishes, because a library can be added later; a refused file stays in the working space and the original is not touched. Adds `POST /api/libraries/target-folder-check`. No migration. The rule holds everywhere a folder can arrive or go stale: a link that points through another link is followed to the end, a configuration import is held to it and imports nothing if a folder breaks it, a library whose saved folder has since become unusable is refused before the encode starts instead of after it, and its card on the Libraries page says so. A library that saves in another folder never replaces automatically, including an older one with both switches on and jobs already waiting; Schedule and setup show it that way. A path that cannot be a path (for example one with a NUL in it) is refused as bad input. The overwrite switch now says what On does: the file already there is replaced for good and does not go to Quarantine. Folders are compared as text after links are followed, so two mounts of the same host folder are not recognised as the same place.

- Stop a worker retrying a job that fails the same way all night, and say why it failed. A hand-back used to carry no reason, and each one bought only a fixed ten-minute pause, so on 9 November Boothby failed two episodes at the same frame 20 times each over six hours, downloading 800 MB of source every time, while the job showed nothing. Now a worker sends FFmpeg's error with the hand-back, the attempt is kept on the job with that error, and each refusal of the same job by the same worker doubles its wait, up to six hours. When the error is the Intel QSV timestamp failure, the next attempt avoids QSV. Older workers keep working but send no reason.

- Encode a file with another encoder when Intel QSV stops on it, instead of failing it. QSV works out decode times from a fixed frame interval, so a source whose picture times jump makes it emit one earlier than the last, and the muxer refuses it. Two Pokémon episodes with a 4-second gap failed this way on every attempt. The job now goes back to the queue marked to avoid QSV, and in Auto mode its next attempt uses VA-API on the same GPU, or the CPU. A queue forced onto Intel QSV says why it can't encode the file. The source's timing is never altered.
- Score the late quality sample of a variable-frame-rate video instead of failing the job. A source can report 29.97 fps while holding about 25.5 pictures a second, as many old SD TV episodes do. Frame-numbered samples were placed at the reported rate, so the late one started after the last frame, scored nothing, and a worker job with strict verification failed for missing VMAF evidence. The server now places these samples by the frames it counted. A worker, which receives its samples before anyone has counted, checks them against its own count and measures any that would run past the end by timestamp instead. Workers need updating to get their half of this.

- Say what quality number a hardware encoder really uses, and let the same-codec size limit go under 1 GB (#507). A custom video quality now shows the number Intel, NVIDIA, AMD and Apple encoders start from instead (24 starts at 20, on purpose), and a job's details explain why the number used can differ from the one requested. The limit for re-encoding files already in the target codec accepts fractions of a GB, and a saved fraction no longer rounds to a whole number when the library is reopened.

- Make the setup wizard finish properly and say what really happens (#519). Finishing setup now looks through each enabled library for files and shows what it found, with a retry if one fails, instead of leaving an empty Inventory for up to an hour. The Safety step explains that originals stay in Quarantine and keep using space until they are approved or reach a time limit, which can now be set there. Setup no longer recommends turning VMAF off just because it would run on the CPU: each library keeps its own setting, and Off is offered only when the VMAF tool is missing. Recommendations now say why. Dry-run is described correctly: replacing is blocked until it is turned off in Settings.

- Let a library reduce noise while it re-encodes video (#507). **Reduce noise** has Off, Light and Strong, and is off for every library. It cleans grain and colour noise, such as from a tape capture, with FFmpeg's `hqdn3d`, cleaning colour harder than brightness. It runs after any deinterlacing and before crop, scale or a frame-rate cap, and before super-resolution sees the picture. VMAF judges the result against the original cleaned the same way, and the verification report says so, because the score cannot judge the cleaning itself. Every other check is unchanged. These jobs decode in software and run on the server. Configuration backups carry the setting, and an older backup restores it off. Adds one column through a migration. The Queue no longer says a job is waiting for a worker when it can only run on the server, which also affected deinterlaced and super-resolution jobs in worker-only libraries.

- Clean up spare copies automatically, once a day, in film and TV libraries that ask for it (#397). **Find and quarantine spare copies every day** on the exact copies page is off by default. Each run scans for exact copies and moves less than **Quarantine spare copies** can: only groups whose copies are all in that library, never content someone chose a keeper for or ignored in another report, and only from the report its own scan made. Moved copies go to Quarantine, where they can be restored until the retention period ends. The setting and dry-run mode are checked again before each group. The page shows when it last ran and what it did. Nothing runs in dry-run mode, and configuration backups carry the setting.

- Say "Grew by" in the replacement notification when a file got bigger, instead of "Saved" with a negative number (#534). An unchanged file says "Size unchanged", a change under 1% keeps a tenth (0.4%) instead of 0%, a near-total saving stops at 99.9%, and when a size couldn't be measured it gives just the two sizes. In the web UI, a saving of 99.6% no longer rounds to −99.9%, the job details show "—" instead of "0 B" when an output's size isn't known, and the preview's 0% badge matches the badges beside it.

- Show a file that grew as growth, not a saving (#517). A smaller output reads "−40%" in green, an unchanged one "0%", and one that grew "+20%" in amber, the same way in the Queue details, Recent results, In flight and Quarantine. These used to show a fixed "−0%" for a file that got bigger. The Recent results bar shows the growth instead of a full bar, and those columns are now headed "Size change". When the output's size isn't known, the figure is "—". Contributed by [arbaleast](https://github.com/arbaleast) in [#517](https://github.com/Jellman86/optimisarr/pull/517).

- Give the Queue one toolbar instead of two rows that fought for the same space (#522). The **Manage queue** toggle is gone. The filters share their row with **Clear errored (X)**, shown when there are failed or cancelled jobs that can be cleared, and quiet until you point at it. Picking a row no longer pushes the table down: the batch bar (**X selected**, **Retry**, **Remove**, **Clear selection**) takes the filters' place on a dark slab, and the table stays where it was. **Clear queue** and **Clear completed**, which used to hide behind the toggle, now sit in the **Up next & recent** heading, and the count that repeated the **All · X** filter is gone. Changing tab drops the selection; after a batch, the rows it handled leave the selection and any it refused stay picked. Contributed by [arbaleast](https://github.com/arbaleast) in [#522](https://github.com/Jellman86/optimisarr/pull/522).

- Ask Sonarr and Radarr to rescan a title after Optimisarr replaces or restores its file (#397). Each download manager connection gains **Rescan after changes**, so the manager tracks the file now on disk without waiting for its scheduled scan. Optimisarr matches the changed file to the one title whose folder holds it and sends only a rescan; it never deletes, searches or changes settings, and sends nothing when no single title fits. A failed rescan never affects the replacement. It is on for new connections and off for existing ones, which keep working exactly as before; configuration backups carry the choice, and a backup made before this release restores with it off.

- Let new libraries keep each file's container, so optimised files keep their names (#397). A new library now defaults to **Same as source**: Matroska and MP4 keep their container and extension, including its spelling; M4V and MOV become MP4, and other containers become Matroska. An MP4 file still moves to Matroska when its image subtitles or copied audio need it. Changing `.mkv` to `.mp4` gives a file a new path, and a real Radarr re-labelled such a file's quality and, with "Unmonitor Deleted Movies" on, unmonitored the movie. Choosing a preset, or applying a calibration's recommended preset, keeps this choice. Existing libraries are unchanged; MP4 is still available.

- Add one-click duplicate cleanup, with duplicates marked in Quarantine (#397). **Quarantine spare copies** on the exact copies page moves the copies that can safely go into Quarantine and says why any others were left alone. Quarantine now labels **Duplicate** and **Optimisation** entries, with a filter when both exist; a copy can be restored or deleted there. Quarantined copies are deleted after the same retention period as originals, and only once the kept copy has been read in full and still matches, so a keeper that has changed never loses its last copy.

- Choose which exact copy to keep, and let cleanup run alongside Sonarr and Radarr (#397). Cleanup used to refuse whenever a manager was connected, so it could never run on a server with one. It now keeps the copy a manager tracks and moves the untracked spare; copies with other hard links stay, because moving them frees nothing, and a saved keeper or ignore choice is honoured. Otherwise the shallowest, then shortest, path stays. Identical bytes do not prove two placements are interchangeable, so a group is left alone unless you choose a keeper when its copies are in different libraries, have different names, or are extras such as trailers. It is also left alone when a manager cannot answer, when a copy might be tracked and none clearly is, and in music, photo and other libraries. Adds the endpoints behind a one-click cleanup, with no button yet.

- Ask Sonarr and Radarr which files they track (#397). Settings can now show how many tracked files match your libraries, with nothing to configure: the mount each manager sees is learned from the files themselves. A file that only shares a tracked file's name stays a possible match, and an answer that is not from that manager leaves the result incomplete rather than empty. Requests to Sonarr and Radarr no longer follow redirects, so the API key cannot reach another host. This only reads; duplicate cleanup uses it next, to keep the copy a manager tracks.
- Add Real-ESRGAN as a second super-resolution engine, chosen per library (#491). Real-CUGAN is trained for drawn content; a library can now choose Real-ESRGAN `x4plus` for live action, or `x4plus anime` or `animevideov3` for drawn content. A library that does not choose keeps Real-CUGAN with the server's settings. Both engines ship in the x86-64 image, pinned by checksum. The two `x4plus` models only run at 4×, because the engine crops and misstitches smaller scales while still exiting successfully; a CPU device is refused for Real-ESRGAN, which has no CPU mode. Each engine has its own status and sample run, and a job records the engine, model and scale that made its result. A saved device number is no longer exported in backups, since it means nothing on another machine. The engine sample run now requires a picture of the right size rather than any output file. Adds nullable columns through a migration.
- Let a library choose to deinterlace interlaced video (#507). Interlaced sources stay untouched by default. With the option on, their fields are combined at the same frame rate with `bwdif` before encoding, the result is written as progressive, and VMAF judges it against the original deinterlaced the same way, so every frame still pairs with one original frame. Super-resolution accepts these sources too, and upscales the combined pictures. These jobs decode in software and run on the server, because a worker cannot deinterlace the reference it judges against. Telecined film needs inverse telecine, so the option softens it. Adds one column through a migration, off for every existing library.

- Leave interlaced video alone instead of re-encoding it combed (#507). A source ffprobe reports as interlaced kept its woven pictures through a re-encode but was written as progressive, so players stopped deinterlacing it and it played combed, while verification, including VMAF, still passed because both sides were compared weave to weave. Those files are now skipped with the reason shown, and super-resolution refuses them. Track cleanup, which copies the video, still applies. Files probed earlier are checked when they reach the queue, previews of such a source say a real job would leave it untouched, and calibration no longer offers them. A queued job that a worker can't take because it is no longer eligible is now skipped with its reason, as the local dispatcher already did, instead of staying queued; the Queue page shows why a skipped job stopped. A source reporting an unknown field order is not refused, because modern codecs commonly report that; a sample of a real library was mostly unknown or progressive. Adds one nullable column through a migration.
- Queue a single file from its Inventory details (#507), through `POST /api/media/{id}/enqueue`. Choosing a file only overrides "optimise automatically" being off: every eligibility rule, exclusion and reservation still applies, scheduling, playback holds and capacity still decide when it runs, and a previously failed file is retried from its own job. Retrying a job no longer queues a second job for a file that already has an active one.

- Add the reversible exact-copy move behind no endpoint (#397). A prepared copy moves into a quarantine folder inside its library by a rename that cannot copy or overwrite, after a full preflight, and restores to its exact path. Nothing is deleted. An interrupted action is resolved from where the files actually are, and anything uncertain keeps its reservations for the operator. Library scans skip the quarantine folder. Cleanup stays unavailable until the endpoint and review screen ship.

- Record the closing checkpoint for audio and image quality-first parity (#332): what shipped, and the limits that stay, such as no calibrated universal target and no assessment of surround kept without a downmix. Exact-copy cleanup (#397) becomes the active priority.
- Verified cross-filesystem replacement is now on by default, and the setting finally works. Separate bind mounts are a normal Docker layout, so replacements across them use the slower verified copy, which deletes the source only after proving the copy identical. The old check could not detect these mounts, so the setting never refused anything and setup wrongly reported such replacements as blocked. Existing saved values are migrated to on, matching what those installs were already doing; turning it off now really does refuse them.
- Read the facts the exact-copy cleanup rule judges directly from disk (#397): link counts, file identity, a fresh full hash, filesystem identity and write access, with disc structures classified as not standalone. This only reads; nothing calls it yet and cleanup actions stay disabled.

- Replacement never deletes a source before its copy is verified. Between separate Docker bind mounts, such as `/data`, `/trash` and `/work`, the kernel refuses a rename even on one filesystem, and .NET's file move then silently copied and deleted the source with no content check. The verified copy path was never reached and every such move was recorded as an atomic rename. Moves now use a rename that cannot copy or overwrite; anything else goes through the SHA-256 verified copy, which removes the source only after the copy is proved identical, and is recorded as cross-filesystem. These moves take longer because both files are hashed. Replacements already hash the quarantined original and the installed file after moving, so existing results stay trustworthy.

- Reclaim the sample workspace of a search interrupted by a server restart (#332). An adaptive-quality, soundtrack or verification-reference search stopped by a restart or redeploy left its samples in the work folder forever; startup recovery now removes that job's own marked workspaces when it requeues the job, and keeps anything it cannot prove is that job's. A new container acceptance case restarts the server during soundtrack selection and proves the job is requeued, selects again, leaves no scratch, and replaces and rolls back with the original unchanged.
- Duplicate-scan tests wait for background scans against a shared 60-second wall-clock deadline instead of fixed poll counts. One ran out after 250 polls on a loaded Windows runner; the cancellation wait allowed two seconds although the coordinator may take ten to flush its checkpoint (test-only).
- Separate what is specific to the Real-CUGAN engine (executable, model catalogue and invocation) from the engine-neutral super-resolution decode, batching and reassembly (#491). This prepares for a second ncnn-vulkan engine. Settings, the API and every engine argument are unchanged; the probe's temporary folder is now named `optimisarr-super-resolution-probe`.
- The shared test reader for fake-tool process ids opens the file with full sharing, so on Windows it can no longer block the fixture that is still writing the id (test-only).

- A per-title video quality chosen by adaptive VMAF is now reused only by the encoder that chose it. Automatic quality retries and recovered attempts could be claimed by another machine and encode at a number on a different encoder's scale: on Quark, a VideoToolbox quality was reused for Intel QSV and a QSV quality for NVENC, and the size check that a fresh search runs was skipped. A different encoder now searches again on its own samples, and the full encode uses the quality those samples selected; only a later quality retry steps it further. Jobs queued before this update that already hold a selected quality search once more. Adds two nullable columns through a migration.
- Previews say which quality searches they left out (#332). Throwaway previews never run the audio, image or soundtrack searches, and a preview sampled on a worker also encodes video at the saved quality. The dispatcher now records exactly which searches a real job of that library would have run that the preview did not, and the preview panel explains each one. A search the real job would not run either, such as soundtrack selection when audio is copied or for an upscale, is never reported. The preview API reports this as `skippedQualitySearches`; one nullable column is added through a migration.
- Add the rule that will gate exact-copy cleanup (#397). Before any copy moves to quarantine it must still be exactly what was reviewed, read in full now, not linked or in use, and movable by a same-filesystem rename that overwrites nothing; libraries connected to a media manager and unqualified storage are refused. The rule is tested on its own and nothing calls it yet; cleanup actions stay disabled.
- Add direct tests for choosing soundtrack bitrates for worker jobs (#332): an unfinished choice offers nothing yet, a crashed search offers the library bitrate and searches again next time, a changed setting or source is chosen again, and scratch abandoned by a stopped server is cleared once. The parity checkpoint now records that worker soundtrack selection shipped in 0.2.25.
- Process-lifetime tests share one reader for the process id a fake tool publishes, so none can read the id before it is fully written. CI failed once on this race (fixed for one test in #486); five more tests used the same unsafe read, and a macOS RAM-disk test now publishes its id atomically. Reaping assertions still require a valid id. Test-only change.

- Super-resolution preserves the source's SDR colour conversion and relative picture timing, verifies copied audio as copied, refuses linked or reused scratch attempts, and only reserves another batch when more pictures remain. Custom engine/model paths must be absolute. Container planning uses the copied audio even when the library normally converts it to AAC or Opus, retaining Matroska fallbacks for incompatible audio and ALAC. Upscales wait for review even when move-on-complete or destination overwrite is configured.

- Add experimental AI super-resolution with the Real-CUGAN engine (#465, by @arbaleast). It is off by default, and one switch in Settings gates it: while off, its settings are hidden, nothing runs the engine, and libraries that opted in behave normally. Each library opts in from its own section. The x86-64 server image bundles realcugan-ncnn-vulkan 20220728, verified by checksum, with Vulkan and Mesa drivers. Jobs run on the server only, as a bounded stream of batches, so scratch never grows with the video's length, and attachments such as subtitle fonts are kept and checked. 8-bit and 10-bit 4:2:0 video are supported (a 10-bit source is dithered into the engine's 8-bit pictures and encoded back to 10-bit); other layouts, anamorphic, rotated, HDR and variable-frame-rate video are refused. The size-saving gates are off for upscaled candidates. Each library chooses how VMAF judges upscales (catch broken frames by default, the full gate, or off), because VMAF measures closeness to the original, which upscaling changes on purpose; structural checks always apply, and upscaled results always wait for review before replacement. Backups never switch the engine on or set its paths.

## 0.2.25 - 2026-11-02

- Soundtrack release checks select each worker's proved encoder policy and encoder defaults, allowing Mac and NVIDIA workers to claim their test jobs instead of waiting behind CPU-only policy or an unsupported CPU preset. Local cases explicitly restore CPU mode. Media assessment and replacement gates are unchanged. The soundtrack fixture video is now 320×180 instead of 64×64, which NVENC refused as below its minimum frame size.
- The Windows acceptance worker proves native quality tools and its RAM working-space budget the way the service does, so release checks can run quality-first cases on Windows. It previously reported only encoders, so the server never offered it quality-first work.
- Native worker startup qualifies its independent image, metadata and audio tools concurrently within the existing deadline. Slow metadata round trips no longer use the entire budget before the audio check starts; every probe stops before its temporary workspace is cleaned.
- Release checks start the Windows acceptance worker outside the SSH session's job object through a small guardian, because the sidecar refuses native memory inside a job it cannot measure. Windows also retires the worker and its tools if the guardian itself crashes or the worker exits before its tools. A failed launch blocks qualification instead of silently falling back.
- `release-check` accepts the versions real sidecars report: Windows `0.2.25+<commit>` and Mac `0.2.25 (<build>)`. A reported commit, full or abbreviated, must be the release commit; `unknown` or malformed versions never match, and the server health version stays numeric. Previously every Mac and Windows worker failed the version check, so a fleet release check could not pass.
- `release-check` accepts a fixed `port` so SSH workers can reach its isolated server through forwarded tunnels instead of a randomly chosen port.
- Acceptance fleet runs set each hardware worker's own encoder mode for its video and running-cancellation cases. They previously forced CPU mode, which since #425 binds every machine to software encoding, so VideoToolbox and NVENC workers could never claim their jobs.

- Refresh operator and user documentation for current worker protocols, soundtrack assessment,
  release qualification, backups, navigation and bulk actions, with regenerated fabricated web
  captures. Calm library settings with content icons, clearer media and codec labels, tooltip-based
  audio caveats and an explicit explanation of the locked soundtrack gate.

- Tidy the queue status strip. The state reads in normal case instead of capitals (for example Holding), sits directly above its reason beside the playback artwork, and lines up with the counts. The playback link no longer shows a permanent underline, and the workers state is now called Encoding on workers so it no longer repeats the On workers count beside it.

- Restore soundtrack quality checks for audio that starts a few milliseconds after the picture. Near-start windows count the requested samples after trimming the start, while retaining Opus decoder pre-roll and the existing timing checks. Generated acceptance now covers two tracks starting 22 ms late.

- Keep font attachments out of probe data so subtitle fonts cannot block soundtrack verification or bloat library scans. FLAC tracks with Matroska statistics still use their exact sample count, read through a small audio-only probe on the server and workers.

- Fix soundtrack quality refusals for Matroska FLAC statistics that omit the last frame and Opus tracks starting before zero (#476, #474). FLAC uses its exact sample count while keeping the 100 ms duration limit; near-start samples retain decoder pre-roll and trim on the picture timeline on both sides. Soundtrack workers now require protocol 14 and version 2 preparation evidence. Missing or conflicting FLAC sample counts still fail closed.

- Add an isolated release regression command with required worker/artifact coverage, native-only regression routing and redacted JSON/Markdown summaries. Full corpus data and reports remain local; missing release evidence blocks qualification.

- Add private checksum-pinned house clips that retain real timing/metadata quirks with explicit
  pass, expected refusal or search-fallback outcomes. Mixed disposable worker launchers share one
  test server and require every named identity. The negative-start Opus first-window defect (#474)
  was fixed in #478; its house example now requires a measured passing outcome.

- Expand public soundtrack acceptance fixtures with lossy AAC search/gate paths, titled MP4 output, near-full-scale AAC decode overs, FFmpeg-emulated mkvpropedit statistics and mono downmix assessment. Each case proves the source property before checking measured evidence and replacement/rollback.

- Make the library workflow bar easier to follow. The stage you are editing is now filled with the accent colour instead of a faint outline, and the bar stays visible on the Candidates and Excluded tabs, so every part of a library's configuration keeps the same way into each stage.

- Added a roadmap item for a release regression check before every release, prompted by the
  real-media defects fixed in #466 and #469–#472. The implemented command combines generated
  fixtures, a local-only house corpus, the exact published image, configured acceptance launchers
  and package receipts for every named worker, with a redacted published summary. Installed-package,
  signing and upgrade/recovery qualification remain separate requirements. The release checklist
  requires that summary before publication. The Opus first-window finding (#474) was fixed in #478.

- Assess surround and mono soundtracks that a library downmixes to stereo (#332). The soundtrack gate and per-soundtrack bitrate selection previously refused every retained surround track, which left most surround video unassessable. With **Downmix surround to stereo** on, a surround track with a known channel layout (or a mono track) is now measured against the source through the same `-ac 2` downmix the encode applied, so the score measures codec loss rather than the downmix the library chose. One argument list drives the encode and every reference, the evidence records the source channels and a distinct preparation, and workers need sidecar protocol 13. Surround with an unknown layout, a downmixed track with an explicit audio filter, and surround kept without a downmix stay unassessable.

- Measure audio whose decoded peaks rise slightly above full scale. Loud lossy soundtracks decode with overs, and the Zimtohrli helper refused any sample outside ±1.0, so a real Buffy episode's English track could not be measured: its bitrate search fell back, and a soundtrack gate window landing on those peaks would block replacement as unmeasurable. The helper now accepts finite samples up to +12 dBFS and still refuses anything beyond that as corrupt input. The pinned Zimtohrli revision is unchanged; the helper is rebuilt into the server image and every sidecar.

- Fix per-soundtrack bitrate selection and the soundtrack quality gate on real library media (#332). Testing on real TV episodes found every sample refused on lossy sources, because a window cut from AAC landed hundreds of samples off its length; each window is now cut sample-exact and every candidate bitrate encodes that same cut. The gate no longer refuses tracks whose duration mkvmerge or mkvpropedit stored only as `DURATION-eng`, outputs whose copied mkvmerge statistics sit beside FFmpeg's own duration, or MP4 outputs that cannot store a track title. A library that downmixes to stereo can now enable selection: files whose retained soundtracks are all stereo are searched and the rest keep the library bitrate. Worker jobs keep the server's selection evidence, including why it fell back.

- Run per-soundtrack bitrate selection for jobs workers encode (#332). The server chooses the bitrates in the background, without holding the claim request, then offers the job with a fixed per-track command; the worker's own soundtrack gate still measures the output. Requires sidecar protocol 12, whose workers accept only `-b:a:<n>` options with whole-kbps values from 8 to 512. Worker-only libraries can now enable the setting.

- Add experimental per-soundtrack bitrate selection for video re-encodes (#332). With the soundtrack quality gate on and audio re-encoded to AAC, Opus or MP3, the server samples each retained mono/stereo soundtrack at up to four bitrates and encodes each track at the smallest one that met the limit. When any track cannot be assessed, every track keeps the library bitrate; selection never fails a job by itself, and the gate still judges the finished file. Off by default, and these jobs stay on the server until workers support the search. Queue job details show each track's chosen bitrate.

- Fix Personal quality check stalling for minutes on a remote worker with a large MP4-target source. Each worker claim re-read every queued sample's complete subtitle timeline (26 s for a 5.5 GB 4K episode), so claims outlived the worker's 30-second request and the worker showed as faulted. The answer is now remembered per unchanged source and survives a claim that gives up. The preparation page also hides this server's live CPU and GPU cards when it has no readings, instead of showing dashes while a worker does the work.

- Fix the Windows tray's More actions menu and Preferences tooltip rendering as empty boxes. They inherited the icon font from their button.

- Select multiple rows to retry/remove queue jobs, exclude candidates or inventory files, lift exclusions, or re-probe inventory files in the background (#450). Confirmations explain the scope and active-job stops; results retain per-file failures. Selections keep earlier picks at the 200-row limit. Probe batches have bounded admission, cancellation and recoverable progress monitoring, and distinguish skipped, failed and unfinished work. Excluding files retains replacement history; a committed stop remains recorded if cleanup defers removal. Original media and replacement/rollback safeguards are preserved. Contributed by [arbaleast](https://github.com/arbaleast) in #451.

- The web UI now follows the browser or system light and dark theme by default, and follows it changing while the page is open: no reload, and no flash of the wrong scheme on the first paint, because the scheme is settled before the app boots. The theme control still pins a scheme when asked — it walks follow-the-system, light and dark, and hands the page back to the system — and a stored light or dark choice is kept, so an existing preference survives. The control describes its current setting for assistive technology, and unavailable theme preferences have safe fallbacks. Contributed by [arbaleast](https://github.com/arbaleast) in #449.

- Fix Find duplicates progress so it advances during large-file reads and starts with the actual same-size candidate totals. Cached and skipped files count toward progress; cancelling midway through a file counts only the bytes read so far. The themed bar shows queued work and a percentage without claiming completion early. Clarify identical-group counts, review states and copy locations. Library cards group Scan and Find duplicates at the foot, with distinct icons and aligned actions. Duplicate review still saves preferences only; no file actions are enabled.

- Confirm queue replacements on the page instead of relying on browser popups. Keep single and bulk refusal reasons, including dry-run mode, visible with retry and cancel actions; long errors can scroll and an empty bulk result closes without claiming a replacement. Originals and verification safeguards are unchanged. Contributed by [balfourwong](https://github.com/balfourwong) in [#463](https://github.com/Jellman86/optimisarr/pull/463).

- Keep keyboard focus with Personal quality check as preparation, comparison and results replace each other (#441). Next unrated sample now leads to its rating controls; errors and successful Apply are announced, and playback/status failures offer another check. Keep the sample deck readable with enlarged text, improve dark-theme primary-button hover contrast and separate the preset Apply explanation cleanly. Refresh video, photo and music evidence across themes, narrow layouts and 200% text/zoom-equivalent layouts.

- Reconcile the roadmap and audio/image parity checkpoint with the 0.2.24 release, selected installed-host evidence and archived journal decision. Retained-soundtrack selection and the remaining UI/source/lifetime acceptance stay explicit follow-ups.

- Add candidate-only absolute-frame offsets to the retained-file diagnostic, so a suspected video shift can be checked independently of input seeking (#454). The source window and production verification rules are unchanged.

- Show “Waiting for capacity” on a connected Mac worker advertising zero working capacity, with guidance to check the work folder and memory pressure (#458). It is not shown while a job is running, because a running job can legitimately hold the remaining capacity. The capacity readout no longer implies that this value is raw free disk space. Resource admission, pairing and running jobs are unchanged.

- Correct fourteen Simplified Chinese UI strings. "Custom" no longer reads 风俗, the "Scott's" preset keeps the name in Latin script, the clipping label retains the meaning of introduced clipping and its hint reads more naturally, "Verification gates" and "Base URL" no longer use 门 and 底座, the enqueue button and its two related strings read 加入处理队列, and the schedule window uses 开始时间 and 结束时间 with an equal-times hint that starts from the two fields. Keys, placeholders and every other string are unchanged. Contributed by [arbaleast](https://github.com/arbaleast) in [#446](https://github.com/Jellman86/optimisarr/pull/446).

## 0.2.24 - 2026-10-24

Protocol 11 audio/image worker placement is enabled in this release. Entries below
also retain intermediate development milestones: earlier statements about disabled
placement or unconnected journals describe those stages, not the final release.
The unused .NET durable journal was archived; Windows/Linux workers retain live
resource admission and owned-scratch recovery. Full audio/image parity and
power-loss durability are not release claims.

- Fix Windows audio quality measurement under long scratch paths (#447). The native helper now uses extended-length paths for PCM inputs and its report, retaining Unicode names, exclusive report creation and all quality gates.

- Personal quality check video can now be inspected close up and compared quickly (#441). Video has the same Fit, zoom, 1:1 and drag-to-pan controls as photos. Zoom, position and playback time carry over when you switch samples. Full screen now has its own O/A/B/C/D switcher, and pressing O or a sample's letter switches from anywhere on the page. A switch still shows the new sample only after it has loaded and reached the same moment. Pausing now settles the picture on the exact frame other samples will seek to, and a seek the browser cannot complete is reported as a playback error instead of being shown as a matched frame. Blind labels, diagnostics, rating, encoding and original-file safety are unchanged.
- Polish Personal quality check for video, photos and music (#441). A step indicator shows where you are. Music asks how a sample *sounds*, rates "Audibly worse" and uses excerpts and a compact listening header instead of an empty video stage. Rating waits until a sample switch has finished, so it always applies to the sample on screen; unrated samples are marked and "Next unrated sample" steps through them. Photos gain explicit Fit and 1:1 controls. Results lead with the recommendation and how your ratings chose it. They show the exact library setting before and after Apply, label the saving as an estimate, and say that Apply only changes that setting for future work. VMAF is marked as reference evidence. "Check another file" starts over after a result or failure. The revealed result now reports the saved setting it would replace; blind labels, verification, freshness checks and original-file safety are unchanged.

- Record the current Personal quality check UI for video, photos and music as a Playwright-captured baseline for the planned usability polish; application behavior is unchanged.

- Make the interactive worker-claim regression accept a sample that finishes preparing on the first request. The test retains and verifies that lease instead of discarding it because preparation completed faster than expected; production dispatch behavior is unchanged.

- Make the Mac helper-shutdown regression check actual process death and reject the fixture's natural-exit fallback, avoiding a CI scheduling failure at a six-second wall-clock cutoff. Runtime shutdown deadlines and resource-retirement rules are unchanged.

- Run remote Mac acceptance without unlocking the login keychain: disposable workers use a process-owned checkpoint keychain and recover only isolated test scratch roots. Signed builds can explicitly select a temporary signing keychain loaded from the authorized certificate backup, without changing the user's default keychain or search list. A locked or missing checkpoint keychain still blocks work.

- Prepare worker preview and Personal quality check samples in the background instead of inside the worker's request for work. On very large originals (30–50 GB) the old in-request preparation outlived the worker's 30-second request limit, was discarded, and restarted on every poll, so the sample never started. The sample is also identified by size and modification time instead of hashing the whole original twice; it is disposable and can never replace the original. Fixes the follow-up reported on #428.

- Archive the never-connected durable .NET native-work journal: the ledger and checkpoint, Linux and experimental Windows storage adapters, bootstrap, physical-volume pool mode and power-cut/process-death fixtures (about 216 shared-worker and 35 backend tests). No worker used it; Windows and Linux workers keep in-process reservations, owned-scratch crash recovery and live capacity readings. The code is preserved at the `archive/dotnet-native-work-journal` tag. The macOS sidecar's Swift accounting journal is unaffected and remains in use.

- Choose how music and photo libraries pick quality under **Encode → How quality is chosen**, matching video: a fixed setting, or the smallest file that meets a quality target (experimental). Choosing a target turns on its measurement and gate and sets the target in the same place; Verify keeps those checks locked on with a pointer back. Photo targets show the SSIMULACRA2 authors' published scale (90 very high, 70 high, 50 medium, 30 low), audio targets keep explicit uncalibrated limits, and a configured SSIM floor that can block every setting is called out up front. The photo Images page now shows the preset's output format and quality, and the Encode summary notes a quality target.

- Audio and image job details lead with the outcome of a quality-first search ("Chose 64 kbps, the smallest of 4 tested settings that met your target"), mark the chosen candidate and list candidates in order. When no tested setting met the target, the failure no longer advises retrying at higher quality; it says the highest setting was already tried and suggests lowering the target or SSIM floor. Video-only Encoder and Video quality rows are hidden when empty, and quality scores show useful precision (three significant figures for audio distances, one decimal for SSIMULACRA2).

- Find duplicates is easier to read: each group is named after the file (from the library being reviewed) with its copy count and size, the SHA-256 moves to a tooltip, the library comparison choice starts open, and per-copy "one file name reported" and content-read timestamps are no longer shown. The page now uses the same "Find duplicates" name as the button that opens it.

- Personal quality check explains an empty source list truthfully: files need to be probed, and videos at least 48 seconds or audio at least 60 seconds long (previously it only said to scan and probe). Temporary stream verification, which breaks blindness, now sits in a collapsed Troubleshooting options section and no longer refers to a video player for audio. The audio Encode page's Audio channels group gets its own box instead of a stray heading and repeated description.

- Redesign the "paused for playback" panel. When Plex, Jellyfin or Emby playback holds the queue, the Queue and Dashboard now say "Waiting for playback to finish" with a one-line explanation, and each session card shows the title, who is watching and where, and chips for the server and Playing/Paused state. The Dashboard's In flight card shows these sessions instead of a single sentence. Screen readers still hear each card as one line.

- Bundle ExifTool 13.55 (official self-contained Windows build, pinned by SHA-256) in the Windows sidecar installer. Without it Windows workers could not prove image metadata preservation and were never offered image jobs. The installer smoke test checks the bundled version, and the Windows corresponding-source package now includes the ExifTool source.

- Enable protocol 11 so quality-first audio and still-image jobs can run on compatible paired workers. The server, Windows/Linux sidecars and Mac sidecar now advertise it; older workers keep refusing these jobs and they stay on the server or wait under worker-only placement. Workers use their existing in-process resource accounting and owned-scratch crash recovery. The server's independent final verification still gates every replacement. Operator decision, 21 October 2026: crash and restart recovery is the qualification bar for this home-lab worker path; power-loss durability is a recorded limit, not a release gate, and the unconnected journal storage stays unwired.

- Personal quality checks now compare quality levels using the saved video codec, container and settings by default. Applying a result changes only quality. The previous cross-codec comparison is available through an explicit Compare presets option; stale results are rejected if resolved library settings change. Fixes #427.
- Allow video previews and video personal quality samples to run on compatible workers using the library placement and CPU policy. Workers receive bounded source segments and verify every transferred frame; disposable outputs stay separate from replaceable work. Fixes #428. Worker-only interactive jobs wait when workers are unavailable, and browser comparisons use the same bounded reference as the worker.
- Preserve the demuxer video clock during full decode health checks so valid VideoToolbox output cannot fail because the null muxer rounds timestamps. Full decoded-picture counts and candidate packet-timestamp gates still apply.

- Skip symbolic links and linked directories during library scans, and recheck saved source paths before media reads, worker transfers, probes, work preparation and replacement/rollback recovery. Blocked paths retain their inventory and recovery records. Library roots must be real directories; operator-owned ancestors above a configured root remain trusted. These checks reject visible aliases but do not prevent concurrent filesystem path swaps; the remaining confinement work and broader security priorities are recorded in the roadmap.

- Record current-source JPEG/WebP workflow acceptance on native Windows and the signed Mac runtime with live memory, committed-response replay, final verification, repeat replacement and exact rollback. Mac trials pass on disk and actual RAM storage with retired volumes and empty accounting afterward. Installed-package lifecycle remains unqualified.

- Record fresh native Mac and Picard qualification of the current scratch-ownership source, including the Windows journal process-death matrix. Both hosts are reachable again; physical Linux ARM64 and packaged job lifecycle acceptance remain separate.

- Use the verified Linux ARM64 directory and no-follow flags for native scratch ownership, matching the journal's architecture-aware checks. Scratch directory walks and file opens no longer substitute x86-64 flags on ARM64; unverified Linux architectures refuse those opens. Exclusive creation, inherited writer guards and nonblocking special-file refusal retain their existing behavior. ARM64 syscall behavior is checked under emulation; a physical Linux ARM64 worker remains unqualified.

- Keep VMAF progress reads and decoder cleanup independent of a busy caller's async context. Advancing decodes no longer report a false idle timeout for that scheduling condition, and genuinely stalled decoders can still be stopped promptly. Watchdog deadlines and required quality evidence are unchanged.

- Add 49 native Windows journal process-death regressions covering partial provisioning, both checkpoint writes and interrupted recovery of authorized old/new snapshots. Picard executes the actual killed-process matrix; power-loss durability and standalone wiring remain unqualified, and protocol 11 stays disabled.

- Fix the Linux native-work journal's persisted identity so a store reopens after a Btrfs or ext4 remount/reboot: the binding key now uses the volume's UUID-derived `f_fsid` instead of the per-mount anonymous device number that changed between boots and refused an intact journal. XFS and ZFS keep device-bound keys and fail closed on a changed device; their remount stability remains unqualified. Same-process identity checks are unchanged, stores provisioned under the old key format refuse rather than migrate, and protocol 11 stays disabled.

- Add an unconnected Linux-only native-work journal bootstrap/restoration foundation: normal opening never creates or repairs authority, explicit operator provisioning is a separate call, and every unreleased obligation is restored into an unpublished physical-ID pool before the journal and pool can be used together. It has no standalone service or admission callers, refuses Windows/Darwin before filesystem access, and does not establish power-loss qualification or enable protocol 11.

- Add an unconnected experimental Windows native-work journal storage candidate for NTFS: journal-specific no-follow handle walk with retained ancestors, private protected ACLs created with each object, 128-bit file identities, an exclusive coordinator handle, write-through temporary files renamed by pinned handles, and exact readback at every boundary. Independent review rejected an earlier directory-flush design; this candidate claims same-OS identity, security and fail-closed recovery only — power-loss durability through the rename sequence is not established and needs physical power-cut qualification before standalone wiring. Protocol 11 stays disabled.

- Add durable Linux native-work journal storage with ABI-correct open flags (x86-64 and arm64; unverified ABIs fail closed), private owner-only journal/checkpoint directories, an exclusive coordinator lock, and fsync-ordered replacement with exact readback. Standalone bootstrap/admission wiring, other-platform durable adapters and package qualification remain unfinished; protocol 11 stays disabled.

- Separate missing-VMAF-report qualification from short startup watchdog timing. Native Windows logging failures now retain synthetic write IDs and exception evidence without replaying entries or relaxing the exact-entry assertion; the latest access-denied cause remains unconfirmed.

- Add a serialized shared native-work journal transaction boundary. Uncertain writes stop further effects, expired write scopes cannot authorize work, and shutdown retains ownership through actual body completion and retirement. Durable OS storage is provided for Linux (above); Windows/macOS durable adapters, bootstrap and standalone integration remain pending.

- Add explicit physical-volume resource pools with bounded opaque IDs. Path and physical-ID APIs cannot mix accounting namespaces, and refused restoration cannot silently discard existing charges. Physical capacity capture and standalone coordinator wiring remain pending.

- Add an immutable, bounded shared native-work ledger and independent-checkpoint transition rules. Unsafe phase changes, rewritten obligations, overflow and older ledger copies are refused. Durable Linux storage is provided (above); Windows/macOS durable storage and standalone startup integration remain pending.

- Add scoped, accounted capability workspaces with replayable retirement receipts. Surviving probe tools retain ownership after parent death, and generic cleanup cannot erase their accounting evidence. Standalone durable coordinator integration remains pending.

- Make live RAM retirement qualification replay the original physical receipt after unmount and retain the full receipt when cleanup is unconfirmed. Mounted-volume and wrong-owner refusal checks remain mandatory; production retirement behavior is unchanged.

- Add owner-keyed, idempotent resource restoration as a foundation for standalone worker recovery. Conflicting charges and overflow are refused, and volume-path separators cannot hide disk reservations. Durable persistence and worker integration remain pending.

- Make worker shutdown qualification reliable under load: readiness records become visible only when complete, and RAM tests distinguish queued work from an operation already in flight. Production retirement deadlines are unchanged.

- Shared worker encodes and probes now retain process ownership until confirmed direct-child exit, including cancellation, reader failure and failed tree termination. Progress observer failures no longer stop pipe drainage, captured text is bounded, and incomplete probe or capability output cannot count as successful evidence. Descendant retirement and standalone durable resource accounting remain separate qualification work.

- Connect native Mac startup and job execution to one independently anchored accounting runtime. Unconfirmed recovery pauses new claims, surviving tools retain resource charges, and RAM/disk work uses registry-backed helper scopes. Recovery holds missing or recreated coordinator metadata; late claims after disconnect acknowledge interruption independently. Full packaged lifecycle and parity qualification remain pending; protocol 11 stays disabled.

- Add registry-backed native Mac RAM creation with durable allocation and mount checkpoints. Cancellation retains the original device pin and accounting until owned commands actually end; recovery can retire a mounted volume before helper preparation. Signed hard-exit fixtures cover both boundaries. Connected runtime and packaged lifecycle qualification remain pending.

- Preserve native Mac RAM allocations interrupted before filesystem preparation. Owner-bound partial receipts retain accounting through uncertain cleanup and cannot authorize formatting or unmounting. Journal close explicitly releases its coordinator lock across transient inherited descriptors. Full connected runtime qualification remains pending.

- Add an independent Keychain checkpoint for native Mac accounting. Interrupted writes reconcile only their recorded old/new snapshots, while missing anchors and older ledger copies cannot discard outstanding work. Legacy credential and accounting operations share verified prompt suppression. Connected runtime and packaged lifecycle qualification remain pending.

- Add identity-bound Mac RAM retirement using retained device and volume handles, with explicit RAM-source provenance. Busy writers veto cleanup, reused disk names cannot redirect it, and interrupted unmount/eject operations replay without forcing removal. OS-tool output and inherited pipe readers are bounded; idle pipes no longer occupy shared worker threads. Physical component tests pass; full connected runtime and packaged app-crash qualification remain pending.

- Add the Swift foundation for durable native-work accounting: restart restores outstanding grants, busy or uncertain owners stay charged, and replay reconciles receipts before RAM retirement. Atomic journal updates fail closed on changed files or unconfirmed durability. Connected runtime qualification remains pending; protocol 11 stays disabled.

- Add a replayable native-helper retirement contract bound to the parent's run and physical workspace. Surviving tools, changed ownership and missing evidence cannot confirm cleanup. Connected runtime and packaged lifecycle qualification remain in progress; protocol 11 stays disabled.

- Mac native jobs now acknowledge cancellation and helper failure as an interruption, including stops during requirements, ownership recovery and RAM preparation. The final request runs independently of job cancellation; failed acknowledgements remain unconfirmed. Surviving-tool resource accounting remains under qualification before protocol 11 can be enabled.

- Local audio/image quality-first jobs now wait for available memory and working space, preserve retry minima and resume after capacity returns. Queue details explain the wait in every language.


- Sources or candidates changed or removed during quality search, upload or final verification now stop the attempt without increasing media failures or spending another quality retry; saved diagnostics remain available.


- Native Linux quality-first workers now resolve the actual memory-controller mount and respect legacy/hybrid hierarchies, visible parent limits and v2 pressure limits; unresolved capacity holds work.


- Worker uploads now fence staging creation, bounded appends and interrupted cleanup against duplicate reservations and changed assignments. Persistent completion seals prevent another coordinator changing staged bytes during hashing, and resumable retries preserve and finish promoted candidates after an interrupted commit.

### Added

- Opus re-encodes now map a source that declares the `5.1(side)` surround layout onto the standard 5.1 order, so the encoded track's surround channels sit where the file's own layout says they do. Only the channel order changes: no audio is mixed, remapped or dropped, and the output keeps the source's six channels. **Normalise Opus surround layout** (**Configure → Encode → Audio & subtitles**) turns the conversion off per library. Non-Opus encoders, stereo downmixes, and sources that report no layout or disagree between tracks are left alone, and every job records the audio filter it applied next to its FFmpeg command.
- Mac FFmpeg now bundles the pinned WebP encoder. Package acceptance proves JPEG/WebP metadata round trips, exact alpha in both WebP modes and exact lossless colour. Corresponding-source archives now accept immutable annotated-tag object pins while refusing moving tag names; completed media-tool checks precede publication of build provenance.


- Mac app builds now include the self-contained native quality helper, exact runtime notices and pinned ExifTool modules. Nested native code is signed before the app, with JIT limited to the helper in hardened builds. Relocated package checks exercise JPEG metadata preservation, both metrics and managed startup without Homebrew or an installed .NET runtime. Full packaged-job, restart and remaining parity gates still keep protocol 11 disabled.


- Audio quality qualification and measurement now restrict FFmpeg/ffprobe to local media containers before opening originals or candidates. Playlist sources cannot use secondary files to pass a file-bound assessment; supported soundtrack containers and independent verification gates remain intact.

- Mac workers collect image and audio tool proof through the shared native helper when bundled, refresh live memory and chosen-disk capacity at pairing and each check-in, and subtract active app reservations. Missing or ambiguous proof cannot advertise native tools. Unpairing, sleeping and quitting cancel pending native qualification; protocol 11 remains disabled pending package and workflow qualification.

- The Mac job runner now routes native audio/image searches through the shared engine, preserving the frozen contract and checking its lease before media work. Live memory and shared disk/RAM reservations govern admission; failed RAM ejection retains its allocation. Capacity hand-backs pause claims while check-ins continue, and progress never invents missing byte counts. Automatic protocol-11 placement remains disabled pending capability, restart and package qualification.

- Native clients can ask the shared helper for a validated job's memory/workspace requirements without sending credentials or starting media tools. Swift consumes this bounded reply, keeping resource policy in the shared engine. Its frame parser now has an explicit initializer compatible with the CI Swift compiler.

- Add the Swift bridge for the shared native quality helper, with private bounded requests, matching terminal/exit checks and cancellable pipes. A shared RAM/native ledger and live Mac memory estimate prevent double allocation; existing RAM jobs use disk when live capacity is unavailable. Automatic claims and signed native bundles remain gated.

- Add a self-contained native-client helper that reuses the shared audio/image search and verification engine through bounded private pipes. Parent exit, stop signals and blocked console pipes cancel owned work and clean scratch. Swift integration and signed bundle qualification remain in progress; protocol 11 stays disabled.

- Shared .NET workers qualify native image encoders, pinned audio/image metrics, compressed ICC/EXIF copying and marker readback on synthetic fixtures. Pairing and heartbeats report that proof plus current memory and working-space capacity. Native assignment accounts for RAM-backed scratch and waits when capacity is unknown or insufficient; a resource refusal briefly holds further claims while heartbeats continue. Automatic protocol-11 placement remains disabled pending the remaining clients and packages.

- Experimental local image and standalone audio quality-first searches test up to four compression settings against explicit perceptual targets before the final encode. Search evidence remains separate from final verification; existing libraries keep fixed settings. Worker search and soundtrack selection remain under implementation.
- Add bounded worker capability and lease-search storage, replay-safe perceptual search rules and strict image verification evidence as a worker foundation. Native search placement remains disabled until all clients implement it.
- Add the server-side audio/image search exchange with frozen encoder commands, source and attempt fences, replay-safe progress, measurement workspace admission and delivery blocked until selection settles. Protocol 11 stays disabled pending native clients.
- Add native audio/image probe execution with original qualification before encoding, canonical bounded commands, lossless audio references, raw auxiliary measurements and disposable scratch cleanup. The shared .NET reporting transport bounds requests/responses and distinguishes replayable network interruptions from terminal refusals; worker-loop integration remains gated.
- Add the shared native search session: replay committed measurements after a lost response, bound repeated outages, reject changed contracts or premature selection, and independently compare the final command with its frozen claim. It remains unconnected to automatic worker claims pending capability and resource admission.
- Connect the shared .NET job runner to native audio/image selection under lease renewal, with independent final verification, image metadata and markers prepared before hashing, exact source-transfer limits and peak memory/workspace reservations. Unknown capacity holds the job before fetching. Automatic placement remains disabled pending capability collection, placement, Swift and package qualification.
- Completed quality probes are retained during a search and after cancellation. A sole final perceptual-quality failure can trigger one higher-fidelity retry, preserving the rejected attempt and every independent safety check.

- Add the first exact-copy cleanup safety foundation: durable rollback intent, independent retention and reservations that survive restart. File actions remain unavailable while D3 concurrency and recovery qualification continues.

- Libraries offer **Find duplicates**, with explicit cross-library scope and artwork-rich physical-copy review. Keeper choices can be selected manually, kept in full or chosen by preferred library, then saved; ignored groups and choices survive unchanged rescans. Changed evidence invalidates choices. Overlapping roots and hard-link aliases do not inflate copy counts. These are review preferences only; no media files are changed.

- Exact copies reviews retain their latest results across server restarts, reuse unchanged complete SHA-256 reads and offer a full-content refresh. Reports show original content-read dates, reused counts, changed-inventory warnings and paginated groups. Interrupted scans retain completed checkpoints for the next explicit scan. Detection remains read-only.

- Experimental image quality reports use pinned SSIMULACRA2 for supported SDR PNG, JPEG and WebP stills. Photo and mixed libraries can separately enable a replacement gate with an explicit minimum score. Reports show complete dimensions and independent transparency checks; unavailable evidence blocks an enabled gate. Existing SSIM and metadata settings remain unchanged, and both new controls start off.


### Documentation

- Reconcile audio/image parity and dedupe tracking with delivered draft work, current test evidence, remaining qualification and the paused handoff.

- Record 0.2.23 package, installed fleet and physical media acceptance separately from development tests, and synchronize the released screenshot gallery and capture manifests.

- Refresh the roadmap status to 2026-10-18: diagnostics #242 closed as shipped, audio/image parity #332 remains the active priority with Picard and Mac test hosts reachable again, and dedupe file actions remain deferred with no cleanup enabled.

### Development tools

- Update the pinned VMAF FFmpeg base image to 9.0.2-1, Playwright to 1.64, Svelte and Vite patches, the xUnit Visual Studio runner to 4.0.1, and the CI runner-hardening action to 2.22.1. Verification thresholds and media behaviour are unchanged.

### Fixed

- Interrupted native audio/image work now returns its lease promptly, including when its parent exits or cancels before execution. A replay-safe interruption reason preserves committed reports and retry intent without counting crashes as file refusals or delaying a restored worker with a capacity cooldown. Failed hand-back acknowledgements remain unconfirmed.


- Native audio/image work now keeps an inherited ownership guard through search and verification. Restart recovery preserves surviving writers, refuses redirected or shared files and resumes recorded partial cleanup. Mac startup and folder changes recover owned work before capacity checks; busy RAM volumes retain their allocation instead of being forcibly detached. Package checks permit only the empty persistent coordinator and retain working files after a failed helper.


- Temporary worker capacity returns now retain their retry pause without counting as permanent file-refusal opinions. Three low-memory workers can no longer bar a job from every worker. Capacity returns are replay-safe, preserve cancellation and retry intent, and keep the original release API intact.

- The Mac worker now refuses unreadable or unsupported quality-search instructions as a whole. It confirms the hand-back before treating that claim as finished; an unconfirmed claim drains new work and blocks automatic shutdown while check-ins continue. In-flight claims are also handed back when another job becomes unconfirmed.

- Native Windows quality work now waits when process-job ancestry prevents proving available memory. Physical nested-job tests caught an inner limit hiding a stricter outer limit; unresolved capacity no longer borrows the host estimate.

- Higher-quality audio/image retries now search again on the current encoder above their retained fidelity minimum. Changed sources or targets and missing retry intent hold safely; reports distinguish the minimum from the measured selection in every locale.
- The browser graphics-loss fixture deliberately retains a retired context and injects failure only into live renderers, preserving its fallback and no-recreation checks.

- Worker image-search reports consistently identify the worker as the measurement location, including original assessments and nested probe details. The receiver determines provenance rather than accepting a raw tool label.

- The decoder-output stress test uses a separate bounded drain deadline, avoiding spurious watchdog failures under CI load while preserving dedicated stall checks.

- Final image verification checks the frozen target format as well as readability, dimensions and quality; a different codec under the requested filename cannot pass.

- Native tool capture decodes UTF-8 explicitly on Windows. Metadata acceptance fixtures prepare an atomic replacement so container ownership cannot prevent qualification.

- Required image metadata inspection uses grouped JSON, rejects incomplete tool output and qualifies quality-first sources before encoding without spending media failure counts. Container builds explicitly include and check compressed-metadata support.
- Image metadata copying preserves the complete binary ICC profile. Copying its individual read-only fields could report success while dropping the profile; colour-profile and EXIF retention now have independent real-media regression coverage.

- Image metric instances share one memory lane per process. Image metadata reads and writes bound tool output and reap stopped children before returning from cancellation.

- Standalone audio quality checks preserve decoder priming and exact window samples at zero and fractional seeks; video soundtracks retain their demuxer-relative picture origin. Loudness checks use the finished measurement summary and distinguish measured silence from missing true-peak evidence.
- Owned preparation refusals retain files and diagnostics without spending the source's failure/exclusion budget or a quality retry.
- Remote workers now honour the queue's **CPU** encoder mode (#425): a worker that proved both a CPU and a hardware encoder is given its CPU encoder (for example `libx265` instead of `hevc_nvenc`), and a worker with no proved CPU encoder is not offered video re-encodes while CPU mode is set. Vendor modes still describe the server's GPU, so under Auto or a vendor mode each worker keeps the best hardware it proved.

- Library probing now refuses indirect playlist/manifest formats (such as DASH or HLS files carrying a media extension). A manifest's referenced segments live outside the hashed original, so they can no longer supply probe facts for a file they are not part of; every supported single-file container continues to probe normally.

- Diagnostic exports retain the typed image perceptual-quality policy (reporting, gate and minimum score) captured with each attempt, so an exported snapshot still shows the complete gate policy after library settings change. Unknown and free-text fields remain excluded.

- Simplified Chinese terminology is consistent for secrets, dry-run, duplicates and remote workers, correcting machine-translation errors (for example "token" no longer reads as a cryptocurrency token). The Recent results savings column and the quality-slider endpoint are also worded as space saved and higher quality rather than file saving and sharpening.

- Adaptive samples and disposable preview references use owned workspaces. Cleanup retains reserved, changed or shared files and unknown folder contents. Reference encoding rejects input-path collisions and waits for cancellation to finish before cleanup; retained calibration references keep their existing lifecycle.

- Automatic decoder and higher-quality retries stop if candidate cleanup is blocked, retaining files, evidence and the retry budget. Failure and cancellation cleanup use the same reservation guard. Stale cleanup callbacks preserve newer outputs, and cleanup conflicts do not auto-exclude media.

- Queue Remove, Retry, Clear finished and Clear pending retain reserved or shared outputs and their diagnostics. Cleanup also protects live worker files, recovery paths and linked sources; deferred jobs can be retried after the conflict is resolved.

- Final VMAF sample verification recognises advancing decoding before a late sample begins, avoiding false five-minute stall failures. Stalled decoding and scoring still time out; cancellation reaps FFmpeg, and missing quality evidence still blocks replacement.

- Compare equal-frame video samples by absolute decoded picture number across all codecs, preventing seek-boundary mismatches such as 50 fps VMAF false rejections. Timestamp-based alignment checks the bounded window and refuses conflicting scene offsets; final quality and timing gates are unchanged.

- Startup cleanup preserves reserved and leased work for retry, recovers only the jobs captured at startup and leaves new comparisons intact. Failed cleanup keeps output references and diagnostics; current jobs, sources and rollback paths protect old scratch directories.

- Preview and personal quality-check cleanup defer while a file operation or unresolved duplicate reservation is active, preserving scratch files, sessions and failed-job diagnostics for retry. Expiration retries deferred sessions automatically.

- Retention cleanup and worker candidate promotion check duplicate reservations before deleting or moving files. Reserved files and failed-job diagnostics remain intact; leased and unknown active jobs also protect retained outputs.

- Job admission, retries, local claims and worker leases respect durable duplicate reservations in the same database write transaction. Previews and calibration are covered too; held candidates explain the reservation, and preparation refuses active outputs and retained replacement paths.

- Replacement, rollback and interrupted replacement recovery share physical-file and path claims, so aliases with different inventory IDs cannot run overlapping operations. Unresolved dedupe reservations defer replacement without changing files.

- Exact-copy review headings, controls and status labels wrap within the page at enlarged text sizes; narrow copy cards stack artwork and details.

- Library configuration, creation, Candidates and Excluded views use the full available page width, matching the rest of the interface while retaining readable form controls. Documentation captures now show configuration on a wide desktop.

- Diagnostic concurrency tests tolerate a scheduled outer writer on busy Windows runners while retaining bounded deadlock checks and exact capture-limit assertions.

- The queue page no longer adds scrollable height to the document. Its table header carries screen-reader-only text that the page's scroll container could not clip, so on a short window the page scrolled roughly 140px past its content into blank background. The document is now exactly one viewport tall and only the queue tray scrolls.

## 0.2.23 - 2026-10-09

### Fixed

- Windows diagnostic exports open the Save dialog in Documents rather than an elevated helper’s working directory.

- Release metadata accepts plain hyphens in dated changelog headings while retaining compatibility with previous releases.

- Closing a folder picker returns keyboard focus to its Browse button in Safari, including the destination-folder picker.
- Automatic replacement identity refusals preserve concurrent cancellations and newer attempts; recorded verification failures keep their category.

- Keep diagnostic writes in the operational database transaction, preserve exact capture and
  attempt attribution, and record replacement refusals and incoming verification evidence.
- Keep active capture controls visible while browsing saved history, collect available bundles
  when a worker poll fails, validate retention inputs, confirm deletions and offer a selectable
  issue summary when clipboard access is unavailable.
- Disclose deleted-lease and local-journal recovery omissions; report Windows export read errors
  and create local journal files with private permissions before writing their contents.

- Windows tray diagnostic exports read a snapshot without pruning or rewriting the running service’s journal, preserving newer records during concurrent activity.

- Stopping and collecting a diagnostic capture always exports its complete retained history, even when an earlier manual download used a time range.

### Added

- Playback holds in Queue, Schedule and the status strip show proxied film and TV posters or square album covers from Plex, Jellyfin and Emby. Missing artwork stays quiet, and viewer privacy controls still apply.

- Opt-in diagnostic capture now follows a job across the server and Mac, Windows and Linux sidecars. It retains correlated attempts, worker and tool identities, verification measurements, scheduling decisions, transfers and replacement outcomes. Queue details, failures, workers and System settings offer downloads; a persistent indicator provides **Stop and collect**. Local sidecar exports remain available when a worker cannot upload.
- Diagnostic history has configurable routine and failure retention, storage limits, pinning and deletion, plus session and time-range exports. Recording stops on server restart unless continued recording was explicitly selected. Bundles identify missing evidence and local rotation, and exclude credentials, arbitrary process text and media content.

### Development tools

- Updated the frontend source-map parser to 1.2.2, resolving a build-time denial-of-service advisory in the transitive development dependency.

### Documentation

- Refreshed the main application and native Mac/Windows screenshots for 0.2.23, added playback-pause and viewer-privacy examples, and added Linux sidecar pairing, activity, idle, audio and phone views. A screenshot gallery links the platform guides; capture scripts and manifests record reproducible fixtures and platform provenance.

## 0.2.22 — 2026-10-08

### Added

- When a media server pauses the queue for playback, Optimisarr says what is playing and who is watching: the series, season, episode and title for TV, the title and year for a film, or the track and artist for music, with the viewer, device and whether it is paused. The status bar shows the first playback and how many more, with every playback in its tooltip; the Queue and Schedule pages list them all. Plex, Jellyfin and Emby are supported. Missing details are left out, and a server that reports none keeps the stream count.
- Media-server watchers have a **Show who is watching** setting, on by default. Turn it off on a shared server to name only what is playing; the viewer and device are dropped on the server. Names and titles are never logged or included in diagnostics, and an older client saving a watcher keeps the stored choice. Configuration backups carry the setting; older backups leave it unchanged.

### Fixed

- Playback holds in the status strip now begin with an explicit playback count and link to Queue for keyboard and touch access to the full details; lists with more than eight streams expand to show the rest. Saving, removing or importing media-server settings refreshes the strip immediately; hiding viewers clears old identities even if the next poll fails. Documentation fixtures reflect the default viewer setting, and the Queue pause explanation no longer doubles its final full stop.
- Video encodes of sources that store decode times only, such as VC-1 or H.264 in Matroska's VfW mode, keep the decoder's own picture timing. Regenerating presentation times put the first reordered pictures of a B-frame stream 40 ms late or on the same timestamp and could repeat the last one, and without B-frames it shifted every picture 40 ms late against the sound. The regeneration is still used whenever a copied stream has not shown its own times in the sampled start of the file.
- macOS release builds compile the menu's glass controls. The packaging script had always used the default Xcode, so 0.2.21's downloadable app shipped the bordered fallback on macOS 26 as well.
- The Mac sidecar's bundled FFmpeg and FFprobe run on macOS 14, the minimum the app declares. They were built without a deployment target and required macOS 15, so on a macOS 14 Mac the app could install and pair but not run its media tools. Releases now fail packaging if any bundled binary needs a newer macOS than the app declares.

### Development tools

- The frame-preview deadline test allows for a loaded CI runner: a 30-second process must still be stopped within 10 seconds, instead of a 6-second one within 5.

## 0.2.21 — 2026-10-06

### Changed

- The Mac and Windows sidecars now look like the system they run on. The Mac menu uses native macOS controls and system colours, with glass buttons on the macOS 26 glass popover (bordered controls on earlier macOS). The Windows tray uses Windows 11's Fluent controls and colours. Both follow the system's light, dark, accent and contrast settings.
- Both sidecars now say the same things in the same places: one status chip in plain words (**Working**, **Ready**, **No server**, **Paused**…) in the web interface's colour-blind-safe colours, a stage line naming the encoder ("Encoding · hevc_nvenc"), the encoded time under the progress bar, and **CPU load**, **GPU load** and **Free space**. The Mac now shows free work-volume space instead of a held-job count, and the Windows card no longer shows an empty picture frame while idle. A test fails if either sidecar's status colours drift from the web interface's.

### Development tools

- macOS CI and release builds use the newest installed non-beta Xcode, so the menu's glass controls are compiled in; an older toolchain builds the bordered fallback.

## 0.2.20 — 2026-10-06

### Documentation

- Reconciled the older worker-hardening and sampled-quality records with current behavior, preserving dated evidence and distinguishing video packets from decoded pictures. The hardware matrix links current all-platform acceptance and identifies remaining scope.
- Added a roadmap item for opt-in duplicate detection and safe dedupe across image, audio,
  video and mixed libraries, with researched matching tools, review, rollback and resource limits.
- Expanded the planned audio/image quality checks with pipeline placement, settings,
  cost estimates and a licensed/private test-fixture starting set. These features are planned.

### Fixed

- The Dashboard's **Recent results** and **Saved per day** no longer count replacements that were rolled back. Restoring an original gives that space back, and these views now agree with the **Total space saved** figure, which already did.
- A failed job is explained by its most fundamental cause rather than the first rule it broke. A damaged source (picture ending well before its sound) leads, then a broken output, then picture or sound quality, lost tracks or metadata, and finally the size rule. Every failed check is still listed. The Queue job details, queue rows and **Failures** tab use the same explanation.
- A worker's last problem shows how long ago it happened and stops being shown as a warning after a day. A rejected candidate no longer reads "failed verification: Verification failed:".
- Fixed missing spaces before "·" separators in inventory, failure, attempt history and exclusion lines.
- Artwork from Plex, Jellyfin or Emby is used only when the search result is the same title, of the right kind (film or show) and, when both years are known, from the same year give or take one. Their search is fuzzy, so a film missing from the media server could be shown with another title's artwork, for example The Simpsons for a new film called The Odyssey. A title the media server does not know now shows the plain placeholder. Shows found through an episode use the show's poster rather than an episode still.
- A Windows Event Log write failure no longer stops the sidecar. Writes are serialized and retried; a bounded, protected availability notice records failure and recovery without retaining application messages or exception text.
- Opt-in diagnostic bundles compare stored audio and soundtrack contract identities as well as video contracts. Schema version 3 includes decoded picture counts, their request flag and candidate audio timestamps without raw process text. Missing evidence stays unknown; the export does not authorise replacement.

- Updated the frontend toolchain's devalue dependency to reject malformed non-string object keys. The pending frontend patch updates and test coverage collector update are included.
- The Windows checked updater preserves server check-in dates across regional formats. PowerShell's already-parsed dates are no longer converted to text and parsed again, which could exchange the day and month and block a healthy update.

- Windows paired updates have a checked route that verifies installed files, sustained service/tray health and three fresh server check-ins. A failed update attempts complete previous-MSI recovery and verifies it separately. Pairing, media and Windows protections are preserved; restart-required, timed-out and unverified recovery results cannot report success. Direct MSI completion still confirms installation only.

- Full-file video quality checks compare corresponding decoded pictures when their counts match. Repeated timestamps can no longer make a clean short encode fail VMAF by comparing neighbouring pictures. The container and worker commands use the same comparison; quality limits and the other verification gates are unchanged.

- MP4 video encodes keep initial pictures whose reconstructed timestamps precede the source’s declared start. Full video verification also checks decoded picture counts, so silent picture loss or duplication blocks replacement even when duration and quality pass. Strict video verification that keeps the source frame rate needs protocol 9 sidecars; intentional frame-rate changes and disposable previews keep their own checks.

- Duration checks use the last presented picture and its duration. A long decode span on an earlier NVIDIA packet no longer makes a complete video appear too long. Container and worker checks agree; genuinely extended final frames and oversized outputs still fail.

- Switching a library's auto-accept setting off during encoding or replacement preparation now leaves its original and verified output untouched. Automatic replacement rechecks the saved setting before moving files.
- Adaptive quality samples that predict an output above the library’s size limit now fail the job before the full encode. The failure reason clearly identifies the estimate. Existing size-review holds become failures on startup; originals remain unchanged. Container and worker paths behave alike.
- Soundtrack assessment uses per-track duration, shares file identity checks across retained tracks, and formats tiny Mac seek offsets consistently. Long and short soundtrack workflows have additional regression coverage. Tracks without a usable duration or with conflicting Matroska duration writers are reported as unavailable and block an enabled gate.
- macOS bundled FFmpeg includes the upstream Opus parser EOF fix, preventing a false corruption report for valid Opus soundtracks.

- Queue detail styles no longer remove padding from nested measurement cards.
- Windows installer tests wait for the installer process with a deadline, allowing upgraded
  workers to stay running. A regression test covers live descendants, exit codes and timeouts.

### Changed

- Inventory shows why each skipped file was skipped, under its verdict, for example "Already hevc (no expected saving)".
- The Settings overview no longer leaves an empty slot beside a two-room group, and the **Exact copies** reassurance no longer looks like a link.
- **Personal quality check** describes its samples as unlabelled test encodes rather than "media-specific anonymous outputs".
- The Dashboard's **In flight** panel shows each job's artwork with the show and episode. When nothing is running it shows the last finished title, its size before and after, where it ran and when, instead of an empty box.
- The Quarantine review leads with the title's artwork and puts **Approve & free space** / **Reject (roll back)** directly under the sizes, above the comparison and the verification details. Before playback, both video players show the title's backdrop rather than two black frames.
- Job details show the original and new size, for example "4.4 GB → 1.7 GB 61% smaller". The job list API now includes `sourceSizeBytes`.
- Clearer wording across the app. The status bar reads **Running here** and **On workers**. Queue lanes are titled **Where work runs**, and job progress talks about "this server" instead of "the container" or "sidecar evidence". The Dashboard summarises failures as "40 not small enough · 11 failed a check", in the chosen language, and **Inspect** opens the **Failures** tab.
- Queue filters no longer overlap. **Verified** and **Verification failed** are replaced by **Ready to replace**, **In progress** no longer includes jobs waiting for a decision, and **Needs review** appears only when something needs review.
- The **Failures** tab shows each file's artwork, show and episode, with the check details moved under **Technical detail**.
- Schedule shows an all-day window as **All day** instead of "00:00 → 00:00". Inventory details show the file type (MP4, MKV) instead of ffprobe's demuxer list, count "1 track" correctly, and show untagged audio as "unknown language".
- Library cards state a folder access problem once, and a non-default priority no longer uses the warning colour.

### Added

- The initial-picture acceptance tests include a generated source with repeated timestamps and numbered pictures. They check every picture's identity and order alongside timing, quality, audio, subtitles and rollback. Equal-time fixture packets keep their bitstream order; production verification settings are unchanged.

- Every library type has **Auto-accept passed jobs** under **Schedule & replace**. It is off by default. Enabling it requires a risk acknowledgement and a **Do you really, really mean it?** confirmation with a gentle red pulse that respects reduced-motion settings. Originals stay in Quarantine; approval or retention cleanup still removes rollback ability. Existing saved choices are preserved.
- Video libraries can opt into **Soundtrack quality report** and **Require soundtrack quality**
  separately, with an explicit maximum difference in Advanced verification. Reports
  cover every retained re-encoded mono/stereo track, up to eight tracks and 90 seconds each.
  Intentional removals preserve source/output mapping and language/title/commentary identity;
  unsupported tracks or missing evidence block an enabled gate. Copied audio and previews skip
  the assessment. Queue and Quarantine show track coverage and verdicts. This is experimental
  sampled evidence without a calibrated threshold or listening-quality guarantee. Strict worker
  assessment requires updated protocol 8 sidecars and verification contract 3, with no server
  fallback. Configuration exports use format 3; older imports preserve omitted settings.

- Audio encoding has codec-aware Space saver, Balanced, High and Very high bitrate presets
  for AAC, Opus and MP3, including explicitly re-encoded video soundtracks. Custom settings
  and defaults remain available. Presets change the encode budget without changing the audio
  quality gate. Experimental difference limits now live in Advanced verification; existing
  saved bitrates and limits remain unchanged until edited.

- Add an optional audio quality gate to music and mixed libraries. Set your own maximum
  difference with a horizontal control, clickable numeric points or Custom; every assessed channel/sample must pass, and missing measurements block
  replacement. Strict sidecar verification keeps measurement on the worker. Job details
  show the verdict and selected limit. Existing libraries retain their previous settings.
  New configuration backups protect the gate from being silently lost on older builds;
  older backups remain importable.

- Inventory has an opt-in **Exact copies** review for every library type. It compares complete
  file hashes within a selected library, shows paths and link counts, and supports cancellation.
  Reads are limited to about 8 MiB/s on the server. Reports are temporary snapshots; no files
  are removed or changed. Disk savings are unknown for linked or unclassified storage.

- Experimental audio quality reports can be enabled per library under Verify. Reports compare
  each mono/stereo channel with pinned Zimtohrli, show coverage and measurement location in
  Queue and Quarantine, and record file/tool identity. Reports do not change replacement gates.
  Strict worker jobs measure on Mac, Windows and Linux workers without server fallback.
- The container and sidecar packages include the native audio metric, licences and corresponding
  source records. Existing libraries keep reports off.


### Development tools

- Backend tests now state their POSIX requirements explicitly and use portable paths and decoded JSON elsewhere. Native Windows CI runs the complete backend suite, with eight explained POSIX skips. This does not add Windows-native server deployment support or change replacement checks.
- Output-size guard tests measure stopping time from the candidate crossing its budget, report fixture startup separately, and check that the sleeping child is stopped. A controlled delayed startup and loaded Windows run retain the existing 15-second abort limit and an overall cancellation deadline.
- Worker concurrency tests coordinate two active runners directly. A race in the test's peak counter can no longer report one runner when two jobs are actually running; timeout cleanup releases both fixtures.
- The native Windows logging fixture reads only its owned provider with a bounded modern Event Log query. Transient read refusal and entry publication cannot be mistaken for missing startup writes.

- Added an opt-in audio quality assessment tool using pinned Zimtohrli and per-channel
  distances. It reports media/tool hashes, measured windows and errors for mono/stereo
  audio, with bounded preparation, cancellation and cleanup. It does not enable a library
  gate or change any replacement decision.

## 0.2.19 — 2026-10-01

### Fixed

- Pausing the queue prevents new worker assignments as well as container dispatch. Existing worker leases can renew and finish; resuming offers queued work again. Claims recheck pause under the shared transition lock before committing.
- Queue's "Needs review" banner brings held jobs into view and moves keyboard focus to the review list, including on mobile with working jobs above it.
- Windows and Linux sidecars drain FFmpeg's progress output during quality measurements even without a progress subscriber, preventing long VMAF measurements from blocking on a full pipe.

## 0.2.18 — 2026-10-01

### Quality verification

- Live Mac RAM-disk acceptance scopes cleanup to the test's owned volumes, preserving concurrent sidecar work.

- Workers use software decode for H.264 profiles beyond their proved Baseline/Main/High support, including lossless High 4:4:4 Predictive. GPU encoding and strict worker verification still run on the worker.
- Native Windows image verification escapes SSIM log paths and sends literal Unicode filenames to ExifTool through UTF-8 argument input. This fixes false failures for filenames containing brackets and non-Latin characters.
- New ordinary SDR video jobs use VMAF v1 HD/UHD models for adaptive selection and final verification. Numeric preset/custom floors stay unchanged; scores can change because v1 detects banding and chroma artifacts. HDR, sources at 45 fps or above, frame-rate conversions and already-started legacy jobs retain their existing model.
- VMAF v1 uses 10-bit measurement and the candidate's actual encoded dimensions/depth. Update sidecars together with the server: gated v1 work requires protocol 7 and real HD/UHD model probes. Strict worker verification keeps scoring on the worker; incomplete evidence cannot approve replacement.
- Container/Linux measurement now pins libvmaf v3.2.1, matching the Mac bundle. The Windows bundle pins a verified upstream revision eight commits later. Both include long-measurement backpressure fixes. NVIDIA encoding/decode remain supported; complete v1 scoring runs on the CPU because upstream CUDA lacks its full feature set.
- Thanks to [@snellejelle99](https://github.com/snellejelle99) for proposing VMAF 1, sharing an early implementation and discussing the scoring in [PR #114](https://github.com/Jellman86/optimisarr/pull/114).

### Added

- Standalone audio can run on Mac, Windows and Linux sidecars: AAC, Opus and MP3 with per-library placement, proved encoders and complete strict worker verification. Updated protocol 6 sidecars are required for audio; existing video workers remain compatible.
- Audio jobs display a measured source spectrogram in each sidecar monitor, with frequency/time labels, bounded sampling and an honest unavailable state. The Mac media bundle now includes pinned Opus and LAME with redistributable source/license records.
- Real-media audio acceptance covers all three codecs, metadata, MP3 cover art, downmixing, independent decode/loudness/peak checks and exact rollback. Final server and paired Linux images run the matrix in CI.

### Changed

- The web app has a native macOS look in both light and dark: the system typeface, a window-grey ground, white grouped surfaces, capsule buttons, segmented controls for switching views, a floating tinted sidebar and filled symbol tiles in Settings. Labels are sentence case and figures use the system face; code, paths and encoder names stay monospaced.
- Status colours are chosen to stay distinguishable with colour blindness. Success is blue rather than green, warnings are gold and failures raspberry; every text step, including hints, clears WCAG AA on every surface. A unit test simulates deuteranopia and protanopia and fails if a future palette brings them back together.
- Artwork is used more: larger posters in recent results, posters on quarantine rows, and the working job and job details take a soft glow from their own poster. Missing artwork still degrades silently, and the glow never retries artwork already known to be missing.
- Every accent and state colour now comes from the theme, including the quality lab's player chrome (which is always dark), so no stray cyan, sky or emerald remains when the theme changes. A test keeps palette hues out of components.

- Remote workers are available and enabled on fresh installations without a preview flag. Existing saved choices are preserved, including older installations without a saved worker setting. Explicit pairing, library placement and strict verification remain required; the existing environment variable still supports disabling the service.
- Unraid Community Apps metadata now describes video, audio, image and distributed processing, with setup, license and screenshot links. The install guide reflects the live listing and the shared current application icon.

- H.264 NVIDIA encodes preserve explicitly probed limited/full colour range in the primary bitstream, including MP4 outputs with otherwise unspecified colour tags. HDR-to-SDR output keeps its deliberate limited range; copied streams and other encoders remain unchanged. Update sidecars too: the narrow range options require protocol 5, while older workers retain ordinary work.

### Testing

- Windows installer CI retains MSI logs in its uploaded evidence directory and captures service-start failure diagnostics before cleanup.
- The UI layout audit now checks accessible names and WCAG contrast across all routes in desktop dark and phone light appearances.
- Added a reusable full application review prompt, evidence-led review report and follow-up mitigation record.

- The published Linux sidecar image has hardware acceptance on an RTX 4070 for HEVC NVENC and CUDA decoding, with strict worker verification, independent media checks, RAM cleanup, cancellation and reconnect evidence. This does not extend certification to every NVIDIA codec, driver or media format.

### Fixed

- Disabling workers through the deployment environment no longer blocks unrelated settings updates when the saved worker choice is enabled. The override still refuses all worker routes.
- Replacement now checks the exact source and candidate bytes that passed verification, before and after moving them. Old ready outputs without recorded identities record a failed file-identity gate and can be retried with a fresh verified attempt. Interrupted recovery preserves conflicting files and the quarantined original, and queue clearing/retention protect pending recovery evidence.
- Worker delivery rechecks current credentials, lease expiry, cancellation and execution attempt after transfer. Lease-specific candidate paths and serialized resumable chunks prevent retry collisions; file hashing stays outside database write locks.
- Tool discovery drains both process pipes concurrently, bounds captured output and execution time, and reaps its owned process on cancellation.
- Malformed historical verification reports no longer break diagnostic exports or failure summaries; missing evidence is labelled. Valid numeric and named outcomes remain visible, including archived attempts.
- Queue pages and diagnostic lease histories are bounded in SQL before loading reports. Indexed UTC ticks preserve exact offset-aware ordering and inclusive date filters.
- Sidebar progress indicators have accessible names, and status text and Quarantine guidance use legible theme colours without changing card textures or hover shadows.

- Opt-in job diagnostic exports now retain safe worker packet/decode measurements, frozen work/contract fingerprints and file-hash comparisons. Missing or unreadable evidence is labelled explicitly; current worker registration is distinguished from historical identity, and unrecorded timestamp methods are not guessed. Native sidecar versions with full Git revision or Mac numeric build suffixes are retained.

- MP4 video jobs keep Matroska when copying a kept ALAC track from Matroska. This preserves the final audio samples that normal MP4 playback could omit after a successful copy. Original MP4 ALAC, re-encoded audio and removed ALAC tracks retain their selected output path. A remux with no remaining change cancels before encoding with its reason. Verification and playback edit-list handling remain unchanged.

- Video jobs targeting MP4 use Matroska when kept subtitle tracks contain simultaneous, overlapping or unproven cue timing. Cue text, timing and language tags remain preserved; removing incompatible tracks still allows MP4. This prevents strict timed-text conversion failures without dropping cues or relaxing verification.

- Constant-rate video encodes preserve the source timestamp timebase alongside passthrough. Fractional-rate Matroska with a small video lead previously produced duplicate presentation timestamps on NVIDIA workers or stopped QSV encodes with duplicate DTS. Frame-rate caps and the existing constant-rate AV1 NVIDIA exception retain their current behavior.
- Windows MSI upgrades restart an already-paired worker automatically. Fresh installations and unpaired upgrades still wait for pairing. Installer CI verifies repeated upgrades, preserved DPAPI pairing and authenticated check-ins as well as native UI and uninstall behavior.
- Worker claims scan past unsuitable jobs instead of stopping at the first 25. Higher priorities run first, equal-priority libraries take turns, and an idle worker with queued work gets a throttled explanation in server logs.
- MP4 timed-text subtitles are converted to ASS when a video encode or remux targets Matroska, including automatic container fallbacks. Other subtitle tracks stay copied, with stream indexes adjusted correctly after language filtering. Update sidecars too: these jobs require protocol 4, while older clients can still receive ordinary work.

- Windows installer builds reject stale media bundles instead of silently reusing the older 0.2.17 tools. Expired upstream artifacts require a matching binary/source mirror before release.

- Full-file VC-1 verification with matching frame counts now samples absolute decoded frame numbers instead of seeking independently into the two files. This avoids false low VMAF scores observed on VC-1 Matroska sources. Sidecars count decoded frames rather than assuming one packet always contains one picture.

- Sidecar claims now apply the same current eligibility rules and exclusions as local encoding. Retrying an excluded file explains how to remove the exclusion and preserves its existing failure evidence.
- Manual and automatic quality retries retain the latest eight attempt reports with bounded process logs. Worker VMAF diagnostics include per-window scores and planned comparison commands; size-budget failures retain the limit and observed size.


## 0.2.17 — 2026-09-27

### Testing

- Optional server VMAF research scores bounded samples under both v0 and v1 and records paired results separately in job reports. Existing gates remain authoritative. `OPTIMISARR_VMAF_SHADOW_SERVER=1` explicitly enables the extra server CPU work, including for sidecar-verified jobs; missing models, timeouts and skipped observations cannot change replacement verdicts. A JSONL exporter retains incomplete coverage for analysis.

- VMAF model studies now measure v1 in 10-bit SDR with the encoded file’s actual CAMBI parameters, support separate encoding/scoring FFmpeg binaries, and validate thresholds against held-out sources. Production models and gates stay unchanged pending calibration.
- Unattended VMAF studies fail on unavailable models and incomplete pairs, checkpoint partial evidence, and verify cached clips against source/tool/command fingerprints. Interrupted or corrupted encodes cannot be reused as successful samples.

- Acceptance reports remain visibly unfinished, with a nonzero result and a JUnit error, until the complete run and cleanup finish. An interrupted artifact cannot look like a successful full suite.

- macOS and Windows acceptance launchers now use the production session lifecycle, including reconnection after a server restart. Cleanup checks current revocations and attempts every settings/worker restoration even when another cleanup fails. Intel decode-retry fixtures leave enough size headroom to reach the intended quality rejection.

- Native acceptance workers can use a separate RAM scratch directory while reports, logs and fixtures remain on durable storage.

- Linux sidecar publication now requires paired real-media jobs in RAM, including verification, cancellation, reconnect and rollback. The harness checks live media/load information, actual RAM working files and cleanup.
- Unavailable worker encoders no longer abort the remaining acceptance matrix. Missing targets remain blocked with a nonzero result; current worker availability is checked before and during jobs. Hardware-decode cases reject software fallback and independently check every output picture.

### Added

- **The Linux sidecar can be paired from its own page.** An unpaired worker shows a pairing form: enter the server address and the eight-digit code from Settings → Workers, and it connects. No code in the container's environment is needed, and a revoked worker returns to the pairing form instead of restarting in a loop. The form only exists while the worker has no credential, so a paired worker cannot be pointed at another server from the page.
- **The Linux sidecar's page was rebuilt in the main app's style.** It uses the same status strip, the icon style chosen on the server, the title's poster beside a live frame, encode speed and time left, the four stages a worker handles, and a short explanation of which steps happen on the worker and which stay on the server. It also lists recent results and shows when a newer release is available.
- The application icon (Precession or Stellar) is now saved on the server instead of in each browser, so every browser and every paired Linux sidecar shows the same mark. It is included in settings backups.
- Workers can fetch the poster for the title they are leasing while they hold the lease. Like the source download, the request names only the lease, so it cannot be used to browse the library's artwork.
- Linux sidecar monitoring now includes media previews, codec/resolution/duration, encoding progress, host CPU load and worker GPU use. Source metadata is shared by the server and worker without exposing server paths.

- Added a focused Linux sidecar web dashboard with live job stages, proved GPU capabilities, and detected RAM/disk working storage. It uses the main app’s theme and links to server-side worker controls.
- A preview Linux sidecar runs as a worker with persistent pairing, Intel QSV/VAAPI capability probes, bounded operator-mounted RAM scratch, graceful shutdown and a separate container image. It shares the Windows worker core and the server's FFmpeg/VMAF toolchain.

### Changed

- Linux worker setup now has a dedicated guide covering browser pairing, media/load monitoring, persistent credentials, upgrades and proxy requirements. The Compose example starts CPU-only, with optional Intel acceleration and bounded RAM scratch.

- Mac sidecar RAM storage now shares one budget across concurrent jobs and includes candidate limits, scratch allowance and filesystem overhead. Unbounded candidates and adaptive searches use disk. The monitor shows actual storage and explains fallbacks. Source downloads stream directly to working storage, with incomplete ranges rolled back on interruption or cancellation.

### Fixed

- VC-1 sources that contain decode timestamps but omit presentation timestamps now use the same timestamp reconstruction during verification as during encoding. This fixes incomplete sidecar evidence and false duration drift on affected files across the main container, Mac, Windows and Linux workers. Candidate timestamp checks remain strict, and missing evidence identifies the affected stream.

- Cancelling a remote job releases its lease atomically. Late claims cannot reclaim cancelled jobs, legacy orphan leases cannot keep renewing, and Windows/Linux workers stop retrying terminal upload refusals and clear their scratch files.
- VAAPI encodes preserve 10-bit software-decoded frames in both the main container and sidecar, while SDR tone mapping retains its intended 8-bit output.
- Windows GPU decode support follows negotiated protocol capabilities instead of the sidecar release number, enabling capable development builds while preserving compatibility with older workers.
- The Windows size-budget regression test runs without requiring PowerShell script-file execution or changing host policy.

- Shared Windows/Linux job monitors receive progress during short encodes, without waiting for lease renewal. Main-container and Linux-sidecar telemetry share one unprivileged sampler; DRM engine-capacity fields no longer count as GPU busy time.

- Intel GPU decoding reserves additional hardware frames and stops on decoding errors. Quark tests exposed a default frame pool running out while QSV/VAAPI encoders still held frames, producing truncated output despite a successful FFmpeg exit.
- Remote QSV, VAAPI and NVIDIA workers can now receive GPU-resident decode commands for the H.264 8-bit 4:2:0 format their probes verify. Previously only VideoToolbox was selected for remote hardware decoding. Workers without the required protocol capabilities retain software decode until their command validator is updated.
- The shared Windows/Linux worker now accepts the server's GPU surface and fixed device arguments. Hardware decode probes use an eight-bit 4:2:0 fixture so an unsupported test pixel format does not hide a working decoder.
- Mac sidecar memory jobs no longer reject a writable RAM disk as having zero free space. RAM-disk setup also uses process termination callbacks to avoid intermittent 20-second waits after a command has already exited. Invalid source sizes are rejected before allocating storage. CI now checks real RAM-volume capacity and cleanup.
- The sidebar language menu no longer opens partly off the left of the screen when it is opened while the sidebar is still collapsing. It now follows the sidebar until the animation ends.

## 0.2.16 — 2026-09-26

### Changed

- **The interface now uses the whole screen.** Dashboards, lists and media reviews widen with the display instead of stopping at 1,152 px, and text steps up slightly on 2200 px and wider screens. Library forms keep a readable width, and card grids such as Libraries and Schedule add columns as the screen widens. A status strip at the top of every page shows the queue's state, free working space, and a Pause/Resume control, so the queue can be paused from anywhere. The sidebar's brand sits beside the name, so navigation starts higher on laptops.
- **The Dashboard is laid out as a control room.** Total space saved leads, beside what is in flight and what needs you. A chart shows space saved per day for the last 30 days, and a Recent results table lists each finished file's size before and after, the saving, its VMAF score, the encoder and where it ran. The panels reflow from one column on a phone to two on a laptop and three rows across a large display. Jobs now record their source size when verified; jobs verified earlier are filled in once from their reports at startup.
- The Stellar cube is now the same size in its frame as the Precession cube, so switching icon styles in Settings no longer makes the mark jump in size. Its browser-tab favicon is now the same galaxy cube as the sidebar, shrunk, rather than a separate simplified drawing.
- The Mac sidecar now bundles libvmaf 3.2.1 (was 3.0.0), matching the container's and the Windows sidecar's VMAF library. Quality scores don't change: on 30 real sample clips, the current VMAF model scores identically on both versions. This makes the newer VMAF v1 models available everywhere for the study in #114; Optimisarr still uses the current model.
- Sources whose picture stops well before their audio are now caught before encoding. Verification always rejected them, but only after a full encode (and, on a worker, a full download and upload). A quick read of the file's last 30 seconds spots them, the verifier's own full scans confirm it, and the job fails at once with the Source video timeline gate named. The original is untouched. Sources that look normal pay only that quick read, and results are cached per file (#241).

### Fixed

- Settings is no longer narrower than the other pages. It uses the full width like the rest of the app, the overview adds columns on wide screens, and each setting keeps its label and control close together rather than spreading them across the screen.
- The status strip no longer says the queue is **Not starting** while a sidecar is encoding. Work on workers now shows as **On workers**, with any hold on the server itself (a pause or playback) shown as the reason beside it, and a Workers count sits next to Slots. Jobs kept back for a worker show the reason they are waiting, and the rare case with work queued and no reason given now reads **Nothing running** with a pointer to the Queue.
- The sidebar no longer says a job is encoding on a sidecar after the sidecar has handed it back. It now names what is actually happening — encoding, sending the source, returning the result, waiting to verify, verifying or finalising — and where: on this server (saying which sidecar the result came from), on a sidecar, or moving between the two. The machine is shown with an icon as a place ("On Scott's MacBook Air") rather than as a bare name.
- The Saved per day chart is easier to read. It has gridlines at round sizes instead of a single peak label, weekly date marks ending at today, a dashed line for the daily average so one very large day reads as the outlier it is, and a readout of any day you point at (its date, size saved and file count). Days that saved nothing keep a small mark on the axis.
- Quality-search samples no longer score a good window near zero when the source's container starts slightly before its picture. The comparison cut the original a few milliseconds later than the sample was cut, so on some titles every frame in a window was compared with the next one. It happened on the server and on sidecars, and could send a search back to the library's default quality. The original is now cut at exactly the instant the sample was (#269).
- Verification no longer fails a good encode whose timestamps drift by a frame partway through. Some encodes keep every frame of the source but stamp stretches of them one frame early, so the quality check compared each picture with its neighbour and scored a clean encode far below its real quality. When the encode has exactly as many frames as the original, each sampled window now compares frame for frame; otherwise it measures as before. This applies on the server and on both sidecars, and needs updated sidecars to take effect there (#269).

### Added

- A VMAF model study harness for developers (`tools/Optimisarr.VmafStudy`). It encodes sample windows across a quality ladder with Optimisarr's own commands and scores each clip under the current model and a candidate model such as VMAF v1, then reports how today's gates would translate. This is groundwork for evaluating VMAF v1 (#114); nothing changes for users (see docs/development/vmaf-model-study.md).
- Sidecars now show when they are behind the server. The server compares each worker's version on check-in. An older Mac or Windows sidecar shows **Update available** in its menu or tray with an **Open release page** button, and its card under Settings → Workers says the same with a link to the matching release. Sidecars still never update themselves; installing stays your choice. Current sidecars, newer ones, and ones that don't report a version show nothing, and links only ever point at the project's own GitHub releases (#276).

## 0.2.15 — 2026-09-25

### Changed

- **The optional Stellar cube icon is now a deep field.** Its three photographic faces are replaced by a generated sky modelled on the Hubble Deep Field: spiral, elliptical, edge-on and irregular galaxies drift past with parallax, over nebula and dust, with temperature-coloured stars. At rest the sky drifts slowly. While work runs, the stars stream into the front corner and a comet traces the outline, then everything settles back to the exact resting frame. The cube now fills its frame, is lit from above with three distinct planes, and picks out its edges in the interface's cyan. The rail and favicons use a simpler drawing with a bold front-corner star that still reads in a 16 px tab. The icon no longer downloads about 380 KB of textures. Settings → System → Appearance keeps an existing Stellar choice, and Precession remains the default.

### Fixed

- Schedule showed the scan interval as "Every undefinedh". It now reads the interval from settings, where it lives.
- Quality-search samples measured on Mac and Windows sidecars no longer score frames at 0. Worker sample measurements were planned without the source's frame rate, so VMAF compared some frames with the frame before them; clean samples on VideoToolbox, NVENC and libx265 alike showed zeros on every scene cut, and searches fell back to the library quality having learned nothing. Samples now use the source's frame rate, and a clip with no known rate is compared frame by frame (#269).
- Final VMAF no longer fails good encodes with near-zero scores. Before each measured window, the server and both sidecars choose a one-frame timing correction; that choice was made with a separate two-second comparison that did not match the real measurement, so it often picked a correction that put the frames one apart. A clean libx265 encode scoring 94–96 was being failed at 21.5. The choice is now made by running the real measurement itself for five seconds at each offset, and the unshifted timing is kept unless another offset is clearly better (#269).
- A delivered worker candidate is verified against the policy frozen when it was claimed, so editing library verification settings while it encodes cannot silently change the result.
- Local, Mac and Windows encodes also check the finished file against their frozen size budget, catching final mux bytes that arrive after the last in-flight poll before quality measurement or upload.
- An implausibly tiny source packet scan is reported as indeterminate when the source video stream's duration agrees with primary audio, even if a failed candidate has no usable output timeline. The original remains protected without falsely diagnosing it as corrupt.
- Full video encodes with a required size reduction stop once their candidate exceeds the source-size budget. Sidecars report this as a terminal size-saving failure, so another worker cannot repeat the doomed encode; the original remains untouched.
- Container and sidecar verification confirm a source picture packet scan once when it ends materially before primary audio, including moderate shortfalls, before attributing a failed timeline to the original.

### Added

- Adaptive VMAF quality samples now forecast the finished file's size before the full encode and hold a predicted size-gate miss for review. Each sample is compared with the source's own video bytes over the same scenes, so busy or quiet sampled minutes no longer skew the estimate, and copied audio and subtitles are counted. A sample that misses the VMAF target and still does not fit ends the search at once, because any quality that passes would be larger. Queue explains the estimate, including how each sampled scene compared, and offers an explicit "Encode anyway" action; approval reruns quality selection on the assigned encoder while final size and quality gates remain intact. This applies to container searches and to Mac and Windows sidecars, which now report bytes for each sample window; older sidecars still get a forecast from their total. Approving a job a worker's samples held no longer counts as that worker handing it back, so the job is offered again at once instead of after the ten-minute handback pause.
- An optional per-library maximum allowed saving for video re-encodes. At 65%, a finished candidate below 35% of the source size fails before final full-file VMAF verification on the container or updated sidecars. The original is retained; blank leaves compression unrestricted. Minimum and maximum targets cannot conflict.
- An optional per-library minimum useful saving for video re-encodes. A 10% target rejects outputs above 90% of the source size; the same frozen limit stops container and sidecar encodes early. Blank keeps the existing any-reduction rule, and compatibility work with size reduction disabled is unaffected.
- Queue job details now show the active and rejected worker attempts as a clear timeline, with each prior verification report one click away. A job with a matching opt-in diagnostic capture can download its bundle directly from the detail view.
- Mac and Windows sidecar tray controls can drain new assignments, finish held work and server acknowledgement, then shut down the host after a visible, cancelable 60-second countdown. Disconnects and unconfirmed lease results block shutdown; the request is not restored after a restart.
- Independent, bounded queue lanes for media jobs, lightweight jobs, strict sidecar evidence checks, and safe replacement. Equal-priority libraries take turns, while Queue shows each lane's capacity, backlog, and wait reason; Settings → Advanced offers automatic or manual limits with an effective-capacity preview. Schedule now explains dispatch gates and each library's window in the same card layout as Libraries.
- Windows Compact Monitor now shows a bounded frame from each active job's locally downloaded source, sampled only while the activity panel is open. Its fallback stays stable for unsupported or audio-only media, and per-job previews clear on completion or disconnect.
- Opt-in diagnostic capture in Settings → System records bounded, structured job transitions and exports a secret-filtered job bundle with attempt, lease and verification summaries. Captures expire or can be stopped; ended evidence is cleaned up after 7 days, or 30 days when it contains a failure.
- Repeatable Playwright UI layout audit across every main page and nested control room, seven viewport/text-size profiles, all nine locales on narrow screens, modal sizing, and card hover/focus behavior, with an optional WebKit pass for Safari rendering.

### Fixed

- Source and candidate packet-timeline scans now read ffprobe output incrementally, avoiding full packet-output buffering on long videos while preserving timestamp and truncated-tail checks.
- Mac and Windows sidecars now animate the Precession cube's internal slices and reactive light when working, using compact antialiased frames from the application's renderer; the tray settles into the exact static mark, respects reduced motion, and stops its timer when idle.
- Verification bounds full-decode errors and decoder threads, stops stalled decode/VMAF processes, and skips repeated full-file measurements once a local candidate fails decode health. Corrupt AV1 outputs remain failed with the original intact instead of driving prolonged verification I/O. The server's VMAF log path is escaped correctly on Windows.
- Verification retries an implausibly short source packet scan once and, if it remains inconsistent with both audio and encoded-video spans, reports the source timeline as indeterminate and retains the original. Server and sidecar timestamp/frame-rate probes select moving video rather than attached artwork. Server, Mac and Windows quality measurements now align each VMAF sample against its own pictures, preventing a shift chosen near the start of a file from corrupting later quality scores.
- Media-server and notification switches now span their Settings cards, advanced library quality controls wrap on small screens, and Dashboard metrics, worker details and the Personal quality check reflow when enlarged text reduces available space. The sidebar language menu stays hidden until it is correctly positioned.
- Complete sidecar verification now defaults on for fresh settings stores; upgrades retain the prior worker-verification choice, and fleet acceptance exercises the strict mode by default.
- Remote verification now uses each worker assignment's frozen colour-conversion plan, preserving SD SMPTE 170M output and reporting source, expected, and output colour tags including range.
- A failed source video timeline now blocks software-decode and higher-quality retries that cannot repair the unchanged original, with the exact gate named in the job failure reason.
- Remote software-decode retries now clear the rejected candidate's active verification and encoder details in one transition, preserve its checks as attempt history, and show the retry reason and worker handoff in Queue.
- AV1 NVENC video re-encodes omit attached-picture streams that can corrupt the primary AV1 output, and use FFmpeg's default timestamps for constant-rate sources to avoid duplicate DTS values.

## 0.2.14 — 2026-09-19

### Added

- Published the Windows code-signing policy, including the exact artifacts eligible for signing,
  trusted-build and approval controls, privacy and network-transfer details, user verification,
  incident response, and the boundary between pending SignPath support and current unsigned previews.

### Changed

- **The Precession cube is now the default icon everywhere.** New browser sessions use its
  sliced, activity-driven cube and matching favicon; Stellar remains available in Settings →
  System → Appearance and an existing saved choice is preserved. The Mac menu-bar app, Finder,
  Windows tray, executable, Start shortcut and installer now use the same Precession artwork.
- Mac and Windows sidecar tray icons now rotate while their worker is handling a job, settle back
  to the exact application mark when work stops, and stay still when reduced motion is enabled.
- The README header now shows the real working Precession motion, with light-theme and
  reduced-motion variants rather than a separate illustration.

## 0.2.13 — 2026-09-17

### Added

- Coordinated container and native download releases use the shared application version,
  validate release tags, and hold packages in draft until validation is complete.
- Updated setup, worker, verification, API and native-client documentation, including
  a dedicated worker-placement guide and the current Stellar icon in the README.

- Compact Monitor for the Windows tray, with live worker status, resource readings, processing
  details, pause/resume and nested preferences. Work remains in the background service. An
  unsigned MSI preview bundles the tray, worker, media tools and private runtimes, with a guard
  against overwriting manually installed workers.
- The Mac menu-bar client shares the compact layout, textured cards and hover shadows, retaining
  native media previews and work settings. Preferences and diagnostics stay inside the panel;
  pausing lets held jobs finish and prevents new claims, including a request already in flight.

- Repeatable media acceptance harness for isolated containers and disposable macOS/Windows
  workers, with pinned Creative Commons film excerpts, independent VMAF/SSIM/audio checks,
  transfer fault tests, replacement/rollback validation, and HTML/JSON/JUnit evidence. Final-image
  CI now runs real application workflows before publishing an image. See
  [the harness guide](docs/development/media-acceptance.md) for scope and hardware requirements.

- Optional strict sidecar-only verification for remote video jobs. When enabled, a protocol-2
  worker receives a lease-bound contract, performs probes, decode-health, timestamp and audio
  checks beside its FFmpeg tools, and returns immutable evidence bound to both file hashes. The
  server evaluates that evidence and never runs a media verification fallback for the lease.

### Fixed

- Keep sidecar popovers attached to the menu bar or taskbar when details and preferences change size; retain rounded corners and dismiss behind other apps.
- Use the current Stellar icon in both native clients, including Finder, the Windows tray, Start menu and installer. Windows development MSIs can update an installed preview with the same application version.

- Existing sidecar pairings renegotiate protocol support on heartbeat after an upgrade. Strict
  verification rejects incomplete measurements and stores the first report atomically, including
  concurrent retries. Mac decode checks distinguish harmless muxer timing notes from corruption.
- The Mac media bundle includes AV1 decoding and 10/12-bit x265 support, with a bundle check that
  verifies decoding and bit-depth support rather than relying on encoder names alone.

- Software-decode retries recreate and reserve their output directory after rejected candidates
  are cleaned up, preventing an otherwise valid retry from failing with a missing-directory error.

- Readiness checks now honour configured work and quarantine directories.
- Finished remote jobs retain the worker name that delivered their output.
- Short previews verify against the available source duration instead of requiring 60 seconds.
- Worker VMAF plans include the freshly probed source cadence, keeping variable-frame-rate
  measurements consistent with local verification.
- A worker releasing its lease after cancellation no longer puts the cancelled job back on the queue.

### Changed

- **The Stellar cube has softer, consistent lighting.** Its moving shadow now fades
  naturally instead of appearing as a hard grey platform when Canvas filters are
  unavailable. Gentler star-field toning, a subtle halo and tighter sidebar spacing
  carry through light/dark themes, reduced-motion stills and favicons.

- **Setup now follows the current application theme from start to finish.** Theme and
  language controls are available during onboarding, with clearer status colours,
  keyboard focus and a mobile-friendly folder picker. Failed checks can be retried,
  invalid job limits are caught before review, and saved library automation is shown
  accurately when setup is restarted. Completing setup opens its destination reliably
  while preserving the reviewed plan across refreshes.

- **Stellar cube is the default application icon.** Three drifting star fields, soft glow,
  moving light and a projected shadow stay calm at rest; active work adds gentle precession
  and occasional inward/outward depth changes before smoothly settling. Favicons and
  reduced-motion stills match the selected theme and activity. The original sliced
  Precession cube remains available in Settings → System → Appearance; the choice is
  saved in this browser.

- Quarantine comparisons now open a dedicated review page with breadcrumbs, direct links,
  full-width playback and verification cards. Returning to the list restores its scroll
  position and keyboard focus. Approve and rollback retain their confirmations; finished
  entries show read-only history.

- Queue artwork stays visible through live updates and refreshes. Loaded posters and
  missing-artwork placeholders now retain their state until the media item changes.
- **The optional Precession icon is a cube balanced on its tip.** Fifteen slices twist in sequence
  while Optimisarr is working, then settle into a seamless cube. At rest, a slowly moving
  light shifts the highlights and shadow. Light and dark themes have matching colours and
  favicons; reduced motion keeps a still image, and hidden icons stop animating.

- **Library configuration follows the processing workflow.** Choose files, Encode, Verify,
  and Schedule & replace open focused pages with breadcrumbs and browser Back support.
  Specialist encoding, audio, image, eligibility and verification controls have their own
  advanced pages; custom settings remain visible in the overview. Drafts are saved together,
  and validation links return to the setting that needs attention. Named preset choices,
  explanatory tooltips and the shared card textures, shadows and hover lift keep the editor
  readable on desktop and mobile. Child pages retain the shared content width and
  light/dark surfaces, with form labels and control spacing aligned with Settings.
- **Queue now separates working jobs from what is next.** A poster-led working card shows
  progress and processing stages; other running jobs remain visible beneath it. Job details
  open in a poster-led dialog with verification evidence, captured commands and the existing job actions.
  Filtering recent and waiting jobs keeps running work visible, including remote workers.
- Opening a job anywhere in a long queue now shows its details in the viewport without
  scrolling the list. The dialog keeps its close button and actions visible while details
  scroll. Escape, backdrop dismissal and Close return focus to the selected row; live
  progress and completion continue updating while it is open.
- Settings rooms and their child pages now use the same content width as Libraries. Cards
  regain the shared surface gradient and colour, with hover lift and a deeper drop shadow
  on the room links. System sections keep their spacing at smaller widths.
- Queue refreshes no longer overwrite newer progress received during the request. Confirmed
  local suspension is distinguished from remote work, and unfinished encodes stay below
  100% in both the Queue and sidebar. Job action failures remain visible across refreshes.
- Cached posters initialise before rendering so a successful image load is not hidden by
  a later reset of the loading state.

- **Inventory now uses the Index layout.** A calmer file list puts artwork, size, format
  and the rule verdict together. Opening a file shows a poster-led dialog with its library,
  metadata, full path and eligibility reason, plus reachable Probe and Preview actions.
  Missing artwork falls back quietly; phone layouts keep the details scrollable.
- Preview comparisons now use the application theme and native modal focus handling.
  Minimising lets you continue browsing; opening another file's preview replaces the previous
  comparison. Closing a preview before it finishes starting now cleans up the late job too.
- Rapid inventory filter changes no longer allow an older response to replace the current
  results. Empty filters stay usable, and probe errors appear alongside the selected file.
- Sidebar footer controls remain reachable in short windows while a job is active, and
  artwork recovers when a job without a poster is followed by one with artwork.

- **Settings now uses the Control rooms layout.** Processing and protection sit above
  connections and system tools, with clearer room icons, complete state summaries and more
  breathing room. Encoding controls have aligned labels and short explanations; drafts stay
  intact between rooms, and returning to the overview restores keyboard focus. System
  sections have consistent spacing, and encoder tiles reflow without squeezing together.
- The sidebar language menu now keeps its full width instead of collapsing to the globe
  button’s width. It stays within the viewport in both expanded and collapsed sidebars.

- The desktop sidebar and page tray now have 16 px of space above and below them. Mobile
  safe-area padding previously overrode the desktop spacing and left both flush with the
  window; the mobile drawer still fills the screen.


- **The sidebar is an island, and it says what is encoding.** The rail no longer runs the
  full height of the window as a wall the page leans against: at desktop widths it is a raised
  card floating on the ground, and the page sits in a recessed tray beside it, so the two are
  read as objects on a surface rather than as regions of one. Beneath the navigation, while
  work is running, a card names the job being encoded — artwork, title, where it is running,
  the encoder, a progress bar, the percentage, the speed, how long is left and how many are
  queued behind it — and opens the Queue. The mark above it already turned while work ran;
  now the rail says what the work is, whichever page is open. The version and build move up
  under the name, and the foot becomes three buttons: theme, language and collapse. On a
  phone the rail is still a drawer and the page still takes the whole screen.

- **The theme lives in one place, and both colour schemes are drawn from it.** Every
  component used to spell out its own light and dark colours side by side — around fifteen
  hundred hand-paired classes — so a palette change meant touching all of them, and the two
  schemes drifted: dark-only captions were never adjusted, and the login screen, the phone
  header and the table headers each sat on a colour that no card used. The stylesheet now
  defines an ink scale (headline to ghost), a surface set (ground, panel, raised, sunken, lit)
  and five tones (ok, warn, bad, live, info), and components say `text-ink-3` or `tone-warn`
  and let the scheme decide; a unit test keeps hand-paired colours at zero. Alongside that:
  the dark ground is lifted a step off pure black with a faint bloom from where the mark is,
  so a panel's lift can actually be seen; badges, chips, notices and toned cards share one
  set of tints, so "failed" is the same red wherever it is said; notices lose their coloured
  borders and the setup checklist its coloured left stripes in favour of tinted fills; every
  pressable thing gets the same focus ring; switches are a well with a raised knob; tooltips,
  table headers, scrollbars and text selection are themed; figures are tabular everywhere;
  and the browser's own chrome takes the page colour and follows the theme toggle.

- **Settings is a set of rooms instead of a strip of tabs.** The page had inherited the setup
  wizard's furniture: numbered sections that implied an order nobody follows, a save button
  that covered some of the page with a caption explaining which parts it missed, and no way to
  tell which of forty-odd controls you had moved off its default. It now opens on a grid of
  cards, one per section, and each card reports what that section is currently set to — which
  media servers are connected, what the encoder resolves to, how long originals are kept — so
  the common questions are answered without opening anything. Opening a card gives that section
  the page to itself at its own URL, so `/settings/encoding` is a link you can send someone.
  Everything you change is a draft until you press Save: changed values light up, say what they
  were, and can be put back one at a time, and the save bar counts what it is about to write.
  The draft follows you between rooms, and leaving Settings with unsaved work asks first.
  Read-only diagnostics stop pretending to be settings — tools, hardware acceleration, encoder
  probes and configuration backup are gathered into a System room that is marked read-only.
  Minimum free disk moved from the queue section to Files & safety, where the rest of the
  refuses-to-start rules live.

- **The interface is built from surfaces now, not from boxes with lines round them.** Every
  panel in the app wore the same one-pixel border, which gave a reader nothing to go on: a
  card, a header band and a table row all announced themselves equally loudly. A surface is
  now a soft gradient fill, a layered shadow and a single hairline of light along its top
  edge — the way a raised object actually looks — and lines survive only where they divide
  content inside a surface. Controls follow the same logic: buttons are raised because you
  press them, inputs and progress tracks are recessed because you put something into them.
  Cards you can open lift slightly under the pointer. The light theme's page colour moved a
  shade deeper to make room for it, because a white card cannot lift off a white page.
  Selecting a processing mode, a quality strategy or a codec now lights that card's fill
  rather than drawing a coloured ring around it, which keeps selection reading as "this one
  is on" rather than "this one has been ringed".

- **The application mark is drawn, and it reports the server's state.** The logo was a static
  picture that told you which application you already had open. It is now a four-dimensional
  hypercube rasterised onto a pixel grid — sixteen vertices and thirty-two edges, turned by real
  rotation matrices and projected through two perspective divides, with a depth buffer so near
  edges occlude far ones. The light is volumetric rather than a lamp the structure ignores: it
  fills the lattice from the centre, and every bar it crosses on the way out takes a share of
  it, so the cube prints its own shadows and the light carries past the shell only where the
  frame left a gap. It turns quickly with a lit core while work is running and settles to a
  slow, dim drift when the queue goes quiet, crossing between the two over about a second and
  a half, so the icon slowing down is itself the signal that the queue emptied. The favicon is
  the same mark, so a background tab answers "is it still going?" without being opened. It is
  drawn for the theme it is sitting on, keeps a transparent background, and holds its resting
  pose for anyone who has asked for reduced motion. It sits above the wordmark at the size the
  old logo was, with the name riding up over its foot — the mark's lower corner is empty space,
  so the overlap closes a gap the bounding box left rather than covering anything.

- **The dashboard says what is happening, and why it is not.** The page drew the same screen
  whether the queue was racing or wedged: every figure on it was a count and none of them was a
  state, so "0 running, 1,418 queued" was what you got when the optimise window was shut, when
  media was streaming, when the operator had paused, and when nothing was eligible. A status bar
  now names the state, and when the state is not encoding it names the gate in the server's own
  words. Below it the three things you previously had to open two other pages to learn: what is
  being worked on, which machines are doing it, and what is waiting on a decision from you.
  Failures are grouped by cause rather than counted, because "144 failed" says nothing you can
  act on. The live CPU and GPU graph is gone — it was a copy of the one on Queue, two flat lines
  on an idle server, and the fleet list now carries the same figure per machine, which the single
  graph could not once workers existed. The lifetime savings figure stays, demoted from a hero to
  one cell of four.
- **The navigation carries a number where a number is worth carrying.** The queue while it has
  work, and quarantine while originals are waiting on a decision — nothing else. A count beside
  every entry is seven figures competing for attention and five that never change, which leaves
  a reader no wiser about which one they were meant to look at. A figure that is zero, or that
  has not been fetched yet, is absent rather than shown as a nought. The rows are roomier, the
  entry you are on is a soft filled key, and the three strips that used to sit stacked at the
  foot — each with its own rule across the rail — are one. The running version and the build it
  came from stay where they were: they are the first thing anyone is asked for when something
  looks wrong.

- **The macOS sidecar's panel is a readout.** It was a stack of rounded cards that happened to
  carry figures, with the hierarchy coming from fill and radius rather than from the content. The
  panel now states the machine's identity and its state opposite each other in a bar across the
  top, runs everything it knows about itself down one column of monospaced, tabular figures that
  can be compared vertically, and puts the controls along the bottom where they cannot be mistaken
  for readings. Progress is lit segments rather than a filled bar, so a glance takes a level off it
  without reading the figure beside it — and during an encode there is no bar at all, because the
  worker knows how many seconds it has done and not how many it owes, and a bar that guessed would
  be a lie in the one place the panel exists to be honest. Every colour now comes from the web
  interface's own tokens: Tailwind slate for the neutrals and cyan for the single accent, in both
  appearances, so a fault on this panel is the same colour as the same fault on the dashboard.

### Fixed

- **The menu-bar mark no longer turns on an idle Mac.** The timer behind it also feeds the load
  meters, which were made to run whenever the panel is open so an idle machine still shows what it
  is doing — and that set the mark turning with them. It looked busy for exactly as long as
  somebody was looking at it, which is the one moment the mark has to be honest. It now turns only
  while a job is actually running.
- **The macOS sidecar's panel stays against the menu bar.** Once a Mac had run a job and gone
  quiet, its panel hung below the menu bar with a gap above it, the size of the film strip that was
  no longer there. A menu-bar window keeps the height its tallest content needed, and SwiftUI
  centres a shorter view inside it — so the panel drifted down by half the space it had given back.
  A spacer beneath the content could not fix that, because the stack is sized to its own content
  and never sees the spare height; the panel now fills whatever height the window has and stays at
  the top of it.
- **The candidate is lined up against the source by measuring, not by arithmetic.** Encodes that
  were perfectly good were being failed at a harmonic mean of 0.21 when they actually score 92.
  A sampled comparison pairs pictures by time, so the candidate's offset from the source has to be
  removed first — and that offset was derived from the containers' own headers, as the video
  stream's start less the container's. Those two are equal in every real container, so the
  correction computed as zero for every file either sidecar has ever measured and was never once
  applied. It could not have helped anyway: two episodes of the same show, encoded by the same
  command on the same machine, are identical in every header field and need opposite answers —
  one scores 0.21 without a one-frame correction and 92.32 with it, the other 89.88 without and
  0.31 with. The difference is that frames are still occasionally lost in an encode, so whether a
  window lines up depends on how many went missing before it, which no header can say. All three
  machines now try the candidate a frame either way against a two-second window and keep whichever
  matched, which costs about a second and is the same probe on the server and both sidecars.
- **A finished candidate is no longer thrown away because the server is restarting.** A worker
  that had encoded a file, measured it and had its evidence accepted lost the lot to
  `Delivering the candidate failed (HTTP 502)` — a deployment had restarted the container while the
  bytes were going up, and the job went back on the queue to be done again from nothing. Delivery
  has always been resumable, since the server reports how much of the candidate it holds, so a
  blink should cost a pause; but only a narrow set of errors was being retried, and a 502 from a
  proxy in front of a restarting container was not among them. Worse on Windows, where the question
  "how much do you hold?" answered **zero** when it could not be asked at all — the same answer as
  a server that genuinely holds nothing — which would have sent a delivery back to the beginning
  and re-sent every byte. It now says it could not ask, and is retried like everything else. The
  bound is unchanged and stays where it belongs: the lease's own renewal loop gives the job up once
  no renewal has landed for as long as the server granted the lease for.
- **A repeated message is not a decode error.** Twenty-four good encodes were thrown away on a
  line that describes no fault at all. FFmpeg collapses consecutive identical messages into
  `Last message repeated N times`, and the decode-health gate counted that notice as a corrupt
  frame. The cruelty of it is which message was being repeated: the muxer's "non monotonically
  increasing dts" remark, which this gate already knows to ignore, and which hardware encoders emit
  routinely. So the ignored line was printed, FFmpeg noted it had repeated, and the note — not the
  line — failed the job: `1 decode error(s): Last message repeated 1 times`. The notice is now read
  as what it is, an account of how many of the previous message there were: a repeat of an ignored
  line is ignored with it, a repeat of a real error counts as the errors it stands for rather than
  as one, and a repeat with nothing before it counts nothing.
- **The dashboard no longer downloads the entire job history to find the three jobs that are
  running.** It asked for every job and sifted the result in the browser; on the library this was
  checked against that is 1,773 records, re-fetched every fifteen seconds. It now asks the server
  for the jobs with work outstanding.
- **A worker holding one job says "1 job".** It said "1 jobs", and the version that followed it
  lost the space before its separator. The same missing space was in the navigation's
  running/queued figure, which read "3/ 14".
- **The in-flight list no longer runs off the page.** It drew every outstanding job, and a real
  server carries a dozen or more — thirteen on the one this was checked against — which pushed
  everything below it off the screen. It shows the first six and says how many more there are.


### Fixed

- **The Windows sidecar says what each measured window scored.** A candidate measured on PICARD
  came back with a mean of 80.6 and a harmonic mean of 37.1 — a window full of zero-scoring frames
  beside a respectable average, which is the signature of two timelines misaligned rather than of a
  bad encode — and nothing in the log said which of its three windows had gone wrong. It now
  reports the frame count, mean, harmonic mean, lowest frame and how many scored near zero for
  every window, during the quality search as well as the final measurement, in the same words the
  macOS sidecar has used since that bug was first found there. The scratch directory goes on every
  exit path, so this is the only account of a measurement that survives the job.
- **An encode keeps every frame the source had.** Whole seasons were failing verification with
  harmonic means in single figures and a fifth percentile of zero, and the encodes were fine: FFmpeg
  was silently dropping frames. Its default frame-rate handling drops frames whose timestamps
  collide, and it does that on sources ffprobe is perfectly happy to call constant — a VC-1 WEBRip
  declaring 25/1 for both its average and real frame rates lost eight frames in its first two
  hundred seconds, about fifty an episode, gone from the library without a word. It also made the
  encode unmeasurable, which is how it was found: once the candidate holds fewer frames than the
  source, frame N of one is no longer frame N of the other and every windowed comparison comes
  apart. The same pair scored a harmonic mean of 9.4 against the source and 81 against a reference
  cut the same lossy way. The rule already existed for sources ffprobe had positively identified as
  variable; the dangerous source is the one that looks regular and is not, so it can no longer be
  conditional on having noticed. A frame-rate cap still takes over the cadence, and a remux still
  copies the stream untouched.
- **A job on the macOS sidecar ends when its process does.** A Mac sat in "Measuring" for fifty-two
  minutes with no FFmpeg running at all — lease renewing perfectly, menu bar animating, check-in
  loop answering every ten seconds, and the job never moving. The transcode runner treated
  end-of-file on the child's standard output as the child ending, but a pipe is only at its end when
  the last handle on its write side closes, and a pipe macOS creates is inherited by anything the
  app spawns while it is open: a load probe, a preview frame, another job's FFmpeg. Nothing could
  recover from it, because every part that might have noticed was working correctly. The pipes are
  now kept out of other children, and the process's exit — not the pipe — decides when a job is
  over. The same call was in the capability prober and the frame grabber, which would have hung the
  same way.
- **The Windows sidecar no longer waits on a pipe either.** It waited for the exit, which was right,
  and then read the tail of FFmpeg's diagnostics to the end, which could outlive it for the same
  reason. The exit is now the authority there too; the pipes are given two seconds to hand over
  what they still hold and no vote on whether the job is finished.
- **A moment's silence from the server no longer throws away an encode.** Both sidecars renew their
  lease every few seconds while a job runs, and a single refused renewal ended the loop and
  abandoned the work — so restarting the container, which happens on every deployment, discarded
  every encode running at that moment, minutes in, and the job went back to the queue to start
  again. Worse, every renewal failure was treated as final, including a 502 from a proxy in front of
  a container that was still coming up. A lease is now only given up when the server says it is gone
  — it lapsed, it belongs to another worker, the credential was refused — or when no renewal has
  landed for as long as the server granted the lease for. A lease the server really has reassigned
  still stops the encode at once.
- **The macOS sidecar's panel no longer hangs away from the menu bar.** Once a Mac had run a job
  and gone quiet, its panel sat detached below the menu bar with a gap above it — roughly the
  height of the film strip that was no longer there, which is exactly what it was: the window keeps
  the height its tallest content needed and the content settles at the bottom of it. The panel now
  takes the top of whatever height the window has. The machine-load card also stays on when idle
  rather than vanishing with the job, because an idle Mac still has a figure worth seeing and the
  panel no longer collapses to a single line the moment a job ends.
- **A worker that is plainly working is no longer marked offline.** Liveness was judged on check-ins
  alone, so a machine in the middle of a long job could be declared offline while it was renewing
  its lease every few seconds. Any authenticated request now counts as proof of life.
- **The Windows sidecar checks in while it works.** Jobs ran inside the check-in loop, so the server
  heard nothing from a busy worker until whatever it was doing finished. They now run beside it, and
  a stopping service drains them rather than cutting them off.
- **A library that prefers a worker now actually sends it work.** Setting every library to prefer a
  sidecar changed nothing, for a reason no setting made visible: a worker cannot be offered a job
  until a per-title quality has been chosen for it, that search runs on the server, and the server
  ran the encode straight afterwards. The job was unofferable right up to the moment the server
  started encoding it, so the preference had no instant at which it could apply. The search is the
  server's decision and stays there; the encode that follows is now handed back to the queue when a
  worker could take it, which is the point at which the preference finally means something. A job
  still awaiting its quality is no longer held for a worker either, since holding it was waiting for
  something that could not happen.
- **The queue says why nothing is running.** Ninety jobs queued, nothing running, nothing paused and
  no waiting reason was indistinguishable from a dispatcher that had stopped — every gate was
  reasonable and none of them said anything. It now reports, once a cycle, how many jobs were inside
  their window, how many this machine may run, how many were held for a worker, and whether media is
  streaming.

- **"Prefer a worker" now actually prefers one.** A library set to prefer a sidecar was still having
  every job run on the server. The preference gives a worker first refusal for a few minutes, and
  that clock ran from the moment a job was enqueued — but a library with an optimise window enqueues
  its work hours before the window opens, so the head start expired while the job sat ineligible to
  run at all. The instant the window opened, the server was free to take the entire backlog, and
  did. The hold now starts when a job first becomes runnable, which is what it always meant.
- **The queue shows how far the quality search has got.** A job selecting a per-title quality
  reports real progress, and the preview screen has always shown it, but the queue drew a sliding
  bar that said nothing — the progress bar was gated on the verification stage alone. The hero, the
  rows and the detail panel now show the percentage, and say "Selecting quality" rather than
  "Probing source" once it is measuring candidates, because by then it is no longer reading the
  source.
- **The Windows test-host guide now works when you follow it.** Provisioning a machine from
  `sidecars/windows/docs/test-host-setup.md` failed at seven separate points, several of them
  silently. Installing PowerShell the way it said produced a per-user alias rather than
  `C:\Program Files\PowerShell\7\pwsh.exe`, so sshd fell back to `cmd.exe` — the one thing that step
  exists to prevent. The OpenSSH capability needs a reboot before its service exists, so the
  commands that started and configured it could not have worked, and even after a reboot the service
  comes back set to start manually. In the distro, editing the SSH port did nothing because Ubuntu
  24.04 socket-activates ssh, leaving the host on port 22 with no error to say so; the port-forward
  command never expanded its own argument; and `sudo` prompted for a password no script could
  supply. The guide now carries what actually works, including why mirrored WSL networking removes
  the port-forward entirely, and how to reach the distro from a machine with nobody logged in.

### Added

- **The Workers tab shows how busy each machine is.** A remote worker was a black box: it either
  took a job or it did not, and there was no way to see whether the Mac in the other room was
  saturated, idle, or sharing its CPU with something else. Sidecars now report CPU and GPU load
  with every check-in, and every few seconds while a job runs, so the figure beside a running
  encode is current rather than a check-in old. A worker that cannot measure itself reports
  nothing and is shown as reporting nothing, because "idle" and "no answer" are different answers
  to give someone deciding where work should go. GPU is labelled as utilisation only: a hardware
  encode can run on a media engine that reports nothing at all, so the number reads low while the
  machine is flat out.

### Fixed

- **The macOS sidecar no longer freezes on launch behind a Keychain prompt nobody can see.** An
  upgrade that changed the app's signature left the stored credential unreadable, and the read that
  found this out blocked the main thread waiting on a dialog — so the app started and then stopped
  responding, with no window and no Dock icon to show for it, and nothing in the log. Two guards
  meant to prevent exactly this did not work: the code suppressed Keychain interaction with an
  `LAContext`, which governs the data protection keychain and has no bearing on the legacy
  keychain's dialog, and it deferred the read into a task that was already on the main actor and so
  blocked identically. The read now happens off the main actor with the legacy dialog properly
  suppressed, an unreadable item is discarded as it was always meant to be, and the app says in its
  log what it found.

### Added

- **The macOS sidecar can be paired from a terminal.** `--pair <server>` reads a PIN from standard
  input, pairs, and exits — so a Mac can be set up over SSH, scripted onto several machines, or
  recovered remotely when a pairing is lost, none of which was possible when the pairing sheet was
  the only way in. The PIN comes from stdin rather than an argument so it never reaches `ps` or a
  shell history.

- **The Workers tab shows which build each sidecar is running.** Until now the only version on
  screen was the protocol version, which says what the two ends agreed to speak and nothing about
  what is installed — so a Mac quietly ran a build two commits behind the fix it needed, and
  nothing on the page could have told you. A sidecar now reports its own version and build number
  on pairing and on every check-in, since upgrading it does not re-pair it. A worker that reports
  nothing is shown as reporting nothing rather than being assumed current.
- **A Windows sidecar has begun, starting with capability probing.** A Windows machine will
  contribute spare encoding capacity the way a Mac does, as a service so it works with nobody logged
  in, with a tray application as its window onto that service. The first piece is the part worth
  getting right before anything else: every encoder, hardware decoder and VMAF backend is proved by
  running it, never read from FFmpeg's listing, because a build lists NVENC on a machine with no
  NVIDIA card. NVIDIA hardware VMAF is scored for real, since the server sends a GPU measurement
  command on the strength of that answer alone.
- **An orphaned sidecar can be removed from the Workers tab.** Revoking keeps the record, which is
  right for a worker turned off deliberately, but pairing the same machine again left the old entry
  on the list for ever with nothing that cleared it. Remove deletes the record and its lease
  history. It is offered only for a worker that is revoked or offline, and refused outright while
  one is still holding a job, since removing it mid-job would strand the work.
- **The sidecar says what it is working on and how fast.** A running job is named by its file
  rather than a job number, which answered the question nobody was asking, and the two transfer
  stages show a smoothed rate beside the byte counts. The header line names the real stage, so a
  source still downloading no longer reads as "Encoding".
- **The macOS sidecar has an Options panel, and work can be moved off the startup disk.** A job's
  source and candidate can go in the app's own folder, in a folder you choose, or on a RAM disk
  created for that job and destroyed when it ends. A job needing more working space than the memory
  budget runs on disk instead of being refused, because losing work to a preference would be worse
  than ignoring the preference. The budget defaults to a quarter of installed memory and is
  adjustable between a twentieth and a half. Stray RAM disks from a crash are swept at launch.
- **The macOS sidecar can encode AV1, and decode it in hardware.** SVT-AV1 is bundled, so a
  library targeting AV1 can now run on a Mac; the server already named `libsvtav1` for a software
  AV1 target, so nothing on the server side changed. Apple ships no AV1 encoder in VideoToolbox on
  any Apple Silicon, M5 included, so AV1 encoding is on the CPU. Decoding AV1 is a hardware path
  the chip does have, and FFmpeg 8.0 is the first release carrying the VideoToolbox AV1 hwaccel, so
  the pinned FFmpeg moves from 7.1.2 to 8.0.3. That release also carries the x265 build guard 7.1.2
  was pinned for.
- **The macOS sidecar ships as a disk image you install by dragging.** A release now produces a
  signed, notarised and stapled `.dmg` alongside the zip, opening with the app beside a shortcut to
  Applications. A zip leaves the app wherever the browser put it, and a menu-bar app living in
  Downloads is one tidy-up away from disappearing. The app also has an icon at last, generated from
  the same mark the web app uses, instead of Finder's blank placeholder.
- **The macOS sidecar can be built as a notarised, distributable app.** `release-app.sh` signs
  with a Developer ID, archives with `ditto`, submits to Apple, staples the ticket to the bundle and
  checks the result the way Gatekeeper will; a `sidecar-v*` tag does the same in CI and attaches the
  zip to the Release, caching the hour-long FFmpeg build against the tags it pins. The app also
  carries a real version instead of a hardcoded 0.1.0.
- **The macOS sidecar's menu shows what this Mac is actually doing.** A running job gets a
  time-lapse of the frames going through the encoder, with a strip beneath showing the run, and a
  real progress bar for the two stages that have one: bytes received while a source downloads and
  bytes sent while a candidate is delivered. A GPU reading sits alongside, stating plainly that
  VideoToolbox encodes on the media engine that macOS does not report. Frames and GPU are sampled
  only while the menu is open. The menu itself is grouped into cards with a status colour carried
  from the header, and `--render-menu` writes a picture of every state so a layout change can be
  reviewed without a paired server and a running job.
- **A dropped source download resumes instead of starting a multi-gigabyte file again.** The macOS
  sidecar fetches sources in bounded 64 MB byte ranges, keeps every complete range across transient
  failures, and asks for the next missing byte. It validates each `Content-Range`, requires the
  source hash on every response, and still hashes the assembled source before ffmpeg sees it. A
  server that predates ranged delivery can return the whole file as before.
- **A remote job keeps its lease during every long-running stage.** Renewal used to run only beside
  ffmpeg, leaving a slow source download or candidate upload able to outlive its lease. Fetching,
  encoding, VMAF measurement, and delivery now all renew with their current stage; if renewal says
  the lease is gone, the in-flight transfer or process is cancelled immediately.
- **The macOS sidecar has its own CI gate.** Pull requests and protected-branch pushes now run the
  Swift protocol/lifecycle suite and a release build on an Apple Silicon macOS runner, so this
  separately versioned client can no longer regress while the Linux backend and web jobs stay green.
- **The macOS sidecar rechecks free scratch space before it downloads a claimed source.** The
  server already considers reported capacity while assigning work, but free space can change
  between a heartbeat and a claim, especially with several jobs at once. The runner now measures
  the actual work volume immediately before transfer and hands back a job that cannot still hold
  its source plus candidate allowance; an unreadable capacity fails closed before any media moves.
  Every heartbeat also refreshes that same work-volume capacity instead of repeating the value
  measured at launch, so a low-space Mac stops being offered work rather than repeatedly refusing it.
- **A library can say where its work may run once remote workers are on.** Advanced options gain
  **Where this library's work may run**, shown only while remote workers are switched on and the
  preview flag is present: *Here or on a worker* (the default, and what every existing library
  upgrades to), *Only on this server*, *Prefer a worker* (held for an online, non-draining worker
  for up to ten minutes, then this server takes it), and *Only on workers*. The choice is a filter
  over the one shared queue, never a second queue: a job keeps its priority and age wherever it is
  allowed to run, the local dispatcher and a worker's claim honour the same rule from
  `WorkPlacementPolicy`, and a library kept on this server is never offered to a worker, neither
  by the cheap pre-filter nor by full preparation. While remote workers are off every placement
  runs here, so a library set to *Only on workers* cannot stall for a feature not in use; the
  editor says so in one line when it is hiding a non-default choice for that reason. Adaptive
  per-title VMAF libraries still run here whatever the choice says, and the editor says that too.
  New `workPlacement` on the library API and in config backups (an older backup restores as
  *Here or on a worker*); migration `AddLibraryWorkPlacement`.
- **A remote worker can be drained.** `POST /api/workers/{id}/drain` asks a worker to finish what
  it holds and take no more: its leases still renew and deliver, the claim route offers it nothing,
  the local dispatcher stops counting it as a worker a *Prefer a worker* library could wait for,
  and its heartbeat response says `draining` so the sidecar can show it. `DELETE
  /api/workers/{id}/drain` resumes it, and refuses a revoked worker with `409` because only
  pairing again brings one back. `GET /api/workers` gains `drainRequestedAt` and `heldLeases`, the
  jobs a drain is waiting on. Migration `AddWorkerDrain`.
- **The Workers tab shows what each machine is doing.** Each paired sidecar is now a card:
  status (Online, Draining, Drained, Offline, Revoked), what it proved it can do, what it is working
  on with a stage and a progress bar, its load and free scratch, when it was last seen, and its last
  problem. **Drain after this job**, **Resume taking work** and **Revoke** sit on the card. Progress
  comes from the sidecar's lease renewals, which now carry the stage and ffmpeg's encoded seconds
  (and happen at least every fifteen seconds while encoding); the server scales the seconds
  against the source duration, so the queue row and the card move from one number. "Last problem"
  is written by the server where it refuses or discards something the worker did — a lapsed lease,
  a candidate encoded from the wrong source or with the wrong hash, a delivered candidate that
  failed verification — because the worker itself never learns of those. Migration
  `AddWorkerActivity`; the macOS sidecar sends the new renewal body.
- **A queue row says where a remote job is.** A leased job reads "encoding on Mac Studio…" with
  the worker's own progress bar (or "sending the source…", "returning the candidate…"), a
  delivered one "returned from Mac Studio · waiting to be verified", and the "Now" card names the
  machine instead of showing this server's CPU and GPU graphs for work it is not doing. A queued
  job its library keeps off this server reads "waiting for a worker…", judged by the dispatcher's
  own rule so the row never says waiting for a job the server would start. `GET /api/jobs` gains
  `workerName`, `remoteStage` and `waitingForWorker`.
- **A remote worker measures VMAF, and the server decides whether to believe it.** An assignment
  now carries the server's own libvmaf command for each measurement window, with placeholders for
  the worker's paths, fixed at claim and recorded on the lease. The macOS sidecar runs them after
  its encode and posts the raw JSON logs with both hashes to `POST
  /api/workers/leases/{id}/quality` before delivering the candidate; the server parses and pools
  the logs with the same code that reads a local measurement. At verification the evidence stands
  in for this server's VMAF pass, roughly half the cost of verifying, only when it is bound to the
  delivered candidate's hash and to a policy at least as strict as the library requires now.
  Otherwise the server measures VMAF itself and writes why on the worker's card. Every other gate
  is still repeated here, and a low score fails the candidate the ordinary way. New stage
  `Measuring`; migration `AddLeaseQualityEvidence`.
- **The macOS sidecar survives a lid and a quit.** While a job runs it holds a system activity
  assertion, so macOS neither naps the app nor idles the machine to sleep under an encode. When
  the Mac sleeps anyway the job is handed back first and the server reassigns it at once, rather
  than two minutes later when the lease lapses; check-ins resume on wake. Quitting the app
  mid-job hands the job back before exiting. The menu gains **Start at login**, registered
  through the system's login-item service.
- **A remote worker decodes in hardware when it proved it can.** A worker that proved
  VideoToolbox decode by a real decode is sent a command that decodes with it, for VideoToolbox
  encodes, with the frames left in system memory so every software filter still applies; the
  claim requires the proved decoder and the lease records it. A delivered candidate that fails
  verification with the signature of decoder corruption is not failed: the job is requeued to
  decode in software wherever it runs next, and the worker's card says why. Migration
  `AddDecodeFacts`.
- **A candidate can be delivered in resumable chunks.** `GET …/result/offset`, `PATCH …/result`
  with `X-Optimisarr-Offset`, and `POST …/result/complete` let a worker append a multi-gigabyte
  candidate 64 MB at a time and, after a dropped connection, ask where it got to and carry on;
  the assembled file is hashed and judged exactly as a whole upload, and the staging file is
  named by lease so a resumed upload can only continue its own transfer. The macOS sidecar
  delivers this way when the server offers it and in one piece otherwise.
- **The macOS sidecar runs more than one job at once, and works again after a relaunch.**
  **Jobs at once** in the menu chooses one to four parallel jobs; the choice is persisted,
  reported on every check-in, and filled from each check-in while slots are free, with every job
  listed in the menu. Relaunching the app used to leave it reporting no encoders and zero
  concurrency — "Drained" on the Workers tab — until it was paired again, because capabilities
  were only probed at pairing; the machine is now probed on every launch.

### Fixed

- **A worker now records what its VMAF measurement actually did.** Its scratch directory is deleted
  on every exit path, so after a job ended the command, the files it compared and the score it
  produced existed nowhere. Each window is logged with its frame count, mean, harmonic mean, lowest
  frame and how many frames scored near zero, along with the timing shift applied — a window full of
  zero-scoring frames beside a respectable average is the signature of two timelines misaligned
  rather than of a bad encode, and an average alone hides it.
- **The worker's timing-shift guard tested the wrong thing.** Its check for a gap too small to
  matter multiplied the source lead by a million and compared that, rather than the difference
  between the two leads, for want of a pair of brackets. It gave the right answer for every real
  pair, which is why it went unnoticed.
- **Each job being processed gets its own card, with its own artwork.** Every running job shared
  one card carrying only the first job's backdrop, so three jobs from three different shows read as
  one thing behind the wrong picture. With remote workers this is the common case rather than a
  corner: several jobs run at once and none of them is "the" job.
- **The macOS sidecar's menu no longer changes shape or slides sideways while a job runs.** Each
  thumbnail in the film strip asked to fill the available width with no upper bound, so two dozen
  of them demanded far more than the menu's 340 points: the window grew, the content shifted left
  out of view and the panel turned square as frames accumulated. The strip is now a fixed number of
  fixed-size slots showing the tail of the run. The job number also rendered as "#5,643", because
  an integer in a label is grouped by locale.
- **A worker is no longer offered a job it has just handed back.** A released job returns to the
  queue at once, and the claim loop offers the highest-priority queued job to whoever asks next, so
  a worker that could not run a job took it again on its very next check-in and downloaded the
  whole source afresh to fail the same way. A handback now earns that worker a ten-minute pause on
  that job, which is long enough to break the loop and short enough that a Mac which was merely
  asleep is useful again quickly. The pause is per worker, so another machine can still take it. A
  job handed back three times stops being offered to workers at all and is left for the server.
- **A worker is no longer sent a job whose audio encoder it does not have.** Advanced options
  offer Opus and MP3, which the server emits as `libopus` and `libmp3lame`. The macOS sidecar's
  bundled FFmpeg links no external audio libraries and has neither, and capability matching only
  ever considered video, so such a job was handed over, failed with "Unknown encoder", and came
  straight back to be offered again. The sidecar now proves its audio encoders with a real encode
  and advertises them, and the matcher checks the job's encoder against that list. Audio that is
  copied names no encoder and needs none.
- **A worker's capabilities are refreshed on every check-in, not only at pairing.** The sidecar
  re-probes itself at each launch, but had no way to say so, so a rebuilt FFmpeg or an encoder that
  stopped opening left the server scheduling against whatever was true when the two were first
  introduced. Only pairing again corrected it. A check-in that omits capabilities, as an older
  sidecar does, leaves them untouched rather than emptying them.
- **The macOS sidecar's bundled FFmpeg runs on machines other than the one that built it.** The
  0.1.0 and 0.1.1 downloads linked Homebrew's `libxcb` and failed to start anywhere it was absent.
  The build set `PKG_CONFIG_PATH`, which *adds* to pkg-config's built-in search path, so configure
  still found `/opt/homebrew/lib/pkgconfig` and linked what it discovered. It now sets
  `PKG_CONFIG_LIBDIR`, which replaces that path, and passes `--disable-autodetect` so nothing is
  linked unless it is named. The build already checked for this and only printed the result; the
  check now fails the build, for both `ffmpeg` and `ffprobe`.
- **The macOS sidecar's bundled libx265 no longer crashes on its first frame.** Any libx265 encode
  segfaulted, at any resolution and with any encoder settings. FFmpeg's wrapper guards x265's
  multi-layer encoder API with `X265_BUILD >= 210` and no upper bound; x265 reverted that API at
  build 213, so a wrapper built against x265 4.2 passed an array of pointers where the library
  expected an array of pictures, and the pointer it read back was overwritten with zero. Upstream
  added the missing `X265_BUILD < 213` bound in 7.1.1, so the pinned FFmpeg moves from `n7.1` to
  `n7.1.2`. x265 stays at 4.2.
- **The macOS sidecar proves every encoder before advertising it, CPU ones included.** It used
  to trust `ffmpeg -encoders` for software encoders and only test-encode the VideoToolbox ones. The
  bundled libx265 segfaults on its first frame on Apple Silicon, and the sidecar advertised it
  anyway, so the server could have chosen an encoder that would never finish a job. Every listed
  encoder now has to complete a three-frame throwaway encode at launch, and a crash counts as a
  refusal. The ffmpeg build script also takes its tags and extra x265 cmake flags from the
  environment, so a rebuild can be tried without editing it.
- **The macOS sidecar's work-loop tests wait for a condition instead of a fixed delay.** A test
  that slept 200 ms and then asserted the job had run failed on a loaded CI runner where the first
  claim had not yet gone out, reporting a defect that did not exist. The shared `waitFor` helper
  polls with a generous timeout, so these tests stay fast locally and honest under load.
- **The queue shows the command a remote worker will actually run.** A job leased to a worker
  kept whatever ffmpeg arguments and encoder this server last used for it, so the first real remote
  job displayed a stale QSV command while the Mac was encoding with VideoToolbox. Claiming now
  records the worker's encoder and arguments on the job.
- **Why a worker's VMAF evidence was refused is now in the server log.** The worker's card keeps
  only its latest problem, and a verification verdict overwrote the refusal within minutes, leaving
  no trace of the reason. Both the refusal, with its objections, and an acceptance are logged.
- **The macOS sidecar stops asking for Keychain access over and over.** An ad-hoc signature is
  derived from the binary, so it changes on every build and the Keychain treats each rebuilt copy
  as a different application; reaching the stored pairing then raised a password prompt that kept
  coming back. `make-app.sh` now takes a `SIGNING_IDENTITY` and signs with a real certificate,
  whose identity is stable across rebuilds, applying the hardened runtime and a timestamp and
  signing the bundled ffmpeg and ffprobe first. The credential store also tries the data protection
  keychain before the legacy one, and an item it cannot read without a prompt is removed and
  reported as "not paired" rather than asked for again.
- **Sampled VMAF no longer scores a candidate against its own neighbouring frames.** Both inputs
  of a sampled window are seeked to the same whole second and then paired by timestamp, but FFmpeg
  stamps frames relative to each file's container start, which is the earliest stream. A source
  whose audio leads its video by a frame of priming and a candidate whose video starts a frame
  into its container therefore present the same picture 20 ms apart: half a frame, exactly the
  cadence filter's rounding tie, so each window was a coin toss between frame N and frame N+1.
  Held frames still scored well and moving ones scored zero, which is the "lowest frame 0, mean in
  the 80s" signature that the decoder-corruption check then read as a broken hardware decode. The
  first real remote job on 2026-09-13 was re-encoded three times on that reading and failed anyway;
  on the same file the corrected measurement scores every window in the low 90s with no frame
  under 70. The measurement now seeks to the nearest source picture instant, so retained frames sit
  on slot centres, and removes the candidate's extra lead before cadence rounding. Locally the
  server measures both leads from its probes; a remote worker measures them itself with its
  ffprobe and fills in a token the server leaves in the filter, and reports no evidence rather
  than half an answer when it cannot. Full-file measurements, which rebase both timelines, were
  never affected.
- **The Workers tab now notices a sidecar pairing without a reload.** While a pairing code was on
  screen the page only counted down; it never asked the server whether the code had been redeemed
  and never refreshed the worker list, and with no worker listed yet it never refreshed at all. A
  freshly paired Mac therefore stayed invisible, under a code that had already been used, until the
  operator reloaded. The page now polls every two seconds while a code is showing, drops the code
  the moment the server no longer has it, and keeps a slow refresh going even when the list is empty.

## 0.2.12 — 2026-09-10

### Fixed

- **A corrupt hardware decode is now re-encoded with software decode instead of being retried at
  a higher quality and then excluded.** On two different Intel hosts, QSV decoded certain H.264 MKV
  sources into broken frames (159 of 959 in one window, all scoring zero) while the same hevc_qsv
  encoder fed by software decode scored 96. The verification gates rejected every such output, so
  no original was ever touched, but the rejection looked like a weak encode: the job spent a second
  full encode on the higher-quality retry, failed again the same way, and the file was auto-excluded
  for good. On one install that had happened to 265 MKV files while MP4 sources never failed once.
  A hardware-decoded output that fails with decoder corruption's signature — decode errors, or any
  frame below the catastrophic VMAF floor — is now re-encoded once with software decode feeding the
  same encoder, and that second result is what the gates judge. The report's context records the
  retry and why. A weak but intact encode, whose worst frame stays above the floor, keeps the
  higher-quality retry as before. Files auto-excluded by the old behaviour are not re-queued
  automatically; un-exclude them and they will be tried again the new way.

- **The progress bar could reach 100% with minutes still to run
  ([#95](https://github.com/Jellman86/optimisarr/issues/95)).** The reporter's diagnostics showed
  the encode alive and busy the whole time: ffmpeg at 280% CPU, and the job finishing on its own.
  The bar had believed the wrong clock. Progress is read from two clocks, encoded time and encoded
  frames, and took the more advanced one; a frame count derived from a nominal rate came up short,
  so the frame clock passed 100% while the time clock, still inside its range, said 94%. A clock
  that has run past its own end has proven its expectation wrong, so it is now disbelieved in
  favour of the other; only when both have overrun does the bar stop at 99% and drop the
  seconds-left estimate rather than print "~2s" from a figure it can no longer trust. The probe
  also now reads the exact frame count mkvmerge writes into Matroska files (`NUMBER_OF_FRAMES`),
  which the rate-derived estimate was standing in for.

- **A TV library's type badge read "Tv".** The API serialises the media type as `Tv` while the
  label lookup only knew `TV`, so the raw enum name leaked into the badge (and the end-to-end mock
  sent `TV`, which hid it). The lookup now accepts both and the mock sends what the API sends.

- **A transcode could sit at "100% · ~2s left" until the container was restarted
  ([#95](https://github.com/Jellman86/optimisarr/issues/95)).** The status was still Transcoding,
  which means ffmpeg had not exited; on a healthy encode the final progress block and the exit are
  the same instant (measured 0.00 s apart with the bundled build). Two things were wrong. The bar
  was rounding a value the backend deliberately keeps below one, so it claimed a finish that had
  not happened and then computed a seconds-left figure from the sliver that remained. And nothing
  watched the process: an ffmpeg that stopped exiting, or stopped reporting, held its queue slot
  forever. The bar now floors to 99% until ffmpeg actually exits, the final block is shown as
  "Finishing…" with no estimate, and a stall monitor fails the job with a reason — two minutes
  without an exit after the final block, or thirty minutes without any progress while the queue is
  not paused — and discards the output, so the retry and exclusion policies see it like any other
  failure. A paused encode is never counted; SIGSTOP silences it on purpose.

- **A frame-rate-capped encode could fail its own quality check.** The cap thinned frames with
  FFmpeg's `fps` filter, which picks each output slot by nearest timestamp. On an exact 2:1 every
  odd source frame sits precisely on the rounding boundary, so which neighbour is kept depends on
  the stream's timebase and on whether timestamps were reset first — and the verification's
  reference preparation resets them before thinning while the encode does not. The two kept
  different frames for half the picture, and a 60 → 30 encode that scores VMAF 97 against the
  right frames scored 48 against the wrong ones and was failed. Both sides now keep frames by
  index, recovered from each frame's own time and the probed source rate, which has no boundary to
  fall on; verified at 97 on the same encode. A variable-frame-rate source is no longer capped,
  since it has no "every second frame" that means the same thing to both sides. Found on the first
  real hardware run of the cap; no released build carried it.

- **The weekly secret scan now acknowledges three reviewed historical documentation examples.**
  Exact Gitleaks fingerprints suppress only the known placeholder authorization headers; new or
  changed findings continue to fail the scan.

### Changed

- **The Libraries page is calmer, and every control lives in one place.** Each library is now a
  card that leads with the number that matters (how many files) and a plain-words status: "All
  already optimal" in muted text, or "12 ready to optimise" in cyan when something is actually
  waiting — the only time the summary lights up. The four badges that were identical on every
  library (preset, schedule, auto-replace, "access ok") are gone; preset and schedule read as a
  short icon list under the path, and access is only mentioned when it is a problem. Scan is the
  one button on the card; Enqueue, Configure and Delete sit in a keyboard-operable "more actions"
  menu, so the destructive action no longer sits at equal weight to the primary one. Cards go two
  to a row and stack on a phone. "Skipped" now explains itself on hover and points at Configure ›
  Candidates for the per-file reason.

### Added

- **Stronger adaptive quantisation now reaches SVT-AV1
  ([#95](https://github.com/Jellman86/optimisarr/issues/95)).** The toggle used to do nothing on a
  CPU AV1 encode, which is exactly where the reporter tried it. SVT-AV1 already runs delta-QP
  adaptive quantisation under CRF, so "stronger" is its variance boost, which raises quality in
  flat and dark blocks on top of that default; it is sent as
  `enable-variance-boost=1:variance-boost-strength=2` through `-svtav1-params`, the only door
  SVT-AV1 options have in FFmpeg. Needs SVT-AV1 2.1 or newer; the bundled jellyfin-ffmpeg carries
  3.1.2 and accepted it on a real host. Intel QSV and VA-API still receive nothing: FFmpeg's shared
  VAAPI encoder has no per-block quantiser control at all, and QSV's only nearby knob is documented
  for bitrate-driven modes rather than the constant-quality mode used here. The library form's
  support note now says so.

- **Groundwork for remote transcoding workers, hidden in this release.** A remote worker cannot
  yet do a job for you: the macOS sidecar has done one end-to-end encode on a developer's
  machine, and worker-side quality measurement, drain controls, credential binding, resumable
  transfers, signing, and the Windows sidecar are still to build. Everything below therefore sits
  behind `OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS=true`: without it the **Remote workers** switch
  and the **Workers** tab do not appear, the setting cannot be turned on, and every worker route
  answers 403 `workers.unavailable`, whatever an older database may have stored. The pieces that
  landed, kept here so the record is complete:
  - **A delivered candidate larger than 30 MB was refused.** The result route inherited Kestrel's
    default request body cap, meant for form posts, so the first real delivery from a Mac sidecar
    failed with "request body too large" and the worker handed the job back. The route now lifts the
    cap; it already streams the body to disk in bounded chunks, so no memory is at stake. Found by
    the live work-loop test on real hardware.

  - **A delivered candidate was named after the source rather than its own container.** A worker
    told to produce MP4 from an MKV source had its candidate stored as `.mkv`, and the replacement
    takes the final extension from that name. The container the assignment promised is now recorded
    on the lease when it is granted (migration `AddLeaseOutputExtension`) and the candidate is named
    from it; a lease with no recorded container cannot be delivered against. The same live run also
    found that looking up the delivering worker ordered leases by a date in SQLite, which SQLite
    cannot do; the ordering now happens in memory and a test asks the real database. Both found on
    the first real delivery.

  - **The macOS sidecar now does work.** On each healthy check-in while idle it claims a job, and
    runs it end to end: the server's command is validated against an explicit contract before a byte
    is fetched (known options only, the only input and output are the two placeholder tokens, no value
    that looks like a path — anything else is refused whole and the job handed back with the token
    named); the source is fetched by lease into the app's own scratch and hashed, and a transfer that
    does not match the server's hash is never encoded; the bundled ffmpeg runs while the lease is
    renewed, and losing the lease stops the encode; the candidate is hashed and delivered with both
    hashes for the server to verify exactly as it would a local encode. The menu shows the job and
    stage, and how the last job ended. Scratch is removed on every exit path; forgetting the pairing
    cancels a running job. One job at a time. VMAF is not yet measured on the Mac; the server measures
    it itself for now.

  - **A candidate delivered by a remote worker is now verified and can earn replacement.** Before
    this, a delivered candidate was set to Verifying, where nothing picked it up, and the next
    restart's recovery sweep deleted it as an interrupted encode. Delivery now lands the job in a new
    **Delivered, awaiting verification** status. The dispatcher picks such jobs up ahead of starting
    new encodes, under the same concurrency cap and activity policy, rebuilds the encode contract for
    the worker that produced the candidate, and runs every local gate against it — decode, duration,
    tail, streams, size, resolution, frame rate, and the VMAF comparison — through exactly the path a
    local encode takes. A candidate that passes becomes ready to replace or is auto-replaced as the
    library asks; one that fails is retried at higher quality or failed, as before. Restart recovery
    now tells a delivered candidate mid-verification from an interrupted local encode and keeps it.
    The queue shows **Encoding remotely** and the new status by name, both count as active, and
    clearing or cancelling treats a delivered candidate as pending work. A result arriving for a job
    the operator has cancelled is refused rather than quietly reviving it. VMAF is re-measured here
    for now; accepting a worker's own measurement is wired in with the sidecar's work loop.

  - **A remote worker can now be handed an executable assignment.** Until now every claim returned
    nothing: the assignment named no encoder and carried no encode policy, so no sidecar could be
    offered work (the characterisation test that pinned this now asserts the opposite). A claim now
    runs the same preparation as local dispatch — fresh probes, crop detection, the picture, audio
    and track contract, verification policy — with the encoder chosen from what the worker proved,
    in the same preference order this machine uses for its own hardware, and hands over the exact
    FFmpeg argument array this machine would have run. Two tokens stand in for paths, `{{input}}`
    and `{{output}}` with the container extension attached, so no path on the server is ever sent
    and a worker substitutes only its own scratch. The assignment also states the VMAF requirement
    (whether to measure, which model, frame subsample, clip mode, thresholds) so evidence can be bound
    to the policy this machine will judge by. Not offered, each with a reason in the debug log:
    remux, audio and image jobs, and jobs from adaptive-VMAF libraries whose per-title quality has
    not yet been chosen, because that selection runs on this machine's encoder and a quality chosen
    for one encoder means nothing on another. The VideoToolbox encoder family is now understood
    end to end — selection, quality, preset, tuning and the command builder — so a Mac that proves
    `hevc_videotoolbox` receives `-q:v` on Apple's scale rather than a CRF it would reject. That
    quality line is a straight mapping and still owes calibration on real hardware; the VMAF gate,
    not the mapping, is what guarantees a result.

  - **The macOS sidecar now knows what its Mac can actually do.** It bundles its own ffmpeg, built
    from pinned source rather than downloaded — no prebuilt Apple Silicon build met the requirement,
    and a worker that cannot measure quality cannot do the job at all. It then proves its hardware
    instead of assuming it: each VideoToolbox encoder is confirmed with a real throwaway encode, and
    hardware decode by encoding a clip and decoding it back, because every Apple build lists
    VideoToolbox whether or not a given machine can open it. Capabilities are probed at pairing, so
    what the server records is what the machine could do just then. A Mac that proves nothing reports
    nothing and is never offered work. **It still transcodes nothing** — no work is requested, because
    the server cannot yet finish a job returned by a worker.

  - **Remote transcoding sidecars can now be paired with a PIN.** Settings gains a **Workers** tab.
    Press Pair a sidecar, then type the code and the server address it shows into your sidecar app.
    The code lasts five minutes, works once, and is destroyed after five wrong entries, so a code
    short enough to retype stays safe. Paired workers are listed with their platform, encoders, and
    status, and can be revoked; revoking ends a worker's access immediately and keeps the record.
    Optimisarr remains the only thing that replaces, quarantines, moves, or deletes a file — a worker
    never can. **No work reaches a sidecar yet**, so pairing has no effect on your library today; it
    is there so a connection can be set up and tested while the rest is built. The entries below
    describe the routes a worker will use once that is true — claiming, fetching a source, returning
    a candidate — none of which can currently be exercised end to end.
  - **Remote workers are off unless you turn them on.** Settings → General has a Remote workers
    switch, off by default and off on upgrade. While it is off there is no Workers tab and no sidecar
    can pair or check in, so a normal single-container install is unchanged and never has to think
    about it. Turning it back off stops check-ins immediately but keeps what is already paired, so
    nothing is lost and turning it on again restores it.
  - **A remote worker can now return the file it encoded.** The upload is checksummed on arrival and
    refused if it does not match, if it was encoded from a different source, or if the worker no
    longer holds the job. An accepted file waits for verification and cannot replace anything until
    every check Optimisarr runs on its own transcodes has passed against it too.
  - **A remote worker can now download the file it has been given.** Transfers resume where they left
    off if the connection drops, and come with a checksum so the worker can confirm it received the
    file intact. A worker can only ever fetch the exact original it was assigned, and only while it
    still holds the job.
  - **The route for a worker to claim a job now exists, but no job can be offered through it yet.**
    A paired sidecar can ask for work, and Optimisarr will only ever hand out a job where the worker
    has proved it has the encoder, VMAF support, scratch space and spare concurrency that job needs.
    A claimed job leaves the queue so this machine will not also run it, and comes straight back if
    the worker gives it up or goes silent. In practice nothing is handed out: the offer names the
    encoder recorded on the job, and that is only written when *this* machine transcodes, so a queued
    job has none and the request is correctly refused as incomplete. Remote transcoding therefore has
    no effect on your library in this release.
  - **Paired sidecars now report in, and the Workers list shows whether each one is reachable.** A
    worker checks in every 30 seconds using the credential it was given at pairing, and is shown as
    offline after two minutes of silence rather than on a single missed check-in, so a brief network
    blip does not make the status flicker. Revoking a worker stops its check-ins immediately.

- **A library can now cap frame rate on re-encode.** Advanced options gain **Cap frame rate at**,
  with 60 and 30 fps stops, beside the resolution controls; this completes the framerate ask in
  #95. It is a cap, not a target: a faster source is halved until it sits under the cap (60 → 30,
  59.94 → 29.97, 120 → 30), and only clean halvings happen, because any other ratio repeats or
  skips a frame every few and judders. A source already at or under the cap keeps its rate, and so
  does one that no halving brings cleanly under it — a 45 fps source under a 30 cap is left alone
  rather than made worse. The VMAF check decimates the original identically, so it judges the frames
  that were kept against their own source frames rather than against neighbours, and the structure
  gate holds the output to the intended rate, so an encode whose fps filter was dropped somewhere
  cannot replace the original as if it had been capped. A capped encode takes over cadence from the
  variable-frame-rate handling, forces software decoding for that job (as a downscale does), and
  scales its progress estimate to the frames that survive. Nothing is set by default.

- **A library can now remove black bars on re-encode.** A **Remove black bars** switch, off by
  default, detects letterbox and pillarbox bars and crops them away, so players show the right
  shape and nothing is spent encoding black. The quality check compares against the original
  cropped the same way, so it measures the picture that is kept — which also means it cannot catch
  a wrong crop. The safety is in how the crop is chosen: several scenes are sampled and the crop
  keeps everything any of them kept, so a dark scene cannot narrow it; bars a few pixels wide are
  ignored, and a crop that would remove most of the frame is treated as a detection failure and
  skipped. The decided crop is recorded on the job so a retry reuses it rather than detecting
  again. One limitation is stated plainly in the form: a film that switches aspect ratio partway
  through can lose picture in those scenes if no sample lands on them, and the quality check will
  not warn. Leave it off for such material.

- **A library can now downscale video on re-encode.** Advanced options gain a **Downscale to**
  choice beside **Skip files above**; the two mention a height and mean opposite things, so they sit
  together. Sources already at or below the chosen height keep their own size — this only ever
  shrinks. Under the hood the exact output size is computed once from the probed source and handed
  to both the encode filter and the verification gate, so the two cannot disagree about rounding.
  That gate previously rejected any change of resolution with a message naming a "resize policy"
  that did not exist; it now has one, and holds an output to the size the encode intended rather
  than to the source. The VMAF check still compares against the original at full size, so a heavy
  downscale can honestly fail a strict quality floor. A downscale forces software decoding for that
  job, because the scale filter cannot read frames a hardware decoder leaves on the GPU; the hardware
  encoder is unaffected. Nothing is set by default.

- **A minimum bitrate can now sit under the maximum.** The **Fine-tune the encoder** group offers a
  floor once a cap is set, completing the bitrate pair asked for in #95. It is deliberately the
  less useful half: a floor forces bits into scenes that need none, so it costs space rather than
  saving any, and exists for streaming setups that stall at very low bitrates. It is refused
  without a cap or above one, because a floor is a window constraint and an inverted or open
  window cannot be honoured. It reaches x264/x265 only — NVENC reads a cap but never a floor, and
  passing it one would look applied while doing nothing. Nothing is set by default.

- **Video re-encodes can now be fine-tuned per library.** Advanced options gain a **Fine-tune the
  encoder** group with three settings: a **content tune** for animation or film grain, a **maximum
  bitrate** ceiling on top of the quality target, and **stronger adaptive quantisation** to spend
  more bits where the eye notices. Each is stored as intent rather than as a raw FFmpeg flag, so
  the encoder actually chosen for a job receives only what it understands: content tune and
  adaptive quantisation reach the software x264/x265 encoders, NVENC honours adaptive quantisation
  but has no content tune, and the bitrate cap reaches x264/x265 and NVENC. The library form says which
  encoders honour what as soon as you set one, because in Auto mode a library cannot know in
  advance which encoder it will land on. Anything a family cannot express is dropped rather than
  approximated, and a library that sets none of these builds exactly the command it always did.

- **A library can now leave chosen source codecs alone.** Each library's Advanced options list the
  codecs its media type can actually contain; pick any and files already in them are never made
  candidates, so they are never encoded and never replaced. This is for the case where a codec
  plays fine on your devices but your hardware cannot encode it — an AV1 file under an HEVC target
  would otherwise be converted, costing hours of CPU to gain little. It is separate from the
  existing automatic skips, which leave a file alone when it is already the target codec or is
  encoded efficiently enough that shrinking it is improbable; this one records that you do not want
  the work done at all, and says so as the reason. Nothing is excluded by default.

- **A library can now skip hardlinked files.** Settings for each library gain a **Skip hardlinked
  files** switch under Advanced options. A hardlink means one file on disk is reachable by more
  than one name — usually a download client still seeding the exact file Sonarr or Radarr imported.
  Both names are the same bytes, so replacing the file changes what the other one points at and can
  break a seed. While the switch is on, any file with more than one name is left out of the
  library's candidates, and so is a file whose link count cannot be read, rather than guessing. The
  count is captured by every scan and read again immediately before any replacement, so a file
  linked after it was queued is still caught. Off by default and off on upgrade, so an existing
  installation's candidates are unchanged.

## 0.2.11 — 2026-08-13

### Fixed

- **The video quality strategy now uses the full library editor width and leads with Adaptive
  per-title VMAF.** Adaptive and Fixed choices share aligned card structure at desktop widths,
  while retaining a clear stacked layout on smaller screens.
- **Frontend build dependencies no longer resolve known PostCSS and nanoid advisories.** The locked
  Vite toolchain now uses PostCSS 8.5.26 and nanoid 3.3.18; neither package is included in the final
  runtime layer, and both development and production dependency audits now report zero findings.
- **Sampled VMAF now preserves the real presentation offset produced by accurate input seeks.**
  Source and output GOPs can retain their first decoded picture at different offsets from the same
  pre-roll target; Optimisarr now keeps those offsets through cadence alignment instead of
  independently rebasing the streams and comparing unrelated frames. Full-file comparisons retain
  their container-origin normalisation. This prevents false zero-score frames and unnecessary
  quality retries while continuing to fail genuinely poor outputs closed.
- **Replacement requests are now idempotent after a concurrent caller has already completed the
  same verified job.** The API returns the existing rollback record without touching either file,
  and automatic reconciliation treats that outcome as an expected no-op instead of incorrectly
  warning that the completed job was left ready to replace.

### Changed

- **Frontend and CI dependencies now use current compatible maintenance releases.** The SignalR
  client, Playwright, Svelte tooling, Vite, Node.js types, and hardened GitHub Actions runner have
  been refreshed within their existing major versions. This requires no configuration or database
  migration.
- **New video re-encode libraries now use Adaptive per-title VMAF by default.** They start with the
  Visually lossless VMAF target, three representative scoring windows, and every-frame sampling;
  Optimisarr measures bounded scenes before the full encode and selects the smallest proved passing
  quality. Fixed library quality remains available, non-video and remux-only libraries stay on the
  fixed path, and existing persisted libraries and legacy configuration imports keep their saved
  strategy. The first-run review now reports the libraries' actual VMAF policy, and an explicitly
  applied VMAF recommendation keeps the strategy and gate in a valid matching state. The Fixed-path
  description now presents it as the direct alternative instead of contradicting the new default.

## 0.2.10 — 2026-07-29

### Fixed

- **Personal quality checks no longer run an adaptive VMAF search inside every
  anonymous video clip.** Each preset now encodes its three planned 12-second
  scenes at the concrete quality shown after reveal, even when the library uses
  Adaptive per-title VMAF for normal jobs. The completed scenes still receive
  structural verification and measure-only VMAF evidence, preserving the blind
  comparison while avoiding up to 144 redundant 40-second encode-and-score
  passes for one check.
- **Anonymous video presets now remain genuinely distinct from the library's
  current preset.** Calibration clears every preset-owned codec, container,
  HDR, video-audio, bitrate, and downmix override before resolving each
  candidate, so Scott's AAC stereo/tone-map bundle cannot leak into AV1,
  Conservative HEVC, or Compatibility H.264. Applying a revealed result uses
  that same server-owned complete bundle, including Scott's current HDR-to-SDR
  behaviour.
- **The Personal quality player now fits narrow screens without clipping.**
  Video and image stages are sized from their available width instead of a
  minimum height that could secretly make a 16:9 player wider than its card.
  The grading-bay header now keeps its identity and fullscreen control legible
  on phones, and fullscreen styling follows the named media stage rather than
  a brittle child position.

### Changed

- **Release metadata can no longer silently drift between `main` and `dev`.**
  CI now keeps the application, generated OpenAPI contract, changelog state, and
  newest release tag aligned. The release flow explicitly synchronises released
  metadata back to `dev`, restores this `Unreleased` section, and verifies the
  rebuilt `dev` image before a release is considered complete.

## 0.2.9 — 2026-07-29

### Added

- **Pull requests and roadmap work now have an explicit delivery contract.**
  Everyday changes use short-lived branches and reviewed pull requests into
  `dev`, while release pull requests alone target `main`. The roadmap records
  prioritised outcomes and evidence gates; issues retain actionable discussion,
  and pull requests retain the verified delivery slice.
- **CI now scans the repository's full history for committed secrets.** Gitleaks
  runs on pull requests, pushes to `dev` and `main`, a weekly schedule, and
  manual dispatch with read-only repository permissions.
- **Verification policy now belongs to each library.** Duration, stream-retention, size, audio
  fidelity, image-quality, metadata, and existing VMAF gates are grouped in the library editor and
  shown only when they apply to that media type. General Settings is reduced to queue/hardware and
  replacement/cleanup policy, dependent thresholds stay hidden until enabled, and narrow layouts no
  longer gain horizontal overflow from help text. A backwards-safe migration copies every former
  global value to every existing library, configuration backup/import preserves those values, and
  dispatch resolves one immutable library policy for preparation and final verification.
- **Video libraries can opt into adaptive per-title VMAF quality selection.** A clear pair of
  library-level radio paths keeps the existing fixed quality as the default or runs an experimental,
  bounded preparation search across deterministic early/middle/late scenes. Adaptive mode tests at
  most four encoder-specific values, compares the real encoded video bytes of every passing
  candidate rather than assuming a quality number is smaller, rejects non-monotonic VMAF evidence,
  and falls back to the library value when sampling is unavailable or ambiguous. It then performs
  the normal full encode and every existing verification gate. Its selected value survives
  automatic and operator retries so the one higher-quality recovery step cannot accidentally
  discard or lower the proved choice.
- **HDR-to-SDR jobs can now opt into Intel hardware tone mapping.** The existing per-library HDR
  drop-down still decides whether media is tone-mapped; a separate Settings → General → Queue
  control chooses the compatible software engine or supported QSV/VA-API VPP. Hardware mode first
  freshly confirms a non-Dolby-Vision HDR10/PQ source, then keeps decode, colour conversion, and
  encode on GPU surfaces. HLG, Dolby Vision, unknown colour metadata, preview/personal-quality
  clips, and VMAF-gated work retain their compatible frame- and colour-matched software paths.
  A recognised filter or driver failure deletes partial output and retries once through software.
  Software remains the default, NVIDIA retains software tone mapping, and every normal verification
  gate remains unchanged.

### Fixed

- **Information tooltips now stay translated and readable.** Switch help buttons
  no longer announce a hard-coded English “About” label in other languages, and
  every tooltip is programmatically associated with its button. Long translated
  help remains inside short phone and landscape viewports with a scrollable
  reading area, while the locale audit now rejects blank source or translated
  strings. Reviewed help text also distinguishes full-file VMAF cost from its
  cheaper sampling options and reflects the selectable software or supported
  hardware HDR tone-map engine.
- **VMAF now compares the same decoded picture across container timestamp origins.** Before
  cadence normalisation, each decoded input is rebased to zero; FFmpeg's `fps(start_time=0)` can no
  longer pad an MP4 candidate while leaving its Matroska reference untouched and accidentally score
  adjacent frames. This corrects false low VMAF results seen with otherwise frame-aligned QSV
  H.264/HEVC Personal quality samples and applies to Preview, adaptive sampling, and normal VMAF
  verification through their shared scorer.
- **Preview and Personal quality video clips now keep copied audio on the exact picture timeline.**
  A bounded coarse seek still avoids decoding from the beginning of a long source, followed by an
  exact output seek that trims re-encoded video and copied audio/subtitles to the same requested
  instant. Long-GOP sources therefore no longer produce multi-second A/V offsets or inflated sample
  durations. Preview and Personal quality sample placement now freshly prefers the primary video
  duration, and newly probed inventory records use that same playable timeline, so subtitles or
  ancillary streams cannot move a middle or late sample beyond picture EOF.
- **Translated setup now stays accessible inside the complete library editor.** The active locale
  updates the document language for assistive technology, media-type names are translated without
  changing the stable API values saved for each library, and compact Browse, Save, Cancel, and
  information controls expose 44 px touch targets. Browser coverage now opens the real embedded
  editor from first-run setup and verifies its localisation, mobile reflow, and control geometry.
- **Video previews now stay on the same source frame and report honest progress.** The preview API
  exposes the exact middle-sample start and duration, and the two native browser players share one
  source-relative clock for their initial position, play, pause, seek, playback rate, and drift
  correction. The players still stream the two real files independently, so native controls,
  fullscreen, and downloads remain available. FFmpeg frame counts now provide a progress fallback
  when copied-stream timestamps remain at zero, while adaptive VMAF preparation reports its bounded
  candidate, window, and measurement work instead of appearing stuck during a real encode or score.
- **Subtitles and ancillary tracks no longer create false Duration or source-corruption failures.**
  Normal, preview, and personal-quality video verification compare the measured primary-picture span
  with the corresponding source window instead of a container duration that subtitles, chapters, or
  attachments may extend. The separate source-timeline safety gate remains strict, but now requires
  primary audio to materially outlast the picture before reporting an incomplete source video.
- **Adaptive per-title quality now measures every planned VMAF window.** Removing one completed
  sample no longer prunes the shared scratch directory needed by the next early, middle, or late
  sample. Sample positions also follow the primary picture duration rather than a container timeline
  that subtitles or ancillary tracks may extend, so a middle or late seek cannot land beyond video
  EOF. Matroska's nanosecond-precision stream duration tags are parsed across multi-minute and
  multi-hour values instead of intermittently falling back to format duration. Adaptive mode now
  selects a proved per-title encoder value instead of silently falling back to the library value
  after its first measurement.
- **Intel QSV previews now compare the same source frames.** Short disposable video previews and
  personal-quality clips keep hardware encoding but use software source decoding, avoiding the
  reordered frames QSV can expose before a long-GOP input seek. The main encode pipeline retains
  hardware decoding. Preview reference pre-roll is also excluded from duration and tail decisions,
  so a copied preceding keyframe cannot make an exact 60-second candidate look truncated.
- **An explicitly requested Preview no longer waits for the library's overnight optimise window.**
  It still respects queue concurrency, free-space protection, manual pause, and active-media
  blocking; only the background-work schedule is bypassed.

### Changed

- **Global Settings now follows the same guided structure as each library.**
  Numbered, task-oriented sections give General, Connections, Notifications,
  Tools, and Backup a consistent reading order, while the first-run setup
  action now lives with backup and restore controls. Settings tabs expose
  standard keyboard navigation, mobile actions meet touch-target guidance, and
  long tool paths, statuses, and encoder names wrap inside the viewport instead
  of overflowing narrow or landscape layouts.
- **Scott's Settings now matches the current reference encoding bundle.** The preset still targets
  HEVC/MP4 at CRF 24 with AAC 96 kbps stereo, but now tone-maps HDR to SDR instead of preserving it.
  The global tone-map setting continues to choose compatible software or supported hardware.
  Verification gates, automation, and per-library same-codec size thresholds remain independent
  library policy and are not silently changed when the encoding preset is selected.
- **Library configuration now follows one consistent four-stage flow.** Film/TV, Music, Photo, and
  mixed libraries use the same numbered **Library → Optimisation → Verification gates → Automation
  & completion** sections instead of one long card with unrelated dividers. Music exposes its
  primary codec and bitrate without requiring Advanced options, completed-output routing now sits
  beside the automation choices it affects, and Advanced is limited to technical encoding and
  eligibility overrides. Save/Cancel pins only after a change and remains in the document flow on
  short landscape screens, so it no longer obscures most of the editor.
- **The roadmap now defines optional Windows and macOS compute sidecars.** The planned
  distributed-transcoding design keeps the main container in control of scheduling and all
  replacement actions, while registered workers may receive read-only media, encode and VMAF-score
  candidates, and return hash-bound results. It also records secure pairing, resumable or
  shared-storage delivery, capability-aware leases, fail-closed verification, native packaging,
  and cross-platform acceptance requirements.
- **Per-title VMAF-guided quality targeting remains an experimental validation item.** The initial
  bounded implementation is available for opt-in testing; release support still requires evidence
  across CPU, QSV, NVENC, and VA-API that its extra work produces stable, worthwhile choices.

## 0.2.8 — 2026-07-25

### Added

- **Every saved notification target now has a Test action.** Settings → Notifications can send a
  clearly labelled test through Webhook, Discord, Telegram, ntfy, or Apprise without waiting for a
  media event. Success and provider rejection are shown inline, and invalid target settings now show
  the API's specific reason instead of a generic validation message.
- **Telegram is now a first-class notification target.** Settings → Notifications accepts a bot
  token plus a numeric chat ID or public `@channelusername`, then sends replacement and failure
  alerts directly through Telegram's official Bot API. When existing artwork is available,
  Optimisarr uploads the title poster, audio cover, or image thumbnail with the caption; a missing,
  slow or oversized image falls back before upload, and an image Telegram explicitly identifies as
  invalid or unsupported falls back after rejection. Ambiguous timeouts, rate limits, and server
  errors are not retried to avoid duplicate notifications. The token stays write-only,
  targets are validated before saving, message limits are enforced, and the
  existing best-effort delivery policy keeps notification failures out of the media workflow.
- **NVIDIA contributors can now run one guided quality comparison from the `dev` container.** The
  packaged helper creates `/data/Optimisarr-NVENC-Test`, asks for exactly three short 8-bit SDR clips,
  and compares the current Efficient baseline with multipass, lookahead, spatial-AQ, and temporal-AQ
  variants for H.264 and HEVC NVENC. It leaves every source unchanged, validates and VMAF-scores each
  output, records size and sub-second speed measurements, samples both NVENC and overall GPU use,
  treats hardware-rejected optional variants as capability skips with privacy-safe diagnostics,
  removes temporary encodes by default, and writes one timestamped text report with source names and
  paths omitted. Initial GTX 1080 results found no advanced combination that consistently improved
  both quality and size, so production encoding remains unchanged and the helper is retained for
  evidence from future hardware generations.
- **NVIDIA transcodes can now decode on the GPU as well as encode there.** When Hardware decoding
  is enabled, an NVENC job uses NVDEC through FFmpeg's CUDA hardware-acceleration path and keeps
  decoded frames in GPU memory through the encode. Unsupported source codecs, profiles, or GPU
  setups automatically retry once with software decoding, and HDR-to-SDR jobs retain their existing
  software tone-map path.
- **Verified queue outputs can now be replaced as one reviewed batch.** Queue shows **Replace all**
  when one or more normal jobs are verified and ready. One confirmation snapshots the eligible jobs,
  moves every original to quarantine through the existing rollback-safe replacement path, and opens
  Quarantine once after the batch succeeds. A failed item does not stop later safe replacements; the
  Queue stays open and reports the remaining failures for review. The same operation is available as
  `POST /api/jobs/replace-ready` and skips unverified or no-longer-ready jobs.

### Fixed

- **Compatibility H.264 no longer creates poorly supported High 10 output.** Normal and preview
  eligibility now leaves video above 8-bit untouched and recommends Balanced HEVC or Efficiency AV1
  instead of preserving it as H.264 High 10 or silently reducing its bit depth. Unknown bit depth
  fails closed until the source is re-probed, effective custom H.264 targets cannot bypass the guard,
  and personal quality checks omit the incompatible H.264 candidate while keeping their remaining
  depth-preserving comparisons. The preset description and operator documentation now state the
  8-bit boundary explicitly; existing encoder and replacement-verification gates remain as defensive
  backstops.
- **Encoder effort can no longer send an incompatible preset to FFmpeg.** The per-library control
  now stores the portable choices **Fast**, **Balanced**, and **Efficient**, then resolves them only
  after Auto or an explicit mode has selected the exact encoder. x264/x265, SVT-AV1, NVIDIA NVENC,
  and Intel QSV each receive their own valid preset vocabulary; VAAPI keeps its driver default.
  Existing CPU names, NVENC `p1`–`p7`, and SVT-AV1 `0`–`13` values remain visible and retain their
  exact native behaviour until deliberately replaced; when another encoder family is selected they
  resolve to its closest safe effort. Unknown values fail before FFmpeg starts with an actionable
  **Invalid configuration** reason. Config backups, the API, all translated library controls, and
  defensive FFmpeg error interpretation use the same policy.

## 0.2.7 — 2026-07-22

### Fixed

- **Active encodes now report progress from FFmpeg's machine-readable protocol.** Video, audio,
  and image jobs no longer depend on terminal-style stderr updates that can remain buffered in a
  container and leave the progress bar at zero. The first measurable movement is persisted even
  when it is below one percent, live speed/FPS/ETA continues at FFmpeg's update cadence, timestamp
  discontinuities cannot move the bar backwards, and progress delivery failures no longer stop the
  process pipes from being consumed. Stderr is kept separately as bounded diagnostic evidence, so
  switching progress transports does not hide encode warnings or failure details.

### Changed

- **Runtime and build dependencies are current for this release.** The aligned ASP.NET Core and
  Entity Framework Core packages move from 10.0.9 to 10.0.10, while the OpenAPI and test tooling,
  Svelte, Tailwind CSS, Vite, and frontend validation packages receive their compatible minor or
  patch updates. GitHub Actions now uses the current setup actions for .NET and Node.js. These
  maintenance updates do not change Optimisarr's configuration, database schema, or safety model.

## 0.2.6 — 2026-07-22

### Added

- **The queue can now be paused manually.** The **Pause queue** control at the top right of Queue
  blocks new jobs and automatic replacements, then suspends running transcodes where the platform
  supports POSIX process signals without losing progress. Verification already underway finishes;
  unsupported or partial suspension is reported explicitly. **Resume queue** must successfully
  continue every still-running suspended process before dispatch reopens. The state persists across
  restarts without holding container shutdown on a stopped child, concurrent transitions and
  automatic replacement are serialized, and the API exposes the exact mode and process counts.
  (`POST /api/queue/pause`, `POST /api/queue/resume`.) Contributed by Scott Brant.

### Changed

- **Timed cleanup now prevents failed outputs from filling `/work`.** The existing retention
  sweep and setting now cover both quarantined originals and failed normal-job outputs. Expired
  scratch files are removed at startup or on the six-hour sweep, while the failed job, output-size
  evidence, verification report, classification, FFmpeg arguments, and process log remain available
  for diagnosis. Active, queued, verifying, ready-to-replace, completed, calibration, outside-root,
  and shared work paths are protected. Dry-run continues to protect every original but does not
  retain reproducible failed scratch indefinitely. The setting is now presented as **Cleanup
  retention**; its persisted and API names remain compatible with existing installs and backups.
  Settings now previews the exact eligible disk usage with separate failed-work and quarantine
  totals, and **Clean up now** applies the same saved policy after a permanent-deletion warning.
  A changed preview is rejected without deleting anything, so every run matches the files and
  space the operator actually confirmed.

## 0.2.5 — 2026-07-19

### Fixed

- **Ten-bit H.264 sources no longer reach an incompatible hardware encoder.** In **Auto** mode,
  an H.264 target now selects the bundled 10-bit-capable `libx264` encoder when preserving the
  source depth rules out NVENC, Intel QSV, and VA-API. A forced hardware mode fails before FFmpeg
  starts with an actionable explanation instead of reaching frame zero and reporting `Function not
  implemented`; sources above 10-bit fail closed because no supported H.264 path can preserve them.
- **Video verification now compares the same frames and identifies damaged sources honestly.**
  Sampled VMAF places the source and output on the source's measured frame cadence before trimming,
  preventing millisecond-versus-codec timebases from pairing adjacent pictures and producing false
  zero scores at movement or cuts. Tail verification now compares the output with the source video's
  actual packet endpoint and reports a source picture stream that ends early as **Source video
  timeline**, rather than blaming the encode for the container's audio-only remainder. Unmeasured
  VMAF evidence still fails closed, but no longer triggers a pointless higher-quality retry or an
  immediate automatic exclusion.
- **Personal quality-check clips with a non-zero media epoch no longer fail Duration.** The
  verifier now compares the measured picture span with the exact calibration window instead of
  mistaking an absolute end timestamp—or copied subtitle/attachment padding—for clip runtime.
  Full-file jobs retain their existing container-duration check.
- **The personal quality check is no longer part-English for translated installs.** Eleven strings
  on that screen were hardcoded in the component instead of going through the locale files,
  including the **Temporary stream verification** and **Ignore active media streams for this check**
  options and the sample-deck instruction — so every non-English user saw them in English next to
  correctly translated text. They now resolve through `i18n` and ship in all ten languages. The
  locale audit only validates the locale files, so it could not catch strings that never reached
  them.
- **The personal quality check now has one name.** The page introduced itself as "Quality lab"
  under an eyebrow reading "Personal quality check", while the control that opens it said a third
  thing. The heading, the browser tab, the library card, and its button now all say **Personal
  quality check**.
- **Track cleanup no longer points at controls it hides.** Selecting "Only remove unwanted
  audio/subtitle languages" warns that the preset does nothing until a keep-language rule is set —
  but **Keep audio languages** and **Keep subtitle languages** lived inside the collapsed Advanced
  drawer, so the warning referred to fields that were not on the page. They are now rendered
  directly beneath that warning whenever track cleanup is selected, and stay in Advanced > Video for
  the encode and remux modes that treat them as a refinement.

### Changed

- **The library configuration form is easier to scan.** Every top-level group is now named the way
  the Advanced sections already were — **Library** for the name, path, and media type, and
  **Automation** for the enabled/auto-optimise/auto-replace switches, which previously floated
  between the quality policy and Advanced with no heading of their own. Save and Cancel appeared
  twice on the same screen, in the header and again at the foot of the form; there is now one pair,
  in an action bar that stays pinned to the bottom of the viewport so Save remains reachable when
  Advanced options make the form several screens tall. The perceptual-quality control no longer
  repeats itself in a paragraph above and below the picker, the "Custom" stop on the quality slider
  no longer renders a dash where a codec would go, and the calibration card, its button, and its
  tooltip all now call the feature **Personal quality check** instead of alternating with "Blind
  quality calibration". The gap between top-level groups was three different values (16/20/24px)
  with dividers on some boundaries and not others; it is now one rhythm, matching the uniform
  spacing the Advanced sections already used. The three processing-mode cards no longer stretch to
  the height of the longest one, which had left the two shorter cards with a block of dead space.
  No rule, default, or safety gate changed.

### Fixed

- **Unrecoverable quality and size failures no longer burn repeated full encodes.** A VMAF-only
  rejection still receives one encoder-aware higher-quality retry, but a second VMAF rejection now
  auto-excludes the file. Size-saving failures—including combined size and VMAF failures—exclude
  immediately because raising quality worsens size and silently lowering the configured quality would
  violate the selected output. Other failures keep the conservative three-attempt threshold;
  cancellations and worker-restart interruptions never count. Every exclusion is reasoned, reversible,
  and leaves the original untouched.
- **Short video quality samples no longer fail duration verification because of harmless audio
  padding.** Video calibration now compares the candidate picture stream's duration with the exact
  12-second reference window instead of using a container duration extended by AAC frames or codec
  delay. Decode, timestamp, tail-integrity, audio-retention, and container checks still run against
  the complete preset output.
- **Personal quality-check preparation now shows live CPU and GPU usage.** The preparation window
  reuses the same rolling system-usage graphs as active work in the Queue hero, including the
  detected GPU engine and the honest unavailable state when the host cannot expose GPU telemetry.
- **Video quality checks no longer mistake complete preset samples for truncated output, and their
  failures remain diagnosable.** Candidate files still encode each preset's complete video,
  container, and audio contract, while the unchanged original reference again uses the exact
  video-only picture window required for duration, tail, and frame-alignment verification. Failed
  preview and personal-quality jobs retain only their small database diagnostics after scratch
  media is removed. The failure API and Queue failure view now identify comparison jobs and expose
  every failed verification gate with its measured detail; the same detail is written to container
  logs. **Clear errored** removes these retained diagnostic rows.
- **Personal quality-check preparation now moves forward steadily and can explicitly bypass active
  playback.** The displayed preparation percentage keeps the highest measured session progress, so
  FFmpeg stage changes cannot make it jump backwards. A per-check, default-off option allows only
  that disposable calibration session to start while Plex, Jellyfin, or Emby reports active
  playback; normal optimisation jobs remain paused behind the media-activity safety gate.
- **Video quality checks now test the real preset outputs and sample selection responds on the
  first click.** The video lineup is the library slider's four complete presets—Compatibility
  H.264/MP4, Balanced HEVC/MP4, Efficiency AV1/MKV, and Scott's bundle—instead of five CRF values
  encoded through one codec/container. Applying a result selects that preset and clears stale
  codec/container overrides without queueing normal work. Candidate cards no longer combine drag
  and click gestures or discard a click while another stream is seeking; the latest selection wins
  while frame alignment remains fail-closed. A temporary, opt-in-at-the-API diagnostic mode is on
  by default in the lab. Verification mode now uses one native browser video player and replaces
  that element's media resource on every selection instead of keeping several hidden players. It
  exposes the element's real `currentSrc`, native controls, and a direct link that opens that exact
  resource in a browser tab, while retaining the aligned seek before the replacement frame appears.
- **Personal quality checks are now finite, reference-led, frame-aligned, and usable for a complete
  session.** The former repeated A/B/X trial loop is replaced by one marked original reference and
  shuffled anonymous candidates. Only the candidates require classification, so each rating
  has a stable quality baseline without forcing a worst-to-best ranking. Video switching waits for
  the destination stream to seek to the same source frame before
  it becomes visible or resumes, removing the timing jump that could reveal a version, and playback
  continues across all scenes instead of stopping after the first comparison.
- **Personal quality checks now explain queue waits instead of appearing frozen at 0%.** If all
  processing slots are occupied, calibration preparation shows an indeterminate waiting state and
  says it will start automatically. Once a worker is available, the panel returns to real sample
  preparation progress; no running encode is interrupted or reordered unsafely.
- **Personal quality checks are now reachable from Music and Photo libraries.** The audio and still-image
  comparison pipelines were available, but their per-library entry point was incorrectly nested
  inside the video preset controls. Saved Music and Photo libraries now show the same **Personal
  quality check** action as Film, TV, and mixed libraries.
- **Blind video checks no longer reject healthy samples as too short.** Some long-GOP TV and film
  sources can only be stream-copied from the keyframe immediately before the requested scene. That
  harmless decode pre-roll made a 12-second original-side clip appear longer than its encoded match,
  so every quality level failed the Duration and Tail integrity gates. Optimisarr now verifies the
  requested 12-second picture window, records the hidden pre-roll, and starts original playback at
  the matching frame. Original references
  remain available until the disposable session is closed or expires instead of being removed as
  soon as verification finishes. One accessible shared timeline now controls every blind stream,
  so native container duration cannot reveal which slot carries hidden decode pre-roll. No source
  file is changed.

### Added

- **Temporary stream verification is now opt-in.** Personal video quality checks start blind by
  default; native player controls and exact-resource diagnostics appear only when explicitly enabled.
- **Revealed video quality checks now include VMAF evidence in both the lab and API.** Every preset
  is measured across all three scenes without turning VMAF into a hidden pass/fail gate or allowing
  it to override the user's blind ratings. The result shows harmonic mean, worst-scene fifth
  percentile, and lowest frame; the session API also returns the complete per-scene measurements,
  model, preprocessing, frame counts, and explicit measurement errors. A new authenticated active-
  session endpoint makes current results discoverable without knowing their session IDs.
- **Track cleanup profile.** A new rule profile that only removes audio/subtitle tracks outside
  the library's kept languages — no re-encode, no container change (an `.mkv` stays `.mkv`).
  Every kept stream is copied bit-identically; a file with nothing to remove is skipped with a
  clear reason, and the library form presents encode, remux, and track cleanup as three exclusive
  processing modes. Irrelevant encode, VMAF, audio-only, image, and eligibility controls are hidden
  in cleanup mode. Verification additionally confirms the output container and retained audio
  codecs match the source.
  Migration `AddTrackCleanupSupport`.
- **Per-library "Keep subtitle languages" removes unwanted subtitle tracks.** Mirrors the audio
  rule on every profile: comma-separated ISO 639 codes, `-map -0:s:N` exclusions, unknown-language
  tracks never removed, common spellings of the same language match each other. Only positively
  registered individual ISO 639 languages may authorise removal; malformed, unregistered,
  collective, special-purpose, and private-use identifiers fail closed and keep the track. A
  partly invalid stored rule disables the whole rule rather than silently broadening deletion.
  One deliberate
  difference from audio: subtitles are optional streams, so there is no keep-at-least-one guard —
  an all-foreign subtitle set is removed entirely. The probe now records each subtitle track's
  language (rows probed before the upgrade are queued for background re-probing), and every
  destructive dispatch requires a fresh successful source probe. The subtitle-retention gate
  expects exactly the planned removal and verifies the identities of retained known-language
  tracks, so an encode that drops or swaps the wrong stream still fails.
- **The queue shows why each job is queued.** Every job records its eligibility reason at enqueue
  time (e.g. `h264 → hevc`, `Remove 2 audio track(s) (fra, deu) not in the kept languages`) and
  the Queue page shows it on the active-job card and each row. Track-removal reasons name the
  languages being removed, not just counts.

  The Track Cleanup, subtitle-language, and queue-reason features above were contributed by
  [@smidley](https://github.com/smidley) in [PR #29](https://github.com/Jellman86/optimisarr/pull/29),
  building on their original audio-language contribution.

- **A full-page personal quality lab for video.** A saved video library can prepare short,
  disposable samples from the beginning, middle, and end of a representative file, then compare a
  marked original reference and four shuffled anonymous candidates covering the library's real
  preset slider. Candidate settings and estimated sizes remain hidden until all four are
  classified as Indistinguishable, Acceptable, or Visibly worse. One large synchronized viewer,
  scene controls, and real browser fullscreen support close inspection without a 25-trial loop. The
  result recommends the most compressed acceptable setting but never claims encodes are equivalent.
  The original is read-only, scratch clips
  are removed when the panel closes, after being abandoned for two hours, or when the app restarts;
  nothing enters the normal queue or replacement path, and the suggested preset changes the
  library only after an explicit Apply.
  Native playback fails closed when the browser cannot decode a candidate. HDR is available only
  when the library preserves HDR and the browser reports an HDR-capable display path; the user must
  also confirm that the normal viewing display is actually presenting HDR. Dolby Vision remains
  unavailable because a re-encode cannot safely retain its dynamic metadata. Content-complexity
  source guidance and metric correlation remain on the roadmap.
- **A level-matched blind audio check.** Music and mixed libraries can now calibrate their saved
  Opus, AAC, or MP3 bitrate using three repeatable 15-second excerpts and the same marked-reference,
  anonymous-candidate classification model. Optimisarr creates a lossless FLAC reference for browser
  playback, measures the full lineup with EBU R128 integrated loudness, and attenuates every version
  to the quietest measured level so volume cannot reveal the answer or introduce clipping. The result applies
  only the library's audio bitrate after an explicit confirmation; every candidate remains
  disposable and outside replacement, history, notifications, and the normal queue.
- **A zoom-synchronised blind image check.** Photo and mixed libraries can now compare a lossless
  PNG view of one still image against five hidden output-quality levels. The reference and A–E share exactly one
  viewport, so zoom and pan stay fixed when switching and spatial position cannot give the answer
  away. The PNG reference carries the source colour metadata when the configured metadata tool can
  copy it, animated images are excluded, browser loading fails closed, and Apply changes only the
  library's saved image quality without queueing work.
- **Gold-standard first-run recommendations and final review.** Setup now turns proved encoder and
  VMAF capabilities into visible, reversible encoder, hardware-decode, VMAF, and overnight-window
  recommendations instead of silently choosing for the operator. When a probed candidate exists,
  the wizard can run the established disposable original-versus-output preview without touching the
  source. The final check-answers page now covers network security, storage, libraries, encoder,
  quality, scheduling, optional connections, and replacement, with accessible Change actions that
  preserve the draft. One validated database transaction applies the reviewed settings and opted-in
  per-library recommendations, records completion, and returns a no-work-started receipt linking to
  candidate review or the dashboard; duplicate submissions return that completed state without
  changing the applied plan. Draft safety choices survive refresh in local browser storage, inline
  validation is tied to its field and focused error summary, and the new browser acceptance suite
  exercises keyboard flows, re-test announcements, final apply, dark/reduced-motion presentation,
  320px reflow, landscape, 390px mobile, and all nine locales in CI.

## 0.2.4 — 2026-07-16

### Added

- **A maintained hardware validation matrix.** CPU, NVIDIA NVENC, Intel QSV, Intel/AMD VA-API,
  hardware decode, VMAF acceleration, and live metrics now have one public evidence table that
  distinguishes implemented/unit-tested paths from real-host validation. It records known gaps and
  an exact, non-secret evidence checklist; AMD VA-API and current CUDA VMAF remain honestly pending
  instead of being implied by device detection or command coverage.
- **Resumable, safety-first first-run setup.** A genuinely new database now opens a five-step
  setup workspace for deployment/tool checks, creation and full configuration of any number of
  conservatively configured libraries,
  dry-run/concurrency choices, and a final no-work-started review. Progress is versioned and
  persisted after each completed step, duplicate submissions are idempotent, Back retains applied
  choices, and completion is possible only from the review step. Upgraded installations are marked
  complete and never forced through onboarding; the Settings header offers an explicit **Run setup
  again** action that keeps every existing library and setting. The library step reuses the complete
  per-library rules editor, rechecks every configured path before Continue, and keeps Add/Configure
  actions available until the operator is ready. Fresh installs start in dry-run,
  automatic enqueue/replacement and VMAF remain off, and the readiness ledger reports database,
  config/work/quarantine/library path access, filesystem and container-mount identities, free and
  total capacity, the configured work-space reserve, required tools, and detected hardware encoders.
  It identifies whether each library can use atomic moves to work and quarantine, states when the
  verified cross-filesystem fallback is disabled, and gives selectable, exact recovery steps for
  local, Docker Compose, Unraid, and TrueNAS deployments. **Re-test system** reruns the real probes,
  announces completion, and removes resolved guidance without pretending a container can repair its
  own host mounts or permissions. The focused
  responsive layout ships in all nine locales with text status alongside colour and keyboard focus
  moved to actionable errors. Shared form sizing and unit-bearing fields now remain inside General
  Settings cards at phone widths, with long toggle labels wrapping instead of being truncated.
- **Dedicated library configuration pages and library-owned VMAF policies.** Configure now
  opens a full-page Rules workspace instead of expanding an increasingly dense library card, while
  Candidates and Excluded remain adjacent tabs on the same canonical library URL. Each video
  library can disable its VMAF gate, select a Space-saver through Archival quality tier, or enter
  custom harmonic-mean, fifth-percentile, and catastrophic-frame floors. Clip/full-file scoring and
  the 1st–10th-frame sampling interval are also library-owned. The upgrade migration materialises
  the former global policy onto existing libraries and removes its obsolete settings; older config
  backups receive the same conversion during import. API/import validation enforces safe ranges and
  ordered floors. The responsive editor keeps primary choices visible, uses a compact borderless
  summary for effective floors, progressively discloses advanced encoding controls, warns before
  discarding changes, and exposes non-overlapping Save/Cancel actions on desktop and mobile.
- **Encoder-aware VMAF recovery and safer temporal pooling.** Hardware quality controls now receive
  conservative encoder-family calibration (QSV ICQ, NVENC CQ, VA-API QP) instead of treating their
  numeric values as interchangeable with software CRF. Verification pools harmonic mean, fifth
  percentile, and a catastrophic single-frame floor; optional fast scoring uses deterministic
  early/middle/late windows. If VMAF is the only failed gate, Optimisarr automatically retries once
  at a higher encoder-specific quality. The Queue persists and displays the requested/effective
  quality and sampling context, offers explicit same-settings and higher-quality recovery actions,
  and container shutdown now drains active jobs for up to two hours before safe cancellation.
- **Hardware-assisted and subsampled VMAF with automatic software fallback.** SDR verification now
  follows the job's selected NVIDIA/QSV/VA-API hardware path when Hardware decoding is enabled:
  NVIDIA can keep both inputs on the GPU through NVDEC, bicubic `scale_cuda`, and `libvmaf_cuda`,
  while QSV/VA-API can offload both decodes before downloading frames for CPU VMAF. CUDA is enabled
  only when the configured binary exposes the exact filter (`OPTIMISARR_FFMPEG_VMAF_CUDA` can point
  at a purpose-built binary), and every accelerated runtime failure is discarded and retried through
  the established software graph. HDR deliberately stays on the colour-accurate software path. A new
  Frame sampling control scores every 1st–10th frame (default 1/every frame) with a warning that
  skipped frames weaken the worst-frame floor. Incidental PSNR/SSIM features are no longer computed
  during the VMAF gate, avoiding work that does not affect replacement safety.
- **Optional sampled VMAF (faster quality gate on modest hardware).** A per-library control under
  the quality policy measures VMAF across three 40-second windows near the beginning, middle and end
  instead of the whole runtime, which cuts VMAF time dramatically on low-power hosts (e.g. an Intel
  N100) where full-file scoring is impractical. Both the output and original are sought to each
  matching window, and progress is reported across all three samples. The other
  gates (decode health, duration, structure, size) still check the whole output. Off by default, and
  skipped for short files where full scoring is comparable. VMAF's scoring acceleration remains NVIDIA-only;
  Intel/AMD hardware can offload decode but not the metric itself.
- **Per-library "Keep audio languages" removes unwanted audio tracks.** A library can list the
  ISO 639 codes to keep (e.g. `eng, jpn`); when a video is optimised or remuxed, audio tracks in
  any other language are dropped from the output via explicit `-map -0:a:N` exclusions. The
  behaviour is conservative by design: unknown, malformed, uncoded, and private-use language tags
  are never removed, and when no track matches a kept language nothing is removed. The complete
  ISO 639-1/-2 aliases match each other (`de`/`deu`/`ger`). Verification requires exactly the
  planned nonzero retention and judges channel/sample-rate fidelity against the kept tracks. The
  upgrade queues existing videos with audio for background re-probing, and every destructive job
  obtains a fresh successful source probe before FFmpeg,
  so already-clean remuxes become eligible for fast stream-copy cleanup. The accessible library
  control validates and normalises input before save in every locale, and config backup/restore
  uses the same validator. Migration `AddKeepAudioLanguages`. Contributed by
  [@smidley](https://github.com/smidley) in [PR #28](https://github.com/Jellman86/optimisarr/pull/28).

### Fixed

- **Queue capacity now follows the real work filesystem.** Free-space checks select the deepest
  mounted filesystem containing the configured work path, so a bind-mounted `/work` no longer
  reports the container overlay's much smaller capacity or pauses a healthy queue prematurely.
- **Abandoned work output is reclaimed safely.** Clearing, deleting, or retrying a failed job now
  removes its owned scratch output before dropping the database reference and retains the job if
  cleanup cannot be completed. Startup also removes output left by cancelled jobs and numeric,
  unreferenced work directories older than seven days, while retaining recent or referenced data.
- **Credential-bearing integration URLs are excluded from normal logs.** Default logging now keeps
  `System.Net.Http.HttpClient` request messages at Warning or above, preventing Discord webhook URLs
  and similar outbound credentials from appearing in ordinary Information-level container logs.
- **First-run review copy uses locale-aware singular and plural forms.** The setup summary now reads
  naturally for one or many concurrent jobs in every supported language.

## 0.2.3 — 2026-07-14

### Added

- **Live verification progress in the queue.** The perceptual-quality (VMAF) pass is the long part
  of verification, so it now reports real 0–100% progress on the same job-progress and live-update
  channel the transcode uses (ffmpeg `-stats` parsed against the source runtime). The Queue hero and
  job rows show a determinate bar and percentage during verification and name the stage explicitly
  ("Scoring perceptual quality (VMAF)…"), so a job scoring for several minutes reads as active work
  rather than a stall. The hero also shows a live CPU-usage graph during verification — VMAF is
  CPU-only, so it surfaces just the CPU load (no GPU), making the heavy load visible at a glance.
- **Internationalisation (i18n) foundation.** The web UI now resolves user-facing text through a
  typed locale system (`web/src/lib/i18n/`): English is the source of truth, and every other locale
  is typed against it, so a missing or misspelled key fails `npm run check` — making translation
  completeness a compile-time CI gate rather than something that can silently rot. A lightweight
  runes store exposes the active locale's messages and a `t()` interpolation helper, the choice is
  persisted (and falls back to the browser language, then English), and a language selector lives in
  the sidebar. German ships as the first translated locale. **Every page is migrated** — the app
  shell and navigation, plus Dashboard, Schedule, Quarantine, Inventory, Queue, Settings, and
  Libraries — each with complete German (including confirm dialogs, InfoTip help text, preset
  summaries, and count-aware/pluralised strings). Shared components and the complete YA-WAMF
  language set now use the same contract.
- **Backend-originated messages now participate in i18n.** User-facing JSON errors expose stable
  machine codes while retaining English fallback text for older clients. The typed web client
  translates settings/query validation and filesystem, library, media, queue, exclusion,
  replacement, and integration failures. Queue rows and grouped failure diagnostics use persisted
  failure categories for localized summaries; raw process errors remain available as collapsed,
  explicitly labelled technical detail.
- **Spanish translation.** Spanish joins English and German as a complete selectable locale across
  all 832 message leaves, with YA-WAMF's existing Spanish vocabulary used for shared product terms.
  The frontend completeness check now also compares interpolation placeholders in every locale, so
  a translation that drops or changes runtime tokens such as `{count}`, `{path}`, or `{error}` fails
  `npm run check`.
- **French translation.** French is now selectable and complete across the same 832-message
  contract, including backend error summaries, validation feedback, operational panels, and
  accessibility labels.
- **Italian translation.** Italian is now selectable and complete across the full typed message
  contract, including media terminology, safety guidance, validation, and diagnostics.
- **Japanese, Portuguese, Russian, and Simplified Chinese translations.** The final four YA-WAMF
  languages are selectable and complete across all 832 message leaves. Ambiguous software terms
  such as media library, processing queue, job, container, candidate, and space saving receive
  context-specific translations rather than literal dictionary meanings. The placeholder audit now
  checks all eight non-English translations, completing parity across `en`, `de`, `es`, `fr`, `it`,
  `ja`, `pt`, `ru`, and `zh` without adding any language to the initial application chunk.
- **Shared-component i18n migration started.** Folder selection, detail-sheet controls, and the
  original/encoded media comparison now use the typed locale contract, including accessible labels,
  loading/empty guidance, playback controls, downloads, and browser compatibility guidance.
  Candidate tables, grouped failure diagnostics/log controls, and the tools/hardware capability
  panel now use the same contract for filters, paging, status, empty states, and accessible actions.
  The preview-transcode comparison completes the shared-component pass: progress/failure states,
  safety guidance, minimised controls, original/encoded labels, sample explanation, technical stats,
  and verification summary all switch live with the selected locale.

- **Unraid Community Applications template.** Added `unraid/optimisarr.xml` (Docker template with
  config/media/work/quarantine volume mappings, the `8787` web port, optional
  `OPTIMISARR_ADMIN_TOKEN`, PUID/PGID/UMASK, and an optional `/dev/dri` device for Intel/AMD
  hardware transcoding), a repository-root `ca_profile.xml` (the profile Community Applications
  requires for a repository submission), and [`docs/setup/unraid.md`](docs/setup/unraid.md) covering
  volume layout, atomic-move guidance for `/trash`, and CPU/Intel/AMD/NVIDIA transcoding on Unraid.

### Fixed

- **Sampled VMAF no longer mistakes seek/decode startup frames for catastrophic quality loss.**
  Each early/middle/late window now seeks both independently encoded inputs five seconds early and
  trims identical decoded pre-roll before resetting timestamps and scoring the requested interval.
  When a hardware-decoded measurement falls below any configured VMAF floor, Optimisarr confirms
  that window through the authoritative software path before rejecting the output or spending time
  on a higher-quality re-encode.
- **Replacement and rollback are crash-safe end to end.** Optimisarr now commits a `Pending`
  rollback record before moving the original, then finalizes it only after the verified output is
  in place. Startup reconciles interrupted records idempotently: it restores a quarantined original
  when the verified output remains in `/work`, or completes the database transition when both file
  moves had already finished. Rollback stages the current optimised file and restores it if moving
  the quarantined original fails, so a failed rollback never leaves the library path empty.
  Quarantine folders also include the job id, preventing concurrent same-named replacements from
  colliding within the same millisecond.
- **Clip-VMAF configuration and translations are complete.** Config export/import now preserves
  the clip-scoring preference. All VMAF settings and presets are translated across the eight
  non-English locales, stale claims that VMAF is enabled by default are corrected, and the locale
  audit now rejects long English prose copied unchanged into a translation.
- **Admin tokens no longer leak through ordinary API query strings.** The `access_token` query
  fallback is limited to SignalR hub paths, where WebSocket clients require it; REST API calls must
  use the bearer header so reverse-proxy logs and browser history do not capture the token. A
  successful bearer request establishes a derived HttpOnly, same-site cookie for native browser
  media elements, keeping authenticated previews working without exposing the configured secret.
- **A retried job no longer keeps a stale failure category.** Starting a new attempt now clears the
  previous attempt's error message and failure classification, so a job that failed once (e.g. a
  verification-gate rejection) and then succeeded on retry is reported as the success it is, instead
  of lingering in the "why jobs fail" diagnostics as a verification failure.
- **The language selector can open in either direction.** Its accessible custom menu measures the
  available viewport space and opens upward near the bottom of the sidebar, while retaining a
  downward menu where there is room. It supports outside-click/Escape dismissal and arrow-key,
  Home, and End navigation. Shared toggle checkboxes now also expose their visible labels to
  assistive technology.
- **VMAF is an opt-in perceptual-quality gate, chosen with a quality slider.** It is off by default
  because it fully decodes both files and scores every frame, which roughly doubles verification
  time and can dominate a run on modest hardware. Each library's policy selector turns it on and
  prefills all floors from five tiers — Space-saver (80/60/30), Balanced (85/70/40), High
  (90/75/45), Visually lossless (93/80/50), and Archival (96/90/70) — with "Off" as the default;
  existing installations retain their effective choice. While it is off the structural, duration and
  size gates plus quarantine rollback still guard every replacement. Remux, audio, and image work
  skip VMAF because it is either redundant or inapplicable, and the final-container smoke test still
  performs a real synthetic `libvmaf` comparison rather than trusting the filter list. Model choice
  and stream preparation are automatic: HDTV/4K selection, reference-resolution bicubic scaling,
  timestamp/timebase and colour-range alignment, and like-for-like HDR-to-SDR reference tone-mapping
  require no libvmaf expertise; reports record the selected policy.
- **Still-image conversion now fails closed around structural loss.** Animated GIF/WebP inputs
  require a proven single frame, TIFF is left untouched while multi-page status cannot be proved,
  and the JPEG target rejects alpha or high-bit-depth inputs. Lossless-to-lossy conversion now
  requires the existing explicit lossy-image opt-in, while PNG/BMP/GIF to WebP uses the encoder's
  genuinely lossless mode. Pixel format and raw bit depth are persisted via a schema migration so
  rescans and queue dispatch make the same decision. AVIF has been withdrawn as an output choice
  because the shipped Jellyfin FFmpeg contains no AVIF encoder (`libaom-av1`); existing AVIF library
  overrides migrate to the proven WebP target, and API/UI choices expose only JPEG and WebP.
- **Music conversion now treats artwork, tags, and lyrics as replacement-critical data.** AAC in
  M4A is the compatibility-first default for art-free music and can retain timed-text lyrics. The
  shipped Jellyfin FFmpeg silently drops inherited M4A cover streams, while Opus needs a picture-
  comment translation it cannot safely perform, so both targets reject attached-art candidates
  before queueing with guidance to choose MP3. MP3/Opus likewise reject timed-lyrics streams they
  cannot contain. Verification now compares
  source/output format tags and embedded-picture counts, and probing persists artwork counts for
  deterministic candidate decisions. Mapped MP3 covers are normalised to broadly supported JPEG
  APIC artwork and explicitly marked `attached_pic`; the final-container smoke test proves this
  against the exact FFmpeg build that performs production transcodes. The UI explains the default
  consistently in every language.
- **Audio bitrate policy is now channel-aware.** The configured value is a stereo baseline;
  retained 5.1/7.1 layouts automatically receive the same budget for each channel pair, while an
  explicit stereo downmix keeps the configured bitrate. Candidate size-saving decisions use that
  effective bitrate too, preventing a lossy surround source from being queued when it cannot save
  space. MP3 rejects more than two retained channels and AAC/Opus reject layouts above their
  supported eight-channel ceiling before FFmpeg runs. Channel counts are persisted by migration.
- **Container CI now exercises the actual media pipelines.** The final image creates and converts
  real synthetic H.264/AAC video, FLAC music with tags and attached JPEG artwork, and opaque/alpha
  PNG fixtures across the production JPEG and WebP targets.
  It runs the production stream-map/codec argument shapes with the shipped Jellyfin FFmpeg, fully
  decodes the video, probes codec/art/tag retention, and byte-compares decoded RGBA frame hashes for
  lossless WebP, and probes and decodes every selectable still format. This complements pure
  command-builder tests with real encoder/muxer coverage.
- **Image verification is now default-on and uses a current SSIM graph.** New installations require
  0.95 SSIM plus EXIF/ICC retention before replacing a still; saved opt-outs remain unchanged. Both
  inputs are independently aligned to explicit reference dimensions, timestamps, full colour range,
  and planar RGB/RGBA without deprecated `scale2ref`, so alpha participates when applicable. ExifTool
  copies source EXIF/ICC before verification while excluding orientation, previews, and stale raster
  dimensions that would misdescribe the encoded pixels. WebP now also rejects high-bit-depth sources
  because its wired encoder path is eight-bit.
- **CRF direction guidance and VMAF availability.** The library video-quality slider now correctly
  labels low CRF values as sharper and high CRF values as smaller. The container no longer assumes
  Jellyfin FFmpeg provides `libvmaf`: it keeps that binary for hardware-aware transcoding and adds a
  digest-pinned, multi-architecture static FFmpeg for perceptual measurements. The image build and
  container smoke test assert the exact `libvmaf` filter (without mistaking `vmafmotion` for it), and
  Settings → Tools reports the measurement binary as an optional capability without making core
  readiness depend on an opt-in quality gate.
- **A/V sync verification no longer false-fails sources with an inherent audio-start offset.** The
  gate previously checked the *output's* absolute video-vs-audio start divergence (>0.5 s = fail),
  so a source that legitimately carries a baked-in audio delay — e.g. a Bluray rip whose AC3 track
  starts ~1 s after video — failed verification on every episode even though the transcode preserved
  the timing exactly, blocking optimisation of whole seasons (observed live on a Stargate SG-1 S2
  release). The check is now **relative**: when the original's stream start times are known it
  compares the *change* the transcode made to the A/V offset and fails only when that change exceeds
  the 0.5 s tolerance — so a faithfully-preserved offset passes, while a transcode that shifts sync
  (or drops an inherent delay) still fails. Falls back to the previous absolute check when the
  original's start times can't be read. `VerificationInput` gains `OriginalVideoStartSeconds` /
  `OriginalAudioStartSeconds`, populated from the original probe.
- **Preview VMAF now compares the same source window frame-for-frame.** The encoded preview used an
  accurate decode seek, while its stream-copied reference could retain frames from the preceding
  keyframe; libvmaf then compared different moments and reported near-zero, CRF-insensitive scores.
  Preview measurement now seeks and decodes the full original as libvmaf's reference input, while
  `shortest` bounds it to the encoded sample. Final-container CI starts deliberately between
  keyframes and requires the resulting ordinary CRF encode to score at least 90.
- **Video timing now follows probe evidence instead of forcing MP4 to CFR.** The earlier blanket
  `-fps_mode cfr` response to live job 3334 could duplicate/drop frames and alter motion cadence.
  Probing now compares nominal and average frame rate (with a rounding tolerance) and persists a
  nullable VFR decision. Positively identified VFR re-encodes use `-fps_mode vfr` plus the demuxer
  encoder timebase in every container; CFR and unknown sources receive no frame-rate override, and
  remuxes are never re-timed. Timestamp-integrity, tail, duration, and relative A/V-sync verification
  remain the fail-closed backstops. Migration `TrackVariableFrameRate`.
- **Video verification now checks the encoded signal structure.** Replacement requires the resolved
  target codec (or unchanged codec/profile for a remux), exact source resolution, no reduction in
  pixel bit depth or chroma sampling, and a reported profile consistent with high-bit-depth output.
  These checks catch silent 10→8-bit, 4:4:4→4:2:0, resize, wrong-codec, and missing-profile outcomes
  that a clean decode or good VMAF score cannot prove. ffprobe profiles are persisted via
  `TrackVideoProfile`, unit tests cover each failure class, and container CI probes the real HEVC
  output's dimensions, format, and profile.
- **Compatibility video profiles now include compatible audio by default.** Balanced HEVC/MP4 and
  Compatibility H.264/MP4 re-encode audio to channel-aware AAC at a 160 kbps stereo baseline, so
  “plays everywhere” describes the whole file rather than only its video stream. Surround layout is
  retained with scaled bitrate; there is no implicit downmix. Advanced now distinguishes “Profile
  default” from an explicit “Copy” override, which remains available for operators who require
  bit-exact source audio. AV1/MKV and remux profiles continue to copy by default.
- **Every production media pass now uses one configured toolchain.** Probing, timestamp inspection,
  decode verification, hardware detection, and transcoding share the configured Jellyfin
  FFmpeg/ffprobe pair instead of mixing it with Debian's PATH binaries. Custom installations can
  set `OPTIMISARR_FFPROBE`; otherwise an absolute `OPTIMISARR_FFMPEG` path automatically resolves
  its sibling probe. The final-container smoke suite exercises that exact configured pair.

## 0.2.2 — 2026-07-05

### Safety — edge-case hardening

- **Dolby Vision sources are now left untouched by default.** DV carries a dynamic-metadata RPU that
  cannot survive a re-encode; without it the file degrades to HDR10/SDR, and a Profile 5 source (no
  HDR10 base layer) comes out green/pink. With the perceptual (VMAF) gate off by default there was no
  backstop, so a DV source could be transcoded to a colour-shifted output and still pass verification,
  replacing the original. The probe now detects Dolby Vision distinctly (DOVI side-data or a
  `dvhe`/`dvh1`/`dav1` codec tag), and the candidate evaluator skips DV sources regardless of the HDR
  setting unless a per-library **Optimise Dolby Vision** opt-in is enabled (off by default; settable
  in the library form and preserved across config backup/restore). Migration `AddDolbyVisionHandling`.

- **MP4 falls back to MKV when the audio can't be muxed.** Copying a Blu-ray audio format MP4 has no
  tag for (Dolby TrueHD, Blu-ray/DVD LPCM) into an MP4 target aborts the encode. The resolver now
  falls back to MKV in that case — the same proven pattern as image-based subtitles — but only when the
  audio is being copied; a library that re-encodes audio to a compatible codec keeps its MP4 target.

- **Timestamp and hardware-stream robustness.** Every video job now regenerates presentation
  timestamps (`-fflags +genpts`) so a source with missing or non-monotonic DTS muxes cleanly instead
  of warning or aborting (a no-op when timestamps are valid). And a hardware encode (QSV/VAAPI/NVENC)
  now drops data streams (camera timecode, GoPro GPMF) even for a Matroska output — previously dropped
  only for MP4 — since a hardware encoder can abort on one whatever the container.

### UI

- **The compare preview starts at the middle of the file.** In the Quarantine compare-to-approve
  panel (and the Settings preview it shares), both the original and encoded video previews now seek to
  their midpoint once metadata loads, so the operator lands on a representative frame instead of the
  black leader at the start.

- **A "Play both" button starts the two compare viewers together.** In the same compare panel
  (Quarantine and the shared Settings preview), one control now plays or pauses the original and
  encoded viewers at once, so they can be compared in motion without juggling two sets of controls.
  The toggle reflects the real element state, so using a viewer's own controls keeps the label honest.

### Build

- **Pinned `Microsoft.OpenApi` to 2.9.0 to clear a security advisory.** The 2.0.0 pulled in
  transitively by `Microsoft.AspNetCore.OpenApi` is flagged by NuGet audit (GHSA-v5pm-xwqc-g5wc,
  `NU1903`: a circular schema reference can trigger a stack overflow), which the CI backend build
  promotes to an error via `-warnaserror` — failing the build on a clean restore. Added a direct
  reference at 2.9.0 (latest on the patched 2.x line; the fix first shipped in 2.7.5).

## 0.2.1 — 2026-06-28

### Security

- **Admin-token auth is now covered by end-to-end tests.** A real HTTP host (with the token configured)
  asserts that every destructive or secret-bearing endpoint — settings read/save/export/import, library
  create/delete/enqueue, job clear/cancel/retry/remove/replace, replacement rollback/approve, and the
  diagnostics bundle — is rejected with `401` when the token is missing or wrong, that `/api/health`,
  `/api/ready`, and `/api/auth/status` stay open, and that a valid token passes. The auth enforcement is
  now proven at the pipeline level, not just in the matcher unit tests.

### API contract

- **The generated OpenAPI document is now self-describing.** A titled, versioned, described info
  block; every operation is grouped under an area tag (`System`, `Settings`, `Libraries`, `Inventory`,
  `Queue`, `Replacements`, `Integrations`, `Realtime`) so API browsers and client generators render a
  navigable contract; and every admin-token-protected operation now documents its `401` response while
  the open endpoints (`/api/health`, `/api/ready`, `/api/auth/status`) correctly do not. Generated by a
  single document transformer; `docs/openapi.json` regenerated.

### Pipeline robustness

- **A queued job is re-checked for eligibility just before it transcodes.** A job can sit in a long
  backlog while the library's rules tighten (e.g. the already-efficient-source floor is added) or the
  file gains an optimised sibling — previously such a job still ran and was only caught by the
  size-saving gate after wasting an encode. The dispatcher now re-evaluates the file against the
  current rules first (the shared `CandidateService` logic: rule decision, optimised-sibling skip, and
  explicit exclusions — but not the job-history overlay, so a retry still runs) and, when the file is
  no longer a candidate, marks the job `Cancelled` with the reason ("Skipped before encoding: …")
  instead of transcoding. Previews always run. This closes the gap that let pre-floor Breaking Bad
  episodes re-encode to a larger file and fail.

- **Rollback now fails safely when the quarantined original is gone.** A regression test proves that
  if the quarantined original has been purged or lost, a rollback returns a clear failure and leaves
  the in-place optimised file untouched (instead of deleting it and losing both copies) — completing
  the pipeline robustness pass, whose FFmpeg stream/container permutations, replacement state
  transitions, and candidate decisions are now all covered by adversarial tests.

### UI

- **The candidate table now pages a large library one screen at a time.** The shared candidate table
  (the fleet-wide Candidates page and the per-library Candidates tab) renders 100 rows per page with a
  range readout and prev/next controls, and resets to page one when the all/eligible/skipped filter
  changes — the same client-side paging the Queue table uses, so a library with thousands of probed
  files stays responsive instead of rendering every row.

- **Detail-sheet layout polish.** In the Queue detail sheet the box art now sits to the right of the
  technical detail and verification report (a clean left-info / right-art body) instead of being wedged
  above the progress bar. In the Inventory detail sheet the faded poster backdrop now spans the whole
  sheet — `BottomSheet` gained an optional ambient `backdrop` layer rendered behind the header and the
  full content, clipped to the panel — instead of being trapped inside the scrolling details panel.
  The backdrop is tuned to the Queue hero's intensity (a directional fade that keeps the labels
  readable on the left while the poster shows through on the right) so it is actually visible rather
  than washed out.

### Diagnostics & observability

- **The media/inventory API now exposes the optimisation marker.** `GET /api/media` and `/api/inventory`
  rows carry `optimisedMarker` — the Optimisarr version stamped into a file when Optimisarr produced it,
  or null for a source. This lets a client tell an optimised output apart from an original (and which
  version made it) without inspecting the file, closing a gap that previously required filesystem access
  to diagnose a replacement collision.

### UI

- **Inventory shows the filename, with the full path in the detail sheet.** The Inventory list now
  shows each file's name instead of its full library path (the path is still the hover title); opening
  a row shows the filename and the full relative path in the detail header, over a faded, blurred
  poster backdrop (like the Queue hero) that stays silent when no artwork resolves.
- **The Queue detail sheet shows larger box art.** Clicking a queue row now shows a larger poster of
  the title beside the job's progress and details, as a recognition aid.
- **The sidebar shows the running version alongside the build's git hash** (e.g. `v0.2.0 · a7283c3`).
  The version comes from `/api/health` — the same assembly version stamped into the `optimisarr=<version>`
  marker on optimised files — so what the UI reports always matches what the backend writes. It falls
  back to just the hash if the version can't be read.

## 0.2.0 — 2026-06-27

### Eligibility

- **A per-library "Skip already-efficient sources" toggle.** The efficiency floor that skips sources
  already too compressed to shrink is on by default per the library's preset, and can now be turned
  off per library (Libraries → video settings) to send every eligible file to the encoder anyway — the
  size-saving gate still protects the original. Settings backups carry the toggle. Migration
  `AddLibrarySkipEfficientSources` (existing libraries keep the floor on).

### Maintainability

- **`Program.cs` is now a composition root, not a 2,000-line endpoint file.** All 72 endpoints live in
  nine focused `Endpoints/*.cs` extension methods (settings, integration, exclusion, health, system,
  library, stats, replacement, and media/queue), mapped from a `Program.cs` trimmed from 1,960 to 418
  lines that now holds only service registration, startup, middleware, and the endpoint-group calls.
  The few endpoints that need startup locals (the admin token, the config directory) take them as
  method parameters, and the range-aware file server is a shared `FileServing` helper. A pure move —
  no route, name, or behaviour change — verified by the byte-identical generated OpenAPI document and
  the full test suite.

### Scalability

- **The Queue table renders one page at a time.** A large queue (thousands of jobs) previously
  rendered every row into the DOM at once. The table now pages 100 rows at a time with prev/next
  controls and a "showing X–Y of Z" line; the filter chips still count the whole set, and the
  live current-work hero is unaffected.

- **The Inventory page paginates on the server instead of downloading the whole library.** A new
  `GET /api/inventory` returns one page of files already paired with their rule verdict, plus the
  filtered total and the per-filter tallies (all/eligible/skipped/unprobed). The Inventory page now
  fetches a single page (50 rows) and drives its filter chips, counts, and pager from the server, so a
  library with thousands of files renders a page at a time rather than loading every row and every
  candidate into the browser. The rule evaluation stays pure logic over the probed inventory, so it is
  cheap even for a large library.

- **The inventory list paginates and filters in the database.** `GET /api/media` now accepts
  `status`, `search` (a case-insensitive path substring), and `page`/`pageSize`; the body stays a
  media array (existing callers are unaffected) and the pre-paging total is returned in the
  `X-Total-Count` header. Filtering, counting, ordering, and paging all run in SQL, and a new
  `(LibraryId, RelativePath)` index lets a large library page without a table sort — so Inventory stays
  responsive with tens of thousands of files. Migration `AddMediaFileLibraryPathIndex`.

### Security

- **Optional built-in admin token.** Set `OPTIMISARR_ADMIN_TOKEN` to require a bearer token for
  protected API calls and the SignalR jobs hub. The SPA shell stays loadable so it can show a token
  prompt; `/api/health`, `/api/ready`, and `/api/auth/status` remain open for health checks and
  discovery. Browser media previews append the token as `access_token` because native media requests
  cannot send custom authorization headers. Reverse-proxy authentication remains the recommended
  boundary for internet-exposed instances.

### API contract

- **The OpenAPI document is now generated and checked in CI.** `docs/openapi.json` is generated from
  the running API, and CI fails if the checked-in contract drifts. The documentation checker also
  verifies every method/path listed in `docs/api.md` exists in the generated spec, so the human API
  reference can no longer silently document missing endpoints.

### Test coverage

- **Pipeline robustness coverage now includes more MP4-family edge cases.** FFmpeg command tests cover
  `.mp4`, `.m4v`, and `.mov` subtitle conversion plus attachment/data stream exclusion, and `.m4a`/
  `.m4b` metadata handling for audio outputs. Transcode-spec tests also confirm image-based subtitles
  fall back from every MP4-family video container to MKV while MKV targets stay unchanged.
- **Replacement now has coverage for a vanished original.** When the original is deleted or renamed
  between verification and replacement (e.g. a Sonarr/Radarr upgrade), replacement fails permanently
  without creating anything, retains the verified output, records nothing, and saves no lifetime
  bytes — so the reconcile sweep fails the job once instead of retrying it forever. This closes the
  one untested branch in the destructive replacement path.

### Diagnostics & observability

- **Admin diagnostics snapshot at `GET /api/diagnostics`.** One authenticated call returns the version,
  environment (OS, framework, config path and writability), global settings, tool (FFmpeg/ffprobe) and
  hardware-encoder capability, per-library summaries (with file counts), integration summaries,
  dashboard stats, the failure summary, and the most recent captured ffmpeg logs — enough to file a
  support issue from API evidence alone. It is assembled only from non-secret data: provider tokens,
  API keys, and webhook URLs (which can embed a secret) are never included, enforced by a single pure
  redaction step and verified against real data. The endpoint is under `/api`, so the admin token
  protects it when one is set.

- **The job and failure queries take filters and paging.** `GET /api/jobs` now accepts `libraryId`,
  `category` (a failure category), and `since`/`until` (bounding a job's finished/enqueued time), plus
  `page` and `pageSize`; the body stays a `JobDto` array and the pre-paging total is returned in the
  `X-Total-Count` header, so existing callers are unaffected. `GET /api/jobs/failures` accepts a
  `libraryId` to scope the summary to one library. SQL-translatable filters run in the database; the
  date filter and ordering run in memory (SQLite can't order or compare a `DateTimeOffset`).

- **The Queue page has a Failures tab.** Rather than a new sidebar entry, failed jobs are grouped by
  reason on a tab beside the live queue, so job views stay in one place and the sidebar stays lean.
  Each group shows its plain-language reason, a count, and recent jobs; "View log" expands the
  captured ffmpeg log inline. Reads the diagnostics endpoints below, so "why did it fail?" is
  answerable in the UI without container access.

- **Failed transcodes are now answerable from the API.** `GET /api/jobs` accepts a `status` filter
  (e.g. `?status=Failed`) so callers no longer fetch every job and filter client-side, and a new
  `GET /api/jobs/failures` groups failed jobs by a classified reason — size-saving gate, container
  incompatibility, image-based subtitles, replacement collision, source/output missing, verification,
  or other — with a count and recent samples (job id, path, error) per group, largest first. The
  classification is a pure, shared `FailureClassifier`, so the same buckets drive the API and, in
  future, the UI. This makes "why are jobs failing?" answerable without reading container logs.

- **A failed transcode now keeps its ffmpeg log, served at `GET /api/jobs/{id}/log`.** When ffmpeg
  exits non-zero, its substantive stderr — stream mapping, warnings, and the error that ended the run
  — is captured (the thousands of progress frames are filtered out, and a very long log keeps its head
  and tail with the middle elided) and stored on the job. The endpoint returns it as plain text, or
  404 when a job has none. The rich "Could not find tag for codec none…" detail that previously lived
  only in container logs is now one request away.

- **A job's failure category is stored when it fails, not re-derived on every read.** The classified
  reason is written to a new `FailureCategory` column the moment a job fails, so the failure summary
  groups in the database and the class stays stable even if the message is later edited (older rows
  fall back to classifying the message). The category is also surfaced per job on `GET /api/jobs`, so
  the queue can label a failure by its kind. Migration `AddJobFailureCategory`.

### Eligibility

- **Sources already too efficiently encoded to shrink are skipped before transcoding.** A video whose
  bitrate is already very low for its resolution (e.g. a ~1.6 Mbps 1080p h264 episode) cannot be made
  meaningfully smaller by re-encoding, so it used to transcode and then fail the size-saving
  verification gate — burning GPU/CPU time for nothing. Profiles now carry an efficiency floor
  (bits per pixel-second, so it holds across resolutions and frame rates) and skip such a source up
  front with the reason "Already efficiently encoded (~X.X Mbps at 1080p) — re-encoding is unlikely to
  save space". The floor is conservative and uses the total-file bitrate (which overstates the video
  bitrate), so it only skips clear cases; the size-saving gate remains the backstop. HEVC and H.264
  profiles set a floor; AV1 sets none, as it can shrink even low-bitrate sources.

- **A file whose optimised copy already sits beside it is no longer re-transcoded.** When an
  Optimisarr-produced output (e.g. an hevc `.mp4`) remains next to its original (e.g. the h264
  `.mkv`) — left by a cleared replacement history, a move-on-complete, or a separate re-import — the
  original was still rule-eligible and would be transcoded again, only to be refused at replacement
  time because the destination is occupied. The candidate and enqueue paths now detect the marked
  sibling (same library, same path stem) and skip the original up front with the reason "An optimised
  copy already exists alongside this file", so no GPU/CPU time is spent on an encode that can never be
  applied. Only the unmarked original is held back; the optimised copy itself is unaffected.

### Replacement reliability

- **A permanently blocked auto-replace now fails the job once instead of retrying forever.** When a
  verified `ReadyToReplace` job can never be applied — the destination is already occupied by a
  different optimised file, the verified output has vanished from `/work`, or the original is gone —
  the reconcile sweep marked it with a warning and left it `ReadyToReplace`, so it was re-attempted on
  every cycle and flooded the logs. These unrecoverable outcomes are now classified as permanent and
  the job is failed once. The original is still never touched. Because the job becomes terminally
  failed, the file is also skipped by the "previously failed" overlay and counts toward auto-exclusion,
  so it is no longer re-queued and re-transcoded on each scan.

### Transcode reliability

- **MP4 outputs no longer abort on Matroska attachment or data streams.** A re-encode or remux to an
  MP4-family container (`.mp4`/`.m4v`/`.mov`) now excludes attachment (`-0:t`) and data (`-0:d`)
  streams, which MP4 cannot mux. Previously a source carrying an embedded font or cover-art
  attachment — reported by ffmpeg as `Could not find tag for codec none in stream #N` — failed the
  whole job before a frame was written. The original was always left untouched, but the file could
  never be optimised. Matroska outputs still keep these streams via the blanket stream copy.

### Preview clip mode

- **Video previews now verify the same middle sample they encode.** Long video previews still encode
  a 60-second segment from the middle of the source for fast turnaround, but verification now creates
  a temporary clipped reference from that same window before running duration, stream, size, VMAF,
  loudness, timestamp, and tail checks. The compare panel labels clipped verification as
  segment-only and keeps the saving estimate based on the sample bitrate.

### Release hardening

- **Dry-run mode is now available from Settings → General → Replacement.** Optimisarr can still scan,
  queue, transcode, verify, and preview normally, but manual replacement, auto-replace, and
  quarantine purge are blocked while dry-run mode is on. Verified outputs stop at
  `ReadyToReplace` for review, and rollback remains available for existing replacements because it
  restores protected originals.
- **Configuration import is stricter and transactional.** Backup imports now reject malformed image
  downscale modes/values and auto-enqueue windows instead of silently coercing them to defaults, and
  the whole import runs inside one database transaction so settings and definitions are applied
  together or not at all.
- **Backup restore feedback now includes Sonarr/Radarr connections.** The Settings UI reports imported
  download-manager connections and reloads that section after import instead of leaving stale data on
  screen.
- **The test suite now includes an EF migration smoke test.** It applies all migrations to an empty
  SQLite database and asserts no pending migrations remain, covering the real migration chain
  separately from `EnsureCreated`-based unit tests.
- **Release docs are safer for first-run users.** The quickstart now walks through compose selection,
  writable mounts, readiness checks, dry-run-first operation, and authenticated reverse-proxy
  exposure. Troubleshooting now covers dry-run replacement blocks, readiness failures, config import
  validation, and stale UI after image updates; the security policy spells out that the UI is an
  administrative surface and exports contain secrets.
- **Synthetic-media integration coverage has started.** A hermetic test now creates synthetic media
  files, scans them through the real inventory service, applies synthetic ffprobe JSON through the
  parser, and verifies candidate decisions through the real candidate service.
- **The roadmap now reflects existing GHCR publishing.** CI already builds the production container,
  runs the container readiness smoke test, and publishes GHCR images on non-PR branch/tag builds.
- **CI avoids duplicate Docker builds.** The Docker job now builds the production image once,
  smoke-tests that exact image, and pushes the same local tags on non-PR runs, keeping release
  hardening inside standard GitHub-hosted public-repo CI.

### Custom mode for a library's video preset

- **Setting your own codec/container is now a first-class "Custom" choice, not a warning.** The
  optimisation slider gains a **Custom** stop at the end (kept on the same control for consistency).
  Selecting it — or changing the codec/container in Advanced, which moves the slider to Custom
  automatically — is treated as a deliberate configuration: the amber "Overridden" badge and caution
  box are replaced by a calm, neutral note explaining that the slider now just sets the baseline for
  anything you leave on "Profile default." Dragging back to a preset stop clears the overrides. No
  data change — "Custom" is derived from the existing override fields, so nothing new is stored.

### Library Advanced panel spacing

- **The first section in a library's Advanced options no longer hugs the top divider.** The leading
  section (e.g. "Video" for Film/TV) had its top padding stripped, so its heading sat tight against
  the drawer border; it now gets the same breathing room as the other sections.

### Media thumbnails in the Inventory and Candidates lists

- **Every row now shows a thumbnail** (on the Inventory page and the per-library Candidates tab) so you
  can recognise an item at a glance instead of parsing a filename. The thumbnail is chosen by kind:
  - **Film/TV → poster** from a connected **Radarr/Sonarr first** (an exact, local match keyed to the
    imported file; TV rows show the series poster), falling back to a media server (Plex/Jellyfin/Emby).
  - **Music → the file's embedded cover art**, extracted with ffmpeg — no external service needed.
  - **Images → a down-scaled still** of the image itself, rendered with ffmpeg.
- All bytes are produced/proxied by the backend, so no server/API token ever reaches the browser;
  thumbnails lazy-load into a fixed box (no layout shift) and fall back silently to a plain
  placeholder. ffmpeg extraction runs with a timeout and a short negative cache so a list scroll never
  respawns it for a cover-less file. New reusable `<Thumbnail>` component and `GET
  /api/media/{id}/thumbnail` endpoint (replacing the film-only poster endpoint).
- Artwork is a **recognition aid, not decoration**: it lazy-loads into a fixed 2:3 box (no layout
  shift), degrades silently to a plain placeholder when nothing resolves, and never implies state.
  Audio/image candidates show no poster. New reusable `<Poster>` component and `GET
  /api/media/{id}/poster` endpoint; the existing Queue-hero backdrop is unchanged.

### Upgraded/renamed source files no longer leave phantom candidates and failing jobs

- **A scan now retires inventory rows whose file has vanished.** When Radarr/Sonarr upgrade a
  release and rename the file (e.g. `… WEBDL-1080p.mkv` → `… Bluray-1080p.mkv`), the new file is
  discovered but the old path used to linger forever as a phantom candidate — and any job already
  queued against it failed with a bare ffmpeg `No such file or directory`. The scan now removes a row
  whose file is genuinely gone from disk (a settled file merely skipped this pass is kept), cascading
  away its now-meaningless jobs. Rows with replacement history are never pruned, so rollback records
  survive. The reconcile stays idempotent: scanning an unchanged library removes nothing.
- **A job whose source has disappeared now fails fast with a clear reason.** Before transcoding, the
  worker checks the source still exists; if it was moved/upgraded it stops immediately with
  "Source file no longer exists … re-scan the library" instead of spinning up the hardware encoder
  only to hit a raw ffmpeg error.

### Concurrent auto-replace no longer strands a job and loses its output

- **Fixed a race where two replacements ran on the same job at once, destroying the verified
  output.** A job becomes replaceable the instant it reaches `ReadyToReplace`, and two callers
  competed for it — the worker's post-verify auto-replace and the background auto-replace reconcile
  sweep (a manual replace could join too). Because a same-container replacement puts the output back
  at the original's own path, the overlapping move sequences corrupted each other: one moved the
  output into place while the other quarantined what it found there, the final-path integrity check
  tripped, and both runs restored the original from quarantine. The safety model held — **the
  original was always preserved** — but the verified output in `/work` was deleted, leaving the job
  stuck in `ReadyToReplace` forever while the reconcile retried every few seconds. Replacement is now
  serialised per job by a process-wide claim (`ReplacementCoordinator`): the first caller wins and
  the rest back off, so only one replacement ever touches a job.
- **A `ReadyToReplace` job whose verified output has vanished from `/work` is now failed, not retried
  forever.** Such a job can never be replaced (the output is gone), so the reconcile sweep now marks
  it `Failed` with a "re-run the optimisation" message instead of looping and burying real warnings.
  The original is untouched — replacement bails before quarantining when the output is missing.
- **Quieter logs:** Entity Framework's per-query `Database.Command` logging is now at `Warning`, so a
  steady background sweep no longer floods the container log with full SQL on every cycle.

### Queue detail sheet shows the FFmpeg command

- **Clicking the job that's encoding no longer just repeats the hero panel.** The live CPU/GPU usage
  graph now appears only in the "now encoding" hero; the detail sheet instead shows the exact FFmpeg
  command for the job (and points to the hero for live usage), which is also handy for diagnosing a
  failed job.

### Exclude files from optimisation

- **You can now exclude individual files so they are never optimised again.** From a failed/stuck
  job in the Queue, hit **Exclude** — the file is added to a durable, path-keyed exclusion list and
  the failed attempt is cleared. Excluded files are skipped by scans, the candidate list, and
  auto-optimise. Each library has an **Excluded** tab listing its exclusions, where you can remove
  one to make the file eligible again. Unlike the soft "previously failed" skip (which hangs off a
  job row and disappears when the queue history is cleared), an exclusion survives clearing the
  queue, re-scanning, and re-adding the library. Your original files are never touched.
- **Files that keep failing are now excluded automatically.** After three terminal failures of a
  file's current version it is auto-excluded, so it stops burning encode time and instead surfaces
  on the Excluded tab for review (a successful encode resets the streak). The tab distinguishes
  automatic exclusions (amber, "repeated failures") from manual ones with an icon, and removing one
  resets the file's failure count so it gets a genuine fresh start.

### Decode-health no longer fails on hardware-encoder timestamp noise

- **A verified hardware-encoded output is no longer rejected for muxer DTS warnings.** The decode-
  health check decodes to the null muxer, which is stricter about timestamps than any player; a
  hardware encoder (e.g. `hevc_qsv`, NVENC) can emit equal/duplicate DTS that the muxer reports as
  "non monotonically increasing dts to muxer" — once per packet. These were being counted as decode
  errors (tens of thousands of them), failing verification on an otherwise-perfect encode. They are a
  muxing remark about the throwaway decode output, not picture corruption — genuine decode-order
  regressions are still judged by the separate timestamp-integrity gate — so they are now excluded
  from the decode-error tally. Real decode errors (corrupt frames, packet read errors) still count.

### "Scott's Settings" optimisation preset

- **A new "Scott's Settings" preset** on the library optimisation slider (Film/TV): conservative
  HEVC (H.265) in MP4 at CRF 24, HDR preserved, and audio re-encoded to AAC 96 kbps downmixed to
  stereo — a compatibility-first, space-saving bundle. It preserves HDR rather than defaulting to
  HDR-to-SDR tone mapping, avoiding the CPU-heavy software tone-map path while retaining the source
  signal. Selecting it fills the matching Advanced fields so the panel honestly shows what it does
  (the stereo downmix in particular is an explicit per-library switch). A music library set to this
  profile gets the same AAC 96 kbps stereo target.

### Re-encode oversized files already in the target codec

- **A new per-library option to re-encode large files that already match the target codec** (e.g. a
  huge HEVC remux under an HEVC preset). Off by default; when enabled, same-codec files at or above a
  configurable size (default 20 GB) become eligible so they can be shrunk, while smaller ones are
  still left untouched. The size-saving verification gate still rejects any output that doesn't get
  smaller, so the original is never lost.

### Libraries settings: cleaner, more polished form

- **Advanced options are now a distinct tinted "drawer"** — a bordered, rounded card with its own
  header band, clearly set apart from the simple controls above. Sub-section titles (Video, Audio,
  Eligibility…) are crisp uppercase labels, and the dense per-field helper text has been moved into
  hover tooltips across every section (matching the Settings page) for an easier-to-navigate form.
- **Library cards show a friendly preset name** ("Scott's Settings", "Conservative HEVC") instead of
  the raw PascalCase profile id.

### Dashboard: durable lifetime savings + live system usage

- **"Total space saved" is now a persistent lifetime total, not a figure derived from current rows.**
  Previously the headline summed the surviving `Replacement` rows, so it silently shrank whenever
  those rows went away — a quarantine purge, clearing queue/replacement history, or removing a
  library — and read as zero against a fresh database. It now accrues in durable `AppSetting`
  counters as each replacement is put in place (and is reversed when one is rolled back), so it
  survives restarts and history changes and reflects realised lifetime savings. A **Reset** control
  on the card (two-step confirm) zeroes it via `POST /api/stats/clear`; this only clears the headline
  figure and touches no files, quarantine, or rollback history.
- **The Dashboard now shows the live CPU/GPU usage graph** while a job is encoding, reusing the same
  unprivileged SignalR telemetry as the Queue view (idle hint when nothing is encoding).

### Safer replacement (hardening)

- **A cross-filesystem replacement copy is now verified by SHA-256 content, not just byte length.**
  The copy-plus-delete fallback used when an atomic rename isn't possible across mounts previously
  accepted any same-length copy; it now confirms the destination is a bit-for-bit duplicate of the
  source before the original is removed, so a truncated or corrupted copy can never stand in for it.
- **A failed replacement can no longer strand the original in quarantine.** If an output move fails
  partway and leaves a remnant at the destination — including the original's own path when the
  container is unchanged — restore now clears that disposable remnant before moving the protected
  original back, instead of skipping the restore because the path looked occupied.

## 0.1.0 — 2026-06-22

First tagged release.

### Dashboard reworked around outcomes

- **The Dashboard now leads with what Optimisarr has achieved**, replacing the stale placeholder
  pipeline card (which wrongly claimed only Discover/Probe were active). A new `GET /api/stats`
  endpoint aggregates the figures server-side:
  - **Total space saved** (headline) — realised savings across every file whose optimised version is
    in place, with original→optimised totals and the size-weighted average reduction. Rolled-back
    replacements correctly count as zero saving.
  - **Queue** (running / queued / failed), **Awaiting review** (in quarantine + reclaimable space),
    **Ready to replace**, and **Libraries** (enabled + files discovered) — each a shortcut to its
    page.
  - A **system-health** strip (service + media tools + jobs in flight).
  Aggregation is unit-tested; the page refreshes every 15s.

### Stale UI after a deploy fixed

- **`index.html` is now served with `no-cache`, and the content-hashed assets with a one-year
  immutable cache.** Previously the SPA entry point could be cached by the browser, so after pulling
  a new image users kept loading the previous deploy's asset hashes and never saw the new UI without
  a manual hard-refresh. New deploys are now picked up automatically.

### Preview can be minimised

- **The optimisation preview (Inventory → Preview) can now be minimised** to a small floating widget
  while its throwaway transcode runs, so the rest of the UI stays usable instead of being blocked by
  the full-screen panel. The widget shows live status ("Encoding 42%", "Ready", etc.); Expand
  restores the full comparison. Clicking away or pressing Escape now minimises rather than discards —
  only the explicit Close stops the preview and deletes its output.

### Quarantine: shared detail sheet + clear finished

- **The compare-to-approve review now opens in the shared bottom sheet** (with the table shrinking to
  keep rows reachable), instead of expanding a row in place — matching Inventory and the Queue.
  Clicking a "Replaced" row opens the original-vs-replacement comparison, verification report, and
  the approve / roll-back actions.
- **New "Clear finished" button** removes spent quarantine entries (rolled back + purged) from the
  list via `POST /api/replacements/clear`. These are terminal history with no rollback left, so
  clearing them only declutters — active "Replaced" entries are always kept and never touched.

### Verification page folded into the Queue

- **Removed the standalone Verification page** (and its sidebar entry). It was a filtered view of the
  same job data the Queue already shows, with the same detail sheet and gate report. The Queue gains
  **"Verified" and "Verification failed" filter chips** so you can still slice by verification
  outcome (which cuts across job status — a ready-to-replace job has passed; a job can fail a gate
  without being a hard failure). One less page to navigate for the same information.

### Cover art no longer fails the encode

- **Files with embedded cover art / poster thumbnails now optimise instead of failing.** A remux
  often carries several mjpeg/png "video" streams (attached pictures). The old `-map 0 -c:v <enc>`
  routed those tiny stills through the hardware encoder, which rejects them with `-22 (Invalid
  argument)` and aborts the whole job ("Could not open encoder before EOF" → nothing written). The
  builder now copies every stream by default and re-encodes only the primary video (`-c copy` +
  `-c:v:0`/`-filter:v:0`), so cover art, attachments and data are preserved untouched. Verified
  live against a Remux with four embedded covers.

### Queue hero & dispatch tidy-up

- The "now processing" hero shows the **file name as the title with the folder path as a small
  subtitle**, instead of the whole path as the heading.
- The steady-state "Dispatch ready · N running · work free" line is **removed** — dispatch state is
  now surfaced only when it needs attention (paused, or a backlog waiting on a closed library
  window).

### Discord notifications

- **Discord is now a first-class notification type** in Settings → Notifications, posting a native
  embed (title + description) so messages render properly. The type was supported by the backend but
  missing from the UI dropdown, so it couldn't be selected.
- **A "Webhook" target pointed at a Discord webhook URL now works automatically.** Discord rejects
  the generic `{ event, title, body }` webhook body with HTTP 400; the builder now detects a Discord
  webhook URL (discord.com / discordapp.com `/api/webhooks/`) under either the Discord or the generic
  Webhook type and sends an embed instead — so existing misconfigured targets start working without
  being recreated. Detection is pure and unit-tested.

### Auto-replace now applies retrospectively

- **Turning on a library's "Replace automatically when verified" now also applies to jobs already
  waiting in ReadyToReplace** — not just jobs that verify afterwards. Previously auto-replace was
  evaluated only inline at the moment a job finished verifying, so a job that became ready before the
  toggle was enabled (or was left ready by a transient replace failure) sat there forever needing a
  manual Replace. A periodic reconciliation pass in the dispatch loop now picks up any verified
  ReadyToReplace job whose library auto-replaces and replaces it (bounded per cycle). The original is
  still quarantined with a recorded rollback first, so the safety model is unchanged; a failure
  leaves the job ready to retry next cycle. The rule is a pure, unit-tested `AutoReplacePolicy`.

### Queue: reset button + "waiting for window" reason

- **New "Clear queue" action** resets the pending backlog in one click — removes every Queued and
  ReadyToReplace job and stops anything in flight (`POST /api/jobs/clear-pending`). Useful after a
  rules change. **No original is ever touched:** ReadyToReplace jobs hold only a verified,
  not-yet-applied output (no replacement, no rollback), so the reset discards recomputable work,
  never data; their `/work` outputs are cleaned up to reclaim space. Distinct from "Clear errored"
  and "Clear completed", which only remove terminal history.
- **The Queue now explains an idle backlog.** When dispatch is ready but nothing starts because
  every queued job's library auto-optimise window is shut, the Queue shows e.g. *"1605 job(s)
  waiting for the TV optimise window (00:00–05:00)"* instead of appearing stuck. The new
  `queue/status.waitingReason` is computed by a pure, unit-tested `QueueWaitReason`.

### Queue hero artwork backdrop

- The "now processing" hero shows a faint **backdrop image** of the title being encoded, pulled from
  the first connected media server (Plex `art`, Jellyfin/Emby backdrop) and **proxied** server-side
  so the browser never sees the token. The file path is parsed to a title/year
  (`MediaTitleParser`), the server is searched (`ArtworkSearchParser`), and the resolved URL is
  cached. Fully optional and graceful: no connected server, no match, or a music/photo job simply
  shows the plain hero. All matching/parsing logic is pure and unit-tested.
- **Fix: Plex backdrops never resolved.** Plex's plain `/search?query=` returns only search
  *providers* (no `Metadata`) on current server versions, so the lookup always came back empty. The
  service now queries `/hubs/search`, and `ArtworkSearchParser` reads results from both the
  top-level `Metadata` and the `Hub[].Metadata` shapes.

### Queue hero + Verification detail sheet

- **"Now processing" hero on the Queue page.** A card above the table shows what's being worked on
  right now — file, GPU/CPU encoder, a live progress bar with fps/speed/ETA, and the live CPU/GPU
  usage graph — with a calm idle state ("nothing processing · N queued") when the worker is between
  jobs.
- **Verification page normalised to the shared detail sheet.** Clicking a result now opens the same
  slide-up `BottomSheet` (with the table shrinking to keep rows reachable) used by Inventory and
  Queue, instead of expanding a row in place — so the gate report and per-job details are consistent
  with the rest of the app.

### Queue: separate "Clear errored" and "Clear finished"

- The single "Clear finished" button is now two: **Clear errored** (failed + cancelled jobs) and
  **Clear finished** (completed jobs), each shown only when it has something to clear and labelled
  with its count. The `/api/jobs/clear` endpoint takes an optional `scope` (`errored` / `finished` /
  all) and keeps the existing safety check, so a job still holding a live rollback is never removed.

### Scheduling rework: separate scan / auto-optimise / auto-replace

The old model welded library scanning to the once-a-night auto-enqueue window and added a separate
*global* processing window on top, which was confusing. Global settings now control **one** thing —
how often libraries are scanned — and everything about *when work happens* lives per-library:

- **Library scan = global, on an interval.** A `LibraryScanWorker` rescans every enabled library
  every *N* hours (Settings → General → **Library scan interval**, default 1h, configurable) for file
  updates and re-probes. Scanning is idempotent and probing stays continuous, so the inventory is
  always current. This is the **only** scheduling setting in global settings.
- **The global processing window is removed.** Jobs you queue manually run whenever the queue can
  start one (concurrency limit + disk/activity gates); there is no global time gate anymore.
- **Per-library "Optimise automatically" + window = when files are enqueued *and* run.** Inside a
  library's window its eligible files are auto-enqueued **and** dispatched continuously; outside the
  window that library's jobs don't start (running jobs are never interrupted). Libraries without
  auto-optimise have no window — their manually-queued jobs run any time. The window inputs are shown
  only when the toggle is on.
- **New per-library "Replace automatically when verified" toggle.** When on, a job that passes every
  verification gate is replaced without the manual "Replace" click. The original is still quarantined
  first and is fully rollback-able (kept for the quarantine-retention period), so the safety model is
  unchanged; **default off**. A failed auto-replace (e.g. an unwritable folder) leaves the job
  ReadyToReplace for a manual retry. Round-trips through config export/import.
### Image-based subtitles into MP4: auto-MKV + clearer errors

- **Sources with image-based subtitles (Blu-ray PGS / DVD VobSub) now optimise instead of
  failing.** MP4 can only carry text subtitles (mov_text), so a remux with PGS used to fail with a
  cryptic "Subtitle encoding currently only possible from text to text…". When a video job targets
  MP4 and the source has bitmap subtitles, Optimisarr now muxes to **MKV** instead, preserving the
  subtitles via a stream copy. Detection is a quick probe gated to MP4-target jobs that actually
  have subtitle tracks; the container swap is in the pure, unit-tested `TranscodeSpecResolver`, and
  `SubtitleClassifier` (also tested) decides which codecs are image-based.
- **Clearer ffmpeg failure reasons generally.** A new pure, unit-tested `FfmpegErrorInterpreter`
  translates known ffmpeg errors into actionable messages (falling back to the raw output for
  anything unrecognised), so the Queue explains *why* a job failed and what to do.

### Per-library access check + graceful replace on permission errors

- **Replace no longer 500s on a permissions problem.** A media folder the container can't write
  to made the atomic-move probe throw `UnauthorizedAccessException` (not an `IOException`, so it
  escaped the catch) and surfaced as a raw 500. The probe now treats a permission-denied write as
  "not movable", and `ReplaceAsync` does an up-front writability check that fails with a clear,
  actionable message (and leaves the original untouched) instead of a 500.
- **New per-library "Test access" check.** `GET /api/libraries/{id}/access` reports whether the
  library path exists, is readable, and is writable; the Libraries page runs it on load and shows
  a badge (`access ok` / `not writable — replace will fail` / `can't read` / `path missing`) plus
  an inline fix hint, and a per-library **Test access** button re-runs it. This surfaces a
  misconfigured mount/permission *before* a replacement fails. Verdict/message logic is a pure,
  unit-tested `LibraryAccessEvaluator`.

### Settings: full-width, simpler tabs, clearer copy

- **Fills the page.** Every Settings tab now uses the full content width with responsive multi-column
  layouts (previously all but Tools were a narrow `max-w-2xl` column leaving most of the page empty).
- **Fewer, clearer tabs (6 → 5).** "Activity" and "Connections" merged into a single **Connections**
  tab with two sections — **Media servers** (Plex/Jellyfin/Emby) and **Download managers**
  (Sonarr/Radarr) — so all server connections live in one place. Pause-while-streaming is now a
  per-server "Pause while streaming" toggle rather than a separate tab/concept.
- **Verification gates** are presented as a tidy two-column grid of self-contained gate cards, each
  with plain-language help and a note that gates fail closed.
- Consistent section intros, toggle alignment, and headings throughout; the General "Save settings"
  button now notes that connections/notifications save on their own.
- **Rollover tooltips replace the wall of help text.** A new accessible `InfoTip` (hover/focus info
  icon) carries the per-setting explanations, and every `Toggle`'s hint now appears as a tooltip on
  an info icon next to its label rather than a sub-paragraph — so each row is a single dense line
  with its definition available on demand. Applied across Settings (and every toggle app-wide).

### Media-server connections: find Plex servers + test any connection

- **Test connection** for every media-server connection (Plex/Jellyfin/Emby): a button confirms the
  URL is reachable and the token is accepted, showing the server's name and version (or a clear
  reason it failed). When editing, a blank token tests the stored one. Plex tests `GET /`;
  Jellyfin/Emby test `GET /System/Info`.
- **Plex server discovery:** after signing in with Plex, Optimisarr lists the servers on the account
  (from `plex.tv/api/v2/resources`) and fills the connection in one click — preferring the **local**
  non-relay address and using that server's own access token. No more finding a host/port or token.
- Response parsing (Plex resources + connection preference, Plex/Jellyfin identity) is pure and
  unit-tested. Jellyfin/Emby keep manual URL entry + Test (LAN UDP discovery is unreliable from a
  bridge-networked container, so it is intentionally not used).

### Queue detail view, live CPU/GPU graph, and a sidebar activity indicator

- **Queue rows open a detail bottom sheet** (the same slide-up pattern as Inventory, now extracted
  into a shared `BottomSheet` component): a large progress bar, live fps/speed/ETA telemetry, the
  resolved encoder (GPU/CPU), output size, verification report, and the replace/retry/cancel
  actions in one place. The jobs table now scrolls internally with a sticky header and **shrinks
  when the sheet opens** (its height measured live) so rows stay reachable above the panel — like
  Inventory.
- **Live CPU/GPU usage graph** while a job is encoding, pushed over SignalR (`systemMetrics`). All
  sampling is **unprivileged** — `/proc/stat` for CPU and, for the GPU, the per-process DRM fdinfo
  of our own ffmpeg child, falling back to the AMD `gpu_busy_percent` sysfs node or an `nvidia-smi`
  query. No root, CAP_PERFMON, or container privilege is required; when no source applies the graph
  shows "GPU stats unavailable". The GPU path is vendor-neutral (Intel/AMD via DRM fdinfo, AMD via
  sysfs, NVIDIA via nvidia-smi) — nothing is hardcoded to one vendor.
- **Sidebar activity indicator:** the Queue nav item shows a throbbing **GPU chip** when work is
  hardware-accelerated, or a throbbing **snail** when it's grinding on the CPU, with a running-job
  count (a small pulsing dot when the rail is collapsed). Backed by one app-wide connection so it
  stays live on any page; queue status now reports whether the active work is hardware-accelerated.

### Hardware decoding (GPU decode) with automatic CPU fallback

- **The source is now decoded on the GPU when a hardware encoder is in use.** Previously a
  QSV/VAAPI job hardware-*encoded* but software-*decoded* the input, then uploaded frames to the
  GPU — so a large (e.g. 4K) source still pinned a CPU core or more just to decode. The ffmpeg
  command now adds `-hwaccel` with a matching `-hwaccel_output_format` before the input and drops
  the now-redundant `hwupload` filter, keeping frames on the GPU end to end.
- **New setting `queue.hardwareDecode` (Settings → Encoder mode), default on.** It only takes
  effect with a hardware encoder; CPU encoding is unaffected. An HDR→SDR tone-map job keeps
  software decode, because that filter runs in software and needs frames in system memory.
- **Automatic software-decode fallback.** Not every source codec/profile can be hardware-decoded;
  if a hardware-decode attempt fails at decoder/hwaccel setup, the job is retried once with the
  software-decode command instead of failing. The fallback is scoped to decode-setup failures, so
  an unrelated late failure (e.g. the disk filling mid-encode) is not retried needlessly.

### Schedule and Verification pages

- **Schedule page** (`/schedule`): a new dedicated page showing the current dispatch status
  (ready / paused + reason, running job count, work-disk free space), the configured processing
  window and whether the current time falls inside it (overnight windows handled correctly), and
  a per-library auto-enqueue table with the configured window and the last time each library ran.
  No settings are edited here; links point to Settings where changes are made.
- **Verification page** (`/verification`): a fleet-wide audit of every job that has passed
  through the Verifying step. Shows aggregate stats (total verified, pass rate, most-common
  failing check) and a filterable table (All / Passed / Failed). Each row expands to the full
  `VerificationChecks` gate report, reusing the same component as the Queue page. Both pages
  use only existing API endpoints — no backend changes required.
- Both routes are now **enabled** in the sidebar (previously "coming soon").

### Inventory bottom-sheet: gap fix, expand/collapse, and spinner direction

- **Closed the dead gap below the table.** The table container's `max-height` deduction was
  6 rem too large, leaving a constant gap between the table and the sheet (and the viewport
  bottom when the sheet was closed). Corrected to match the actual chrome above the table plus
  the main element's bottom padding.
- **Detail sheet can now collapse to a header strip.** A chevron control toggles between the
  full detail panel and a header-only strip. Collapsing shrinks the sheet, and the existing
  `ResizeObserver` automatically gives the table back the reclaimed height. Opening a new row
  always starts expanded.
- **Fixed the working spinner spinning the wrong way.** The `rotate` icon was a
  counter-clockwise arrow paired with the clockwise `animate-spin`, so it read as reversed.
  The icon path is now mirrored so the arrow follows the rotation direction.

### Inventory bottom-sheet: sidebar respect and table shrink

- **Sheet no longer overlays the sidebar.** The bottom sheet's left edge is now offset by the
  sidebar width (15 rem expanded / 4 rem collapsed) on desktop, with a smooth 200 ms transition
  that tracks sidebar collapse. On mobile, where the sidebar is an off-canvas overlay, the sheet
  stays full-width.
- **Table shrinks when the sheet opens.** The table container's `max-height` is dynamically
  reduced by the sheet's actual rendered height (measured via `ResizeObserver`), so all rows
  above the panel remain reachable by scrolling the table, not hidden behind the sheet.

### Inventory: viewport-filling table with bottom detail sheet

- **The table now fills the viewport and scrolls internally.** The page itself no longer scrolls;
  the table body scrolls within a fixed-height container so no rows are ever off-screen without
  being reachable by scrolling the table. The `thead` is sticky so column headers stay visible.
- **File details slide up from the bottom.** Clicking a row opens a fixed bottom sheet that slides
  in from below the viewport edge — no more scrolling past 50 rows to reach the detail card. The
  sheet persists while browsing; clicking a different row updates its content. Click the row again,
  press Escape, or click ✕ to dismiss.
- **Pagination moved above the table.** The page-counter and Previous/Next controls now live on the
  same bar as the filter tabs, always visible, so pagination never requires scrolling to the bottom.

### Fix: Intel QSV / VA-API hardware encoding not used despite GPU being present

- **Hardware encoding now actually reaches the GPU.** The entrypoint used `gosu user:group`,
  which drops all supplementary groups — including the `render` group that Docker's `group_add`
  adds for `/dev/dri` access. The ffmpeg hardware-capability probe (and the encode itself)
  therefore could not open `/dev/dri/renderD128`, the confirmation probe failed, and the encoder
  fell back to CPU `libx265`. The entrypoint now detects the GID(s) of every device under
  `/dev/dri`, adds them to the app user before switching context, and calls `gosu` with just the
  username so supplementary groups are preserved.

### Preview playback fallback

- **Side-by-side previews now offer direct downloads of both exact streams.** Browser playback
  remains native—Optimisarr never creates a second, browser-friendly re-encode that could distort
  the quality comparison. When a browser cannot decode the source container, video, or audio codec,
  the operator can download either the original or real encoded preview for local inspection.

### Security

- **Updated the native SQLite library to 3.50.3.** EF Core 10.0.8 otherwise transitively selected
  `SQLitePCLRaw.lib.e_sqlite3` 2.1.11, which carries the high-severity SQLite CVE-2025-6965 advisory.

### Inventory is now bounded and inspectable

- **The Inventory no longer renders one unbounded file table.** It now displays 50 files at a
  time with explicit Previous/Next controls and a clear filtered/total count. The table is limited
  to scan-oriented fields; selecting a row opens a detail card beneath it with stream data, rule
  verdict, probe error, and the Probe/Re-probe and Preview actions.

### Fix: MP4 previews with SubRip subtitles

- **MP4/MOV video output now transcodes text subtitles to `mov_text`.** Preview jobs mapped every
  source stream and copied subtitle streams unchanged. A common Matroska SubRip subtitle therefore
  made the MP4 muxer reject the output before any video frame was encoded. Matroska outputs continue
  to preserve subtitle codecs by stream copy; MP4/MOV uses its native text-subtitle codec.

### Previews are fast now (no more sitting on "Verifying")

- **Video previews encode a short sample, not the whole file.** A preview used to run a full
  transcode *and* the full verification (decode-health + VMAF over the entire file), so a long video
  sat on "Verifying" for ages. A video preview now encodes a **60-second sample taken from the middle
  of the file** (representative content, not the intro). This originally skipped gating verification
  for speed; the current preview path now verifies against a temporary clipped reference from the same
  middle segment. Audio/image previews already finished quickly and run in full. The size saving for
  a sampled video is shown bitrate-based (`≈`) with a note that it is a sample; a full optimise still
  encodes and verifies the whole file.

### Settings preview — compare original vs encoded before committing (Phase 11)

- **Try a library's settings on a real file and see the result.** A **Preview** action on each
  eligible candidate (Inventory and the Libraries workspace) runs a throwaway transcode of that one
  file with the library's resolved settings, then shows the **original next to the encoded result**:
  a per-media-type viewer (image ↔ image, video ↔ video, audio ↔ audio, streamed with range support
  so you can seek), a size/codec/container/resolution/audio stats table with the **% size saving**,
  and the full verification report (VMAF/SSIM and the other gates).
- **Safe by construction.** A preview is a dedicated job type that runs the real
  probe→transcode→verify pipeline but **never moves or replaces** anything, writes to its own
  `/work/preview/<id>` scratch area, is hidden from the queue, is deleted when you close the panel,
  and never survives a restart (purged on startup). The original is guaranteed untouched.
- **The same visual compare now lives in Quarantine too.** The compare-to-approve panel adds the
  side-by-side viewers (the quarantined original vs the in-place replacement, both streamed from
  disk) alongside the existing size/saving and verification report — so you can see/hear the
  difference before approving or rolling back, not just read the numbers. The shared viewer
  (`MediaCompare`) is used by both the preview and the quarantine panels.
- Deferred for now: in-browser playback of some encoded codecs (HEVC/AV1) depends on the browser;
  the stats and verification still apply. Clip-mode has since shipped: sampled video previews verify
  against the same middle segment of the original and label scores as segment-only.

### The Queue shows which encoder each job used (GPU vs CPU)

- **Hardware-vs-software encoding is now visible at a glance.** Each video job records its resolved
  encoder (e.g. `hevc_nvenc`, `hevc_qsv`, `libx265`) and the Queue shows a **GPU**/**CPU** badge with
  the encoder name under the file. No more reading the ffmpeg command line to tell whether a transcode
  ran on the GPU — useful when bringing up a new GPU (e.g. an Intel N100). New nullable `Job.VideoEncoder`
  column (additive migration) surfaced through `/api/jobs`.

### Hardware encoders are confirmed by a real test encode

- **Encoder availability is now proven, not inferred.** Detection previously reported a hardware
  encoder available whenever ffmpeg listed it and a device node existed (`/dev/dri` for QSV/VAAPI,
  a working `nvidia-smi` for NVENC). That cheap check still runs as a pre-filter, but any hardware
  encoder that clears it is then **confirmed with a tiny throwaway encode** (a few 320x240 frames to
  the null muxer, using the same device-init/upload arguments a real transcode would). A
  present-but-broken driver, or a codec the GPU does not actually support (e.g. `av1_qsv` on older
  Intel), is now reported unavailable instead of being assumed to work — and selection won't pick an
  encoder that would fail at job start. CPU encoders are trusted from the listing.
- **Detection is cached** (hardware doesn't change while the process runs), so the per-job encoder
  resolution no longer re-spawns ffmpeg every time. The Tools page **Refresh** button forces a fresh
  probe (`GET /api/system/hardware?refresh=true`) for when a GPU is added or a driver is fixed.

### Fix: GPU encoding silently fell back to CPU

- **A video re-encode now always uses the selected hardware encoder.** The worker resolved a
  GPU/CPU encoder only when a file's detected `MediaKind` was exactly `Video`, but the FFmpeg
  command builder treats anything that isn't audio/image as a video re-encode. A video file
  classified `Unknown` (e.g. a row probed before media-kind detection existed) therefore skipped
  encoder selection and silently transcoded on the CPU library encoder even when NVENC/QSV/VAAPI
  was available and selected. Encoder resolution is now gated on the transcode spec actually
  re-encoding video (a non-null target video codec), so the worker and the command builder always
  agree. The chosen encoder is logged per job so CPU-vs-GPU is visible.
- **Correct per-encoder rate control and hardware device setup.** The command builder previously
  emitted `-crf` and an x264-style `-preset` for *every* video re-encode, which NVENC ignores
  (so it ran at default quality, not the configured CRF) and which QSV/VAAPI reject outright. The
  builder now branches on the resolved encoder: software x264/x265/SVT-AV1 keep `-crf`; **NVENC**
  uses constant-quality `-cq` (VBR, no bitrate cap); **QSV** uses `-global_quality` with
  `-init_hw_device qsv=hw`; **VAAPI** uses `-rc_mode CQP -qp` with `-vaapi_device` declared before
  the input and a `format=nv12,hwupload` step appended after any tone-map. (NVENC is validated on
  an RTX 4070; QSV/VAAPI argument shape is unit-tested and pending on-hardware validation — see
  KNOWN_ISSUES.)
- **Intel iGPU (N100) and AMD GPU transcoding via jellyfin-ffmpeg.** Transcoding and hardware
  detection now run through jellyfin-ffmpeg (already bundled for VMAF), which ships the Intel iHD
  driver + oneVPL (libvpl) runtime and NVENC support — so one binary covers NVIDIA, Intel QSV/VA-API,
  and AMD VA-API without chasing distro driver packages. The transcode/detection binary is
  configurable via the new `OPTIMISARR_FFMPEG` env (defaults to jellyfin-ffmpeg in the image,
  `ffmpeg` on PATH otherwise); detection and transcode share it so the reported encoder list always
  matches what runs. The compose example now documents mapping `/dev/dri` **and** adding the
  container user to the host `render` group (required to open the device) for Intel/AMD, alongside
  the existing NVIDIA reservation. The NVIDIA block now also documents the required
  `NVIDIA_DRIVER_CAPABILITIES=compute,video,utility` — without the `video` capability the NVENC
  library is not injected and hardware encoding fails with "Cannot load libnvidia-encode.so.1"
  even though `nvidia-smi` works (the plain `--gpus all` default grants only `compute,utility`).
  NVENC was validated end-to-end on an RTX 4070 with this configuration (encoder utilisation
  52–81% during a real transcode).
- **Re-classify legacy `Unknown` media.** Files probed before media-kind detection existed were left
  as `Unknown` and the idempotent scan never revisited them, so an actual video/audio/image stayed
  misclassified (and an audio/image file would have been sent down the video pipeline). A one-time
  startup backfill resets such already-probed `Unknown` files to `Discovered` so the normal probe
  worker re-probes and re-classifies them; it is guarded by a settings flag so it runs exactly once.

### Inventory and Candidates merged into one page

- **One media view instead of two.** The Inventory page now shows each file's stream detail *and*
  its eligibility — an **Optimise?** column (Eligible / Skipped / Not probed) with the reason — so
  "what do I have?" and "will it be optimised, and why?" are answered in one place rather than across
  two screens. An eligibility filter (All / Eligible / Skipped / Not probed) sits alongside the
  library filter, and the Probe/Re-probe action is unchanged (a freshly probed file gets its verdict
  immediately).
- The standalone **Candidates page and its sidebar entry are removed**; the old `#/candidates` route
  now lands on Inventory. (The Libraries workspace keeps its per-library Candidates tab.) Reuses the
  existing `/api/media` and `/api/candidates` endpoints — no API or eligibility-logic changes.

### Preset slider says exactly what every position selects

- **The per-library video preset slider is no longer a black box.** Each position now shows the
  codec it resolves to (Compatibility → H.264, Balanced → HEVC, Efficiency → AV1), with the active
  position's full codec/container/CRF still spelled out in the "Selects: …" row.
- **Accurate by construction.** Those specs are now served from the backend's `RuleProfileDefaults`
  via `/api/library-options` (new `ruleProfileSpecs`) instead of a hard-coded UI table, so the
  slider can never drift from what the server actually does when an option changes.

### Quarantine compare-to-approve

- **Review a replacement before deciding.** Each replacement on the Quarantine page now expands into
  a compare panel showing the quarantined original vs the in-place replacement — size and saving %,
  plus the full verification report (the measured VMAF/SSIM, duration, audio-retention and other
  gates, the same ✓/✗ list the Queue shows) — so the decision isn't made on a size number alone.
- **Approve or reject from one screen.** **Approve & free space** deletes the quarantined original
  now (reclaiming space immediately instead of waiting for the retention window; the replacement is
  kept and can no longer be rolled back), and **Reject (roll back)** restores the original. Both
  reuse the existing purge and rollback services — no new destructive path, safety model unchanged.
- New `GET /api/replacements/{id}` (replacement + its job's verification report) and
  `POST /api/replacements/{id}/approve` (on-demand single purge). The report renders through a shared
  `VerificationChecks` component now used by both the Queue and Quarantine pages. Visual media
  preview (players/thumbnails) is deferred.

### Unified Library & Candidates workspace (Phase 12)

- **Tune a library's rules and see what they select in one place.** Opening a library is now a
  tabbed workspace: a **Rules** tab (the existing preset + Advanced form) and a **Candidates** tab
  listing the eligible/skipped decisions for *that* library, with the same reasons the Candidates
  page shows. No more hopping to a separate screen and re-selecting the library to see a change's
  effect.
- **Re-resolve on Save.** The Candidates tab reflects the library's *saved* rules; after you Save
  (and after Scan/Enqueue) it re-fetches, and the workspace stays open so the change → effect loop
  is immediate. The tab shows the live eligible count.
- **Eligible/skipped tallies on the Libraries list.** Each library card now shows its candidate
  tally, backed by a lightweight `GET /api/candidates/summary` that reuses the pure
  `CandidateEvaluator` (counts only — the list never fetches every probed file row).
- The standalone all-libraries **Candidates page is kept** for the cross-library view; both it and
  the new tab share one `CandidateTable` component. **No domain logic changed** and the safety
  model is unchanged — enqueue still only queues; nothing here replaces or deletes.

### Opt-in image EXIF/ICC-retention verification gate

- **New verification gate for photo/image jobs.** When enabled (Settings → Verification → "Preserve
  image EXIF/ICC metadata"), an image whose re-encode silently **drops the original's embedded ICC
  colour profile or EXIF metadata** fails verification, so the original is never replaced by a copy
  that lost its colour profile or capture data. Some encoders/containers discard these by default,
  which can shift colours, so a colour-sensitive library can now demand they survive. The gate only
  flags **loss** — an output may *gain* metadata (Optimisarr stamps its own `Software` marker)
  without failing — and **fails closed**: if the metadata can't be read it blocks rather than
  assumes retention. Off by default. Metadata is read with `exiftool` (pure, unit-tested
  `ImageMetadataParser`; `ImageMetadataService` runs the process), since ffprobe does not surface
  ICC/EXIF reliably across the still formats. Wired through the verification policy, settings
  persistence, and the API like the existing SSIM gate.

### Output filename collision fixed (work path + replacement)

Two source files that differ only by extension (e.g. `photo.bmp` and `photo.tif`, both targeting
`photo.webp`) used to resolve to the **same** output path, so the second job could clobber the
first's output. Closed on both layers, with no change to the safety model (originals were already
recoverable; this prevents wasted/incorrect work):

- **Unique work output per source.** Each file's transcode now lands under a per-media-file work
  root (`/work/<mediaFileId>/…`), so two sources sharing a stem can never write to the same work
  path and overwrite each other's verified output before it is moved or replaced. Pure, unit-tested
  `WorkOutputRoot`; the move-to-target destination still mirrors the library's natural structure
  (the id segment never leaks into the target folder).
- **Safe-fail on replacement collision.** If a verified output's final destination is already
  occupied by a *different* file (another source that optimised to the same name), the replacement
  now **fails with a clear "would collide with an existing file" reason and leaves the original
  untouched** — instead of quarantining and then erroring on the move. An unchanged-container
  replacement landing back on the original's own path is still the normal case, not a collision.
- **Work scratch directories are pruned.** Because each job's output now lives under
  `/work/<mediaFileId>/…`, a finished job (deleted, moved to a target folder, or replaced) now
  removes the empty per-media scratch directory it leaves behind, so `/work` no longer accumulates
  one empty tree per file ever processed. Pruning only ever deletes *empty* directories and never
  the work root, so it cannot touch real output (pure, unit-tested `WorkPaths.PruneEmptyAncestors`).

### Per-library move-overwrite control + explicit preset sliders

- **Overwrite tickbox for "move output to a target folder".** When a library moves its completed
  output into a target folder, a new per-library **Overwrite an existing converted file** option
  controls what happens if a converted file is already there: on → replace it; **off (default) →
  the job fails with a clear reason** and leaves the new output in the work directory, rather than
  silently clobbering the existing file. Originals are never affected either way. Schema column
  `Library.MoveOverwrite` via migration `AddLibraryMoveOverwrite`, wired through the request
  parser, DTO, and config import/export. (The trash/quarantine directory is configurable via
  `OPTIMISARR_TRASH_DIR`, and quarantine retention via Settings → General → Replacement.)
- **Sliders now say exactly what they select.** The per-library video and image preset sliders show
  a "Selects: …" badge row with the concrete codec/container/CRF (video) or format/quality (image)
  the current position resolves to — accounting for any Advanced overrides — so the slider is no
  longer a black box. (Richer slider options are tracked on the roadmap.)

### Image optimisation: JPEG/WebP/AVIF, downscaling, and a portable marker

A big expansion of the image pipeline so it fits real media stacks rather than assuming WebP
everywhere.

- **Three output formats on a compatibility→efficiency slider.** WebP-only was the wrong default —
  **Plex does not display WebP photos**, and AVIF support is newer-clients-only. Photo libraries now
  get their own one-choice slider (the image counterpart of the video preset): **JPEG** (max
  compatibility — every server/client incl. Plex), **WebP** (smaller; Jellyfin/modern), **AVIF**
  (smallest; newer clients only). All three are genuinely wired in the command builder — JPEG via
  `mjpeg -q:v`, AVIF via `libaom-av1` constant-quality CRF — with a single
  0–100 quality mapped onto each encoder's native scale. JXL is detected as a *source* but is no
  longer an encode target (no media server displays it).
- **New default for Photo libraries is JPEG**, not WebP — safety/compatibility beats savings, and a
  fresh photo library now displays on every server out of the box. (Existing libraries keep whatever
  they had.)
- **Downscaling.** A per-library option fits images within a named cap (**4K** / **1080p**), a
  **custom max long-edge**, or a **percentage** of the original — always keeping aspect ratio and
  **never upscaling** (pure `ImageScale` filter builder, unit tested). The verification "Dimensions"
  gate is now downscale-aware: an operator-requested downscale passes (judged for no-enlarge and a
  preserved aspect ratio), while an *unrequested* shrink still fails as a corrupt encode — mirroring
  how an intentional audio downmix is handled.
- **Portable optimisation marker for every image format (resolves `KNOWN_ISSUES.md` #1).** ffmpeg's
  still encoders silently drop `-metadata`, so an image's "already optimised" fingerprint is now
  written and read with **exiftool** in the standard EXIF/XMP `Software` field
  (`optimisarr/<version>`) — a new `exiftool` dependency added to the image. The marker now travels
  *with the file* for JPEG/WebP/AVIF, surviving a database wipe or a move to another machine, exactly
  like the container marker on video/audio. Writing is best-effort: if exiftool is unavailable,
  re-optimisation is still prevented by the database history and the "already in the target format"
  check.
- Schema: two new `Library` columns (`ImageDownscaleMode`, `ImageDownscaleValue`) via migration
  `AddLibraryImageDownscale`; wired through the request parser/validation, library DTO, rule
  resolver, and config import/export.

### Image quality (SSIM) verification gate

- **Opt-in image structural-quality gate.** Image jobs can now be held to a perceptual
  bar, the still-image counterpart of the VMAF gate for video. When enabled, the output
  still is scored against the original with FFmpeg's `ssim` filter (the distorted picture
  `scale2ref`-scaled to the reference so dimensions match), and replacement is blocked when
  the all-channel SSIM falls below a configurable floor (conservative default 0.95). Like the
  other quality gates it **fails closed**: if SSIM can't be measured, the job fails rather than
  replacing on unproven quality. All gate logic is pure and unit tested
  (`ImageSsimParser`, `VerificationEvaluator`), with the measurement isolated in
  `ImageQualityService` (no live FFmpeg in tests). Off by default; configured from Settings →
  Verification, persisted via two new settings keys and round-tripped by config import/export.
  This satisfies the Phase 10 exit criterion that image verification can block replacement on
  quality loss. (EXIF/ICC-profile retention remains deferred — it is coupled to the
  exiftool metadata-writing work tracked in `KNOWN_ISSUES.md` #1, since `libwebp` drops
  metadata today.)

### Image optimisation: skip animated images; Candidates profile column; KNOWN_ISSUES

- **Animated images are left untouched.** An animated GIF (or animated WebP) is really a short
  video; treating it as a still flattened it into a broken, larger single-frame output (which
  verification correctly failed, leaving the original safe — but wastefully). The probe now records
  the picture stream's **frame count** (`MediaFile.FrameCount`, migration `AddMediaFileFrameCount`),
  and a multi-frame image is skipped as a candidate with a clear "Animated image (N frames)" reason.
- **Candidates page no longer shows a video profile for audio/image rows.** The "Profile" column
  (a video preset) now shows "—" for audio and image files, which are governed by their own
  audio/image rules — matching the same fix already applied to the Libraries page.
- Added **`KNOWN_ISSUES.md`** documenting the open items found during live testing: the WebP marker
  not round-tripping (ffmpeg limitation; re-optimisation still prevented by the DB history), and the
  output-filename collision when two sources share a stem (originals never lost; only an optimised
  output can be overwritten in move-on-complete mode).

### Fix: discovered files are now probed automatically (queue was empty after a scan)

- Scanning only records that a file *exists*; candidate evaluation needs its codec, media kind, and
  dimensions, which come from a probe — but **nothing probed discovered files automatically**.
  Probing was a manual, per-file button on the Inventory page, so a freshly scanned library sat at
  "Discovered", produced **zero candidates, and could never be enqueued** (for any media type —
  it surfaced first on new Music/Photo libraries).
- Added a **background prober** (`MediaProbeWorker`) that probes discovered files in batches
  shortly after a scan, so a library becomes a set of candidates without hand-probing each file.
  Probe failures are recorded as `ProbeFailed` and not retried, so the sweep converges.
- **Auto-enqueue** now probes a library's newly discovered files between scanning and enqueuing,
  so files found in a run can actually be queued in that same run (previously its scan-then-enqueue
  enqueued nothing because the just-discovered files had no probe data yet). Shared via a new
  `LibraryInventoryService.ProbePendingAsync`.

### Fix: media-type handling — non-video libraries now work properly

A sweep of places that assumed every library is video:

- **Scans now discover the right files for the library's type.** The scanner only knew video
  extensions, so a **Music or Photo library discovered nothing** (and a re-scan of an "Other"
  library missed its audio/images). `LibraryScanner` now has separate video/audio/image extension
  sets and an `ExtensionsFor(MediaType)` helper; the inventory scan picks the set matching the
  library — audio for Music, images for Photo, video for Film/TV, all three for Other — so a Film
  library still ignores stray poster images while a Music/Photo library finds its content. The
  image set is shared with the kind classifier so discovery and classification can't drift.
- **New `Photo` media type.** Still-image libraries no longer have to masquerade as "Other": a
  `Photo` type discovers images and exposes the image rules. The Advanced sections are now scoped
  via `isVideoType`/`isAudioType`/`isImageType` (images show for Photo *and* Other; the Audio
  channels control is hidden for a Photo library, which has no audio).
- **The rule-profile badge no longer shows on non-video libraries.** A Music or Photo library was
  labelled e.g. "ConservativeHevc" — a meaningless video preset. The profile badge on the library
  card, the preset slider, and the preset summary are all video-only now; Music and Photo show a
  type-appropriate note (audio → Opus, images → WebP) instead of a video preset.
- **Candidates page is kind-aware.** Its "Video" column (which only ever showed the video codec)
  is now a **Codec** column showing the codec that matters for each file — audio codec for music,
  image codec for stills — and audio/image rows carry a small **Kind** badge. The candidate API
  gained `mediaKind` and a unified `codec` field to back this.

### Library form: surface preset overrides, and unsaved-changes tracking

- **Preset override visibility.** When a library sets its **Target codec** or **Container**
  manually in Advanced, the compatibility↔efficiency preset slider can imply a codec that isn't
  actually used. The slider now stays editable (it still sets the baseline the non-overridden
  values follow) but shows an **"Overridden"** badge and a short note saying which setting was
  taken over (e.g. "codec (AV1) and container (.mkv)"), with a **"Reset to preset"** action that
  clears those two overrides. Chosen over disabling the slider so the operator is never trapped
  and the state is honest. Only the codec/container overrides trigger this — unrelated Advanced
  settings (audio, eligibility, etc.) don't.
- **Unsaved-changes (dirty) tracking.** The library editor now tracks whether the form differs
  from when it was opened: **Save** is disabled until something actually changes; an **"Unsaved
  changes"** indicator appears next to it; and discarding edits is guarded — cancelling, opening a
  different library, or starting a new one while there are unsaved changes prompts for
  confirmation, as does a full page reload/close.
- **Navigation guard.** Leaving the page entirely with unsaved edits — clicking another sidebar
  item or using the browser back/forward — now prompts the same confirmation instead of silently
  discarding the changes. Implemented as a single leave-guard in the hash router that any page can
  register while it has unsaved work (the library editor is the first to use it); a declined prompt
  cancels the navigation and keeps you on the page.

### Image optimisation: per-library overrides (Phase 10)

- A library can now **override the image rules**, the same way it overrides audio/video: a **target
  format**, an **image quality** (1–100), and a **"re-encode lossy images too"** toggle (which makes
  already-compressed sources like JPEG eligible, not just lossless PNG/BMP/TIFF/GIF). Stored as three
  new nullable `Library` columns via migration `AddLibraryImageOverrides`; `null` means "use the
  default" (WebP, quality 80, lossless-only). Wired end to end: `RuleOverrides`/`RuleResolver`, the
  library request parser (with validation), the library DTO and `library-options`, and the
  secret-free config export/import snapshot.
- The override controls appear in a new **Images** section of a library's Advanced options, scoped to
  mixed **Other** libraries (where still images live — there is no dedicated photo type). The
  **format picker only offers WebP** for now: `ImageTarget.EncodableFormats` gates the choice to
  formats whose encode is actually wired, so an operator can't select AVIF/JXL and have the job fail
  later — they appear automatically once their encode lands.

### Fix: scope the optimisation-preset slider to the library's media type

- The top-of-form **compatibility↔efficiency preset slider** is a *video* decision (it picks
  H.264/HEVC/AV1), but it was shown for every media type — so switching a library to **Music**
  left the video slider and its video-centric summary in place, unchanged. It is now scoped like
  the Advanced sections: Film/TV and Other show the slider (and remux toggle + preset summary),
  while a Music library shows a short audio-appropriate note instead (lossless → Opus 128 kbps by
  default; codec/bitrate in Advanced). No behaviour change to saved values — purely which control
  is presented.

### Image optimisation: kind-aware verification gates (Phase 10)

- Verification is now **image-aware**, so an image job can pass through to replacement instead
  of falsely failing. Previously every non-audio job was treated as video, so a still — which has
  no duration — would fail the duration gate outright. An image is now judged as a still: it must
  **decode cleanly**, be **readable**, contain a **picture stream**, **keep its dimensions** (no
  downscaling is performed yet, so any shrink is a degenerate/corrupt encode and fails), and be
  **smaller** than the original. The time-based and stream gates that don't apply to a still
  (duration, audio/subtitle retention, A/V sync, timestamps, tail, HDR, VMAF, loudness/clipping)
  are skipped rather than evaluated.
- `VerificationInput` gains original/output width+height (populated from the existing output and
  original probes), feeding the new **Dimensions** gate. All new gate logic is pure and unit
  tested. Per-kind quality scoring (SSIM) and EXIF/ICC-retention gates for images are still to
  come.

### Image optimisation: transcode command building + marker (Phase 10)

- The image pipeline now **produces an output**, not just a candidate decision. `TranscodeSpec`
  carries an image encoder + quality, `TranscodeSpecResolver` resolves an image job to a
  `libwebp` encode with the target extension (e.g. `Photo.png` → `/work/.../Photo.webp`), and
  `FfmpegCommandBuilder` emits the encode: `-map_metadata 0` (so the source **EXIF/ICC profile
  is preserved** — a Phase 10 verification deliverable), the primary picture stream mapped, the
  encoder, and `-quality <n>`.
- **Optimisation marker on image outputs.** Like video/audio, an image output is stamped with the
  `optimisarr` marker so a re-optimised image is recognised and skipped — closing the
  re-optimisation loop the candidate rules opened. (The marker is written into the output
  metadata; its persistence across the WebP container is verified against the bundled ffmpeg
  in-container, with the candidate "already in target format" check as the active guard in the
  meantime.)
- The queue dispatcher no longer resolves a video hardware/software encoder for image jobs (only
  video re-encodes need one); the image encode uses the encoder from the spec.
- **WebP is the only reachable target today** (per-library image overrides aren't wired yet, so
  the resolved format is always the WebP default). AVIF (`libaom-av1`) and JXL (`libjxl`) are
  selectable in `ImageTarget` but their quality mapping is not wired: the builder **throws a clear
  `NotSupportedException`** rather than emit a wrongly-scaled encode, until those parameters are
  validated against the bundled encoders. Image verification gates and per-library overrides/UI
  follow in later slices.

### Image optimisation: candidate rules (Phase 10)

- First slice of **image optimisation**: an image file is no longer skipped as "not available
  yet" — `CandidateEvaluator` now decides image eligibility like it does audio. A new pure,
  unit-tested `ImageTarget` defines the supported modern target formats (**WebP** — the
  compatible default — **AVIF**, and **JXL**), the conservative defaults (WebP, quality 80, a
  200 KB minimum size), and which source formats are worth re-encoding.
- **Lossless sources (PNG/BMP/TIFF/GIF) are eligible** to re-encode to the target format — a
  large saving with no quality loss. An **already-lossy image (e.g. a JPEG) is left untouched by
  default**; a per-library **"re-encode lossy images"** opt-in makes it eligible too. A still
  already in the target format is skipped (mapping ffprobe's codec names — an `.avif` probes as
  `av1`, a `.jxl` as `jpegxl` — back to the chosen format), as is anything below the minimum
  size. New `RuleSettings` fields `TargetImageFormat`, `ImageQuality`, and `ReencodeLossyImages`
  carry the rules; per-library overrides, command building, and verification follow in later
  slices.

### UI polish: mobile layout and a tidier library settings form

- **Mobile layout.** On small screens the sidebar is now an off-canvas drawer (opened from a
  hamburger in a new mobile top bar, dismissed by tapping the backdrop) and returns to the
  static, collapsible rail at `md+`. Fixed the **horizontal overflow** where page content ran
  off-screen to the right on phones — the main content column was sizing to its widest child;
  it now has `min-w-0` so wide tables/grids stay within the viewport (and scroll within their
  own card). Library card actions wrap instead of overflowing, and page padding tightens on
  mobile. On the **Settings** page the tab bar now scrolls horizontally instead of wrapping,
  and the activity/notification/connection list rows wrap their badges and actions onto a
  second line rather than overflowing. The **Inventory, Candidates, Queue, and Quarantine**
  tables now hide secondary columns on small screens (revealing them progressively at `sm`/`md`/
  `lg`) so the essential columns and actions fit a phone without horizontal scrolling.
- Fixed two follow-ups from the above: the mobile sidebar drawer now always shows nav **labels**
  (the collapse-to-icons state is desktop-only, so a previously-collapsed session no longer left
  the full-width drawer icon-only), and the library **Advanced options** panel always opens
  collapsed instead of auto-expanding for libraries that had non-default settings.
- **Library settings form.** The expanded per-library settings are reorganised into clearly
  titled sections — **Video**, **Audio**, **Audio channels**, **Eligibility & queue**,
  **Completed output** — each with a one-line description and separated by dividers, instead of
  one long interleaved list. Sections are **scoped to the library's media type** (Video only for
  Film/TV, Audio only for Music, both for Other), so an operator only sees the controls that
  apply. All settings remain behind the collapsed **Advanced options** panel; the simple choice
  (name, path, type, and the compatibility↔efficiency preset) stays up front.

### Optimisation preset is a simple compatibility↔efficiency slider (Phase 10)

- The per-library encode preset is now a single **compatibility → efficiency slider**
  (Compatibility / Balanced / Efficiency → H.264 / HEVC / AV1) instead of a codec-named
  dropdown, so the common case is one self-explanatory choice. A separate **"Just clean up
  containers — no re-encode"** toggle above the slider selects the Remux/Cleanup profile (which
  isn't on the quality axis) and disables the slider while it's on. The live preset description
  still explains the chosen tradeoff. Purely presentation over the existing `ruleProfile` value
  — no API change — and every exact knob (codec, container, CRF, audio codec/bitrate, downmix,
  HDR, resolution cap) stays under **Advanced options**.

### Researched, sane default profiles per container/use-case (Phase 10)

- Each rule profile now ships an **opinionated, matched container + quality default** instead of
  leaving every knob to the operator, based on current (2026) device/codec compatibility and
  visually-transparent quality research:
  - **Conservative HEVC** → **MP4** container (HEVC + AAC plays on virtually all phones, smart
    TVs, and Apple devices), default **CRF 24** (visually transparent at 1080p).
  - **Compatibility H.264** → **MP4** container (H.264 + AAC plays everywhere), default **CRF 20**.
  - **Experimental AV1** → **MKV** container (AV1 + Opus for maximum efficiency; MP4 + Opus has
    poor player support), default **CRF 30**.
  - **Remux/Cleanup** → MKV, unchanged (no re-encode, no CRF).
- **Default CRF** is new: previously a re-encode with no per-library quality override fell back
  to the encoder's arbitrary built-in default (e.g. libx265's 28). Each re-encode profile now
  has a researched, visually-transparent `DefaultCrf`; a per-library `QualityCrf` override still
  takes precedence (`RuleSettings.DefaultCrf`, applied in the queue dispatcher).
- **Audio still defaults to copy** on every profile — a video re-encode never silently downgrades
  the original audio (including lossless surround). The profile descriptions document the
  recommended audio codec (AAC for the compatibility profiles, Opus for AV1) to opt into in
  Advanced options.
- **Behaviour change for libraries using profile defaults:** the HEVC and H.264 profiles now
  remux into **MP4** rather than MKV, and re-encodes target the researched CRF. Libraries with an
  explicit container or `QualityCrf` override are unaffected. Pure `RuleProfileDefaults` /
  `RuleResolver` / `TranscodeSpecResolver` changes are unit tested.

### Re-encode lossy audio when it genuinely saves space (Phase 10)

- Audio optimisation previously only considered **lossless** sources (FLAC, ALAC, PCM, …),
  leaving already-lossy files untouched to avoid generational quality loss. Each library can
  now opt in to **re-encoding lossy audio too** (e.g. a 320 kbps MP3 → 128 kbps Opus) via a new
  "Re-encode lossy audio too" toggle in the audio Advanced options. It defaults to **off**, so
  the conservative lossless-only behaviour is unchanged unless the operator opts in.
- The opt-in only makes a lossy file eligible when re-encoding it would **genuinely save
  space**: the source bitrate must exceed the target by at least 25%
  (`AudioTarget.LossyReencodeSaves`). A file already at/near the target, or one whose source
  bitrate ffprobe could not report, is left untouched with a clear reason — so the queue never
  churns a file for a marginal saving or a likely size *increase*. Re-encoding a file already
  in the target codec is still skipped as before.
- Probing now records the **source audio bitrate** (the highest audio stream's `bit_rate`, or
  the container bitrate for an audio-only file; never the container bitrate of a video file,
  which is dominated by video). New nullable `MediaFile.AudioBitrateKbps` and non-nullable
  `Library.ReencodeLossyAudio` columns (one additive migration, defaulting existing rows to
  null/false; re-running it is a no-op), carried in config export/import and surfaced as a Kind-
  appropriate toggle. The pure `CandidateEvaluator`, `RuleResolver`, `AudioTarget`, and
  `MediaProbeService.Parse` changes are unit tested.

### Library Advanced options are scoped to the media type (Phase 10)

- The library Advanced-options form now shows **only the controls that apply to the library's
  media type**: video knobs (target video codec/container, HDR handling, encoder preset, CRF,
  resolution limit, the video-audio codec/bitrate, and the VMAF quality gate) for **Film/TV**
  libraries, and the audio target codec/bitrate for **Music** libraries. A mixed **Other**
  library still shows everything, since it may hold more than one kind. The stereo-downmix
  toggle stays visible for every type because it applies wherever audio is re-encoded.
- This removes the previous clutter where, e.g., a Music library showed video codec, CRF,
  preset, resolution, HDR, and VMAF (all irrelevant to audio) and a Film/TV library showed the
  audio-only "Audio target codec". Purely a UI refinement — the underlying per-library
  overrides are unchanged and any previously stored values are preserved.

### Stereo downmix (Phase 10)

- Each library can now **downmix multichannel audio to 2.0 stereo** on re-encode, in Advanced
  options. It applies to audio-only jobs and to the re-encoded audio of a video transcode
  (only where the audio is actually re-encoded — a copied track keeps its layout), emitting
  `-ac 2`. Defaults to **off**, so surround is preserved unless the operator opts in. New
  non-nullable `Library.DownmixToStereo` column (additive migration defaulting existing rows
  to false; re-running it is a no-op), carried in config export/import.
- The verification audio-fidelity gate understands the **intentional reduction**: a requested
  downmix (e.g. 5.1 → 2.0) passes instead of being flagged as a silent channel loss, while an
  *unrequested* downmix still fails and a downmix that dropped audio entirely still fails. The
  pure `FfmpegCommandBuilder`, `TranscodeSpecResolver`, `RuleResolver`, and
  `VerificationEvaluator` changes are unit tested.

### Audio codec selection for video transcodes (Phase 10)

- A video re-encode previously always copied its audio (`-c:a copy`). Each library can now
  opt to **transcode the audio of a video** to a chosen codec and bitrate in Advanced options
  — **AAC** (the broadly compatible default), **Opus**, or **MP3** — reusing the same encoder
  mapping as audio-only jobs. The control defaults to **Copy (leave audio untouched)**, so
  nothing changes unless the operator opts in. Works whether the video is re-encoded or just
  remuxed; subtitles and video are still preserved. New nullable `Library.VideoAudioCodec`/
  `VideoAudioBitrateKbps` columns (additive migration; re-running it is a no-op), validated on
  save and carried in config export/import.
- Verification understands the intentional re-encode: a video job that transcoded its audio
  may **normalise the sample rate** (e.g. to 48 kHz) without tripping the audio-fidelity gate,
  exactly like an audio-only job. A copied audio track (the default) still must keep its
  original sample rate, and a silent channel downmix still fails for both. The pure
  `FfmpegCommandBuilder`, `TranscodeSpecResolver`, `RuleResolver`, and `VerificationEvaluator`
  changes are all unit tested.

### Per-library audio rules

- Each library can now **override the audio target codec (Opus, AAC, or MP3) and bitrate**
  in Advanced options, layered on the profile defaults exactly like the video overrides; the
  resolver maps each codec to its encoder and container (`.opus`/`.m4a`/`.mp3`). Unset
  libraries keep the conservative Opus 128 kbps default. The settings are validated on save
  and carried in config export/import. New nullable `Library.AudioTargetCodec`/
  `AudioBitrateKbps` columns (additive migration; re-running it is a no-op).
- Fixed the optimisation marker not surviving in `.m4a`/`.m4b` (AAC) outputs — they now get
  the same MP4 metadata flag as `.mp4`, so an AAC-target audio file is recognised and never
  re-optimised.

### Audio optimisation (Phase 10)

- **Lossless audio files can now be optimised** through the same safe pipeline as video.
  A lossless source (FLAC, ALAC, PCM/WAV, APE, WavPack, TrueHD, …) is offered as a candidate
  to re-encode to **Opus 128 kbps**; already-lossy audio (MP3, AAC, …) is left untouched to
  avoid generational quality loss, and audio already in Opus or below a small size threshold
  is skipped with a clear reason.
- The whole pipeline is honoured: the transcode copies embedded cover art and all metadata
  and stamps the optimisation marker; verification runs the audio-appropriate gates (decode
  health, duration, audio-track retention, channel-layout fidelity, size, and the opt-in
  loudness/clipping gates) while skipping video-only ones; the verified output only replaces
  the original on the usual explicit, reversible Replace action. The audio re-encode is
  allowed to normalise the sample rate (Opus is always 48 kHz) without tripping the fidelity
  gate. The target is a conservative fixed default for now; per-library audio rules come next.

### Media-kind detection (Phase 10 groundwork)

- Every probed file is now classified as **video, audio, or image** (or unknown) by a pure,
  unit-tested `MediaKindClassifier`, and the kind is stored on the file and shown as a new
  **Kind** column in the Inventory. This is the first step toward optimising audio and
  images through the same safe pipeline as video.
- Detection is robust about **embedded cover art**: an audio file's album art is an
  attached-picture stream, not real video, so such files are correctly classified as audio
  (and the cover no longer leaks in as the file's "video codec"). Still images are
  recognised by extension since they probe as a one-frame video stream. New nullable-safe
  `MediaFile.MediaKind` column (additive migration defaulting existing rows to `Unknown`
  until re-probed; re-running it is a no-op).
- Candidate evaluation is now **media-kind aware**: audio and image files report an honest
  "not available yet" skip reason instead of looking like a probe failure, and the dispatch
  is structured so the upcoming audio/image rules slot straight in. Video is unchanged.
- Groundwork for the audio pipeline: a pure, unit-tested audio branch in the ffmpeg command
  builder and transcode-spec resolver re-encodes audio to an efficient default (Opus 128 kbps)
  while copying embedded cover art and metadata untouched and carrying the optimisation
  marker.
- Verification is now **media-kind aware**: an audio job runs the decode, duration,
  audio-retention, size, and (opt-in) loudness/clipping gates, and skips the video-only ones
  (video-stream-present, HDR, colour, A/V sync, timestamp/tail integrity, VMAF). Audio is
  still gated at the candidate layer, so no audio job runs yet — the safety gates are in
  place for when it is switched on.

### Settings is tabbed, and Tools lives inside it

- The Settings page is now organised into tabs — **General** (the core queue, verification,
  and replacement options the single Save button persists together), **Activity**,
  **Notifications**, **Connections** (Sonarr/Radarr), **Tools**, and **Backup** — so each
  concern is one click away instead of a long scroll.
- **Tools (FFmpeg/ffprobe status, hardware acceleration, encoders) has moved out of its own
  sidebar entry into a Settings tab.** The hardware panel is now a reusable `ToolsPanel`
  component. The old `/tools` link still works — it lands on Settings with the Tools tab
  open — so nothing breaks.

### Clear finished jobs from the Queue

- The Queue page has a **Clear finished** button that removes completed, failed, and
  cancelled jobs so the list doesn't grow without bound. Re-optimisation of the cleared
  files stays blocked by the embedded optimisation marker, so losing the history rows is
  safe.
- **A job whose original is still in quarantine is never cleared** — it is the live
  rollback path, and the safety standard requires keeping it. Such a job becomes clearable
  only once its replacement has been rolled back or purged; the pure, unit-tested
  `JobClearing` rule enforces this, backed by the restrict foreign key.

### Files carry proof they were optimised (durable re-optimisation guard)

- Every optimised output is now **stamped with an `optimisarr` tag in its container
  metadata** (a re-encode and a remux alike). The probe reads that tag back into the
  inventory, and the candidate evaluator skips any file that carries it — first and
  unconditionally, ahead of every other rule.
- Unlike the database job-history guard (which is local and can be cleared), the mark
  **travels with the file**: move the media to another machine, reinstall Optimisarr, or
  clear the queue, and the file is still recognised and never transcoded a second time.
  The two guards are complementary — history catches files this instance handled; the
  embedded mark catches everything, everywhere.
- MP4/MOV outputs get the muxer flag needed for custom tags to round-trip; Matroska and
  others preserve them by default. New nullable `MediaFile.OptimisedMarker` column (additive
  migration; re-running it is a no-op). Marker key and all gate logic are pure and unit
  tested.

### Verification: decode-timestamp monotonicity and truncated-tail gates

- Verification now checks the converted output's **video decode timestamps are
  monotonic**. A new pure, unit-tested `PacketTimestampParser` reads ffprobe's
  per-packet timestamp stream and tallies any decode timestamp that steps backward; a
  `TimestampIntegrityCheck` gathers it with a cheap metadata-only probe (no decode).
  Out-of-order packets can stall or desync playback even on a file that otherwise
  decodes, so any regression fails verification and blocks replacement.
- The same single packet probe now also gates **tail integrity (truncated/partial last
  GOP)**: it tracks the output's latest presentation time — where the video genuinely
  ends — and fails the job when that falls materially short of the source runtime (over a
  second and over 2%, tolerances chosen to absorb last-frame and B-frame reorder slack).
  This catches the dangerous case the duration gate cannot: a truncated encode whose
  container header still claims the full length. Both gates are always on when the
  output's packet timestamps are readable and simply abstain when they are not, never
  blocking on missing evidence. **This completes Phase 9's container/stream-integrity
  checks.**

### UI polish and iOS Safari fix

- Fixed the white strips that appeared at the top and bottom of the app in iOS Safari:
  the document background is now painted in the theme colour (so safe-area insets and
  rubber-band overscroll no longer reveal white), the shell uses the dynamic viewport
  height (`100dvh`) and honours the notch/home-indicator safe areas (`viewport-fit=cover`),
  and `theme-color`/`color-scheme` follow light and dark.
- Buttons, banners, and empty states across the Libraries page now carry consistent icons
  (add, scan, enqueue, configure, delete, save/cancel, success/error), with a friendlier
  empty state and a spinning indicator while a scan runs.
- Status messages and empty states are now shared `Banner` (error/success/info, with a
  leading icon) and `EmptyState` components, replacing the per-page inline markup so every
  page's error/success banner looks and behaves the same.
- The sidebar application mark is now much larger when expanded (and a touch larger when
  collapsed), with the responsive `srcset`/`sizes` hints updated so the bigger logo still
  renders crisply on hi-DPI displays.

### Simpler library configuration

- The per-library form now leads with just the essentials — name, path, media type, and a
  preset with a plain-language summary of what it does — so adding a library is a few
  clicks. Every technical knob (target codec/container, HDR handling, encoder preset,
  quality, VMAF thresholds, resolution/size limits, exclude paths, and move-on-complete)
  is tucked behind a single **Advanced options** disclosure, which opens automatically when
  you edit a library that already uses one of them.
- Numeric settings are now **sliders** instead of raw fields: queue priority is a
  Lowest–Highest slider with a live label, quality (CRF) shows a Smaller↔Sharper scale, and
  the VMAF gate override is a toggle that reveals Average/Worst-frame sliders. Booleans are
  toggles throughout. No behaviour or saved values change — only how they're presented.

### Per-library automatic optimisation

- A library can now **scan and enqueue itself automatically** on a daily schedule, turning
  Optimisarr into a set-and-forget optimiser. Each library has an opt-in auto-enqueue
  toggle and a **daily time window**; a pure, unit-tested `AutoEnqueueScheduleEvaluator`
  fires it **once per window occurrence** (equal start/end means all day, i.e. once daily;
  a 01:00–06:00 window runs a single nightly scan-and-enqueue when it opens, including
  windows that cross midnight). A new `AutoEnqueueWorker` background service does the
  scan → enqueue and stamps `LastAutoEnqueueAt`, surfaced on each library card.
- Automation changes **nothing about safety or limits**: the worker only *creates queued
  jobs*, never starts them. Execution stays with the single-writer `QueueDispatcher`, so
  several libraries enqueuing at once still honour the **global concurrency limit** and the
  **global processing window**, and the existing idempotent enqueue + history guard mean a
  repeated run never duplicates a job or re-optimises a file. The schedule is editable per
  library and carried in config export/import.

### Sidebar brand, build version, and cyan palette

- The sidebar now leads with a **large, centred application mark** that scales
  gracefully — a bigger logo when expanded, a compact badge when collapsed — served
  from a responsive `BrandMark` whose `srcset` lets the browser pick the sharpest icon
  for the rendered size and the display's pixel density.
- The current **build version (git short hash)** is shown at the bottom of the sidebar,
  linking to the matching commit, with the full `version+hash` on hover. It is injected
  at build time by Vite (`__GIT_HASH__`/`__APP_VERSION__`); the Docker web stage has no
  `.git`, so the hash is passed in as a `GIT_HASH` build arg (wired through CI from
  `github.sha`) and falls back to `unknown` when unavailable.
- The accent palette is retuned from emerald to **cyan** to match the application icon's
  glowing cube — active navigation, primary buttons, focus rings, toggles, sliders, and
  progress fills now read cyan, while green/red are reserved for pass/fail and other
  status, so success and "selected" are no longer the same colour.

### Don't optimise the same file twice

- A file that has already been optimised — or that already failed — for its current
  version is no longer offered as a candidate or re-queued, so the queue can't loop on
  the same file (which previously affected failed jobs and the move-on-complete flow,
  where the original never changes). The rule is version-aware via a pure, unit-tested
  `OptimisationHistoryEvaluator`: a job only counts if it finished at or after the
  file's modified time, so a genuinely changed file (a fresh rip) becomes eligible
  again. The Candidates list explains why with "Already optimised" or "Previously
  failed".
- Failed and cancelled jobs can be **retried** from the queue (`POST /api/jobs/{id}/retry`),
  which re-queues the file as a fresh attempt — the deliberate way to re-run a file the
  history guard is holding back. The Queue page surfaces this with a **Retry** action on
  failed/cancelled rows, status **filter chips** (All / Active / Completed / Failed with
  live counts), an inline failure reason instead of a bare "error" label, and a shared
  inline-SVG `Icon` set on the row actions.

### libvmaf-enabled ffmpeg and PSNR/SSIM

- The image now bundles **jellyfin-ffmpeg** (a Debian-packaged ffmpeg with libvmaf and
  its models, plus hardware encoders) and points the quality/loudness measurement at
  it via `OPTIMISARR_FFMPEG_VMAF`, so the VMAF and EBU R128 gates actually run. The
  proven Debian ffmpeg still drives transcoding and probing, so enabling the gates
  never disturbs the existing encode path.
- The VMAF pass now also computes **PSNR and SSIM** in the same run, surfaced in the
  verification report alongside VMAF as corroborating quality signals.

### Per-library VMAF thresholds

- A library can now override the perceptual-quality (VMAF) gate's harmonic-mean and
  worst-frame thresholds, so an archive library can demand near-lossless quality
  while a space-saver accepts more — resolved per job by a pure, unit-tested
  `VerificationPolicyResolver` that falls back to the global thresholds when no
  override is set (and only when the gate is enabled). Editable on each library and
  carried in config export/import.

### True-peak clipping detection

- An opt-in **true-peak clipping** gate now catches a re-encode that introduces clipping.
  The `ebur128` measurement runs with `peak=true`, so the output's true peak comes from
  the same decode the loudness gate already does — no extra pass. A pure, unit-tested
  parser reads the dBTP value and the evaluator fails the job only when the output rises
  above a configurable ceiling (default 0 dBTP) *and* is hotter than the original, so a
  source that was already clipping is never blamed on the re-encode. The gate fails closed
  if the true peak can't be measured, is configurable from Settings (with a negative
  ceiling like −1 dBTP allowed for a stricter margin), and is carried in config
  export/import.

### Colour metadata and A/V sync integrity

- Verification now compares the output's **colour primaries, transfer, and matrix**
  against the original and fails a definite mismatch (e.g. BT.709 re-tagged as
  BT.601); a dropped tag is treated as benign. It also checks **A/V sync** from the
  output's video and audio start times, failing only a gross offset (> 0.5 s) so
  normal priming offsets don't trip it. Both reuse existing probe data, are pure and
  unit tested, and only run when the relevant metadata is present.

### Audio fidelity checks

- Verification now guards audio. An always-on **channel/sample-rate retention** gate
  (when audio retention is required) fails a job that silently downmixes — e.g. 5.1 to
  stereo — or drops the sample rate, reusing a quick re-probe of the original for no
  decode cost. An opt-in **EBU R128 loudness** gate measures the integrated loudness of
  the original and output with FFmpeg's `ebur128` filter and fails the job if they
  drift beyond a configurable tolerance (default 1 LU); it adds a decode pass per file
  so it is off by default and fails closed if loudness can't be measured. The loudness
  parsing and both gate decisions are pure and unit tested.

### Never silently strip HDR

- Verification now includes an always-on **HDR preservation** gate: if the original
  carries an HDR signal (HDR10/HDR10+/HLG transfer or Dolby Vision side data) and the
  library is set to preserve it, the output must still be HDR or the job fails — so a
  transcode can never quietly drop HDR. When the library intentionally tone-maps HDR
  to SDR, the gate passes; SDR originals are unaffected. It reuses the existing probe
  data, so it adds no extra FFmpeg work, and the decision is pure and unit tested.

### Perceptual quality gate (VMAF)

- Verification can now measure the output's **perceptual quality against the
  original with FFmpeg's libvmaf** (VMAF, plus PSNR/SSIM when the build reports
  them) and gate replacement on it. It is **opt-in** — measuring VMAF needs an
  ffmpeg built with libvmaf and roughly doubles verification time — and configured
  on Settings with two floors: a **harmonic-mean** VMAF (penalises bad frames) and
  a **per-frame minimum** (catches short artifact bursts a healthy average hides),
  defaulting to 93 and 80.
- The libvmaf JSON parsing (`QualityScoreParser`) and the gate decision
  (`VerificationEvaluator`) are pure and unit tested against captured output; the
  measured numbers are shown in the verification report. The gate **fails closed**:
  if quality cannot be measured (e.g. an ffmpeg without libvmaf) the check fails so
  an unproven output is never allowed to replace an original. The distorted stream
  is scaled to the reference (`scale2ref`) so a downscaled encode is still compared
  like-for-like. Note: Debian's stock ffmpeg lacks libvmaf, so the gate needs a
  libvmaf-enabled ffmpeg in the image (tracked as a Phase 9 infra follow-up).

### Don't fight Sonarr/Radarr imports

- Connect **Sonarr** and **Radarr** (base URL + API key, key write-only) on the
  Settings page. Before queueing a library, Optimisarr asks each connected manager
  which titles it is currently importing (via `/api/v3/queue` with the title
  embedded) and **holds back any file whose folder an import is landing in**, so a
  transcode never competes with — or is overwritten by — an import. Held-back files
  become eligible again on the next enqueue once the import settles, and the enqueue
  summary reports how many were held back.
- The queue parsing (`ArrQueueParser`) and the segment-aware path match
  (`ArrImportExclusionEvaluator`) are pure and unit tested. Querying is best-effort
  and self-isolating: a manager that is offline, rejects the key, or returns junk
  contributes no exclusions and never wedges the queue, exactly like the streaming
  activity-pause gate. Connections are included in config export/import (without the
  key).

### Export and import your configuration

- A new **Backup & restore** section on Settings exports your settings, libraries,
  activity watchers, and notification targets to a JSON file, and imports one back.
  For safety, **provider tokens are never exported** — the file carries no
  credentials, so it is safe to store or share, and tokens are re-entered after
  importing.
- Import is **validated in full before anything is written** (schema version,
  recognised setting keys, valid enums and required fields) by a pure, unit-tested
  `ConfigSnapshotValidator`, so a malformed or newer-than-supported file is rejected
  whole. It then applies as a **non-destructive merge**: libraries are matched on
  path, watchers and targets on name, so importing never deletes existing
  configuration and never overwrites a stored token with a blank.

### Notifications on replacement and failure

- Optimisarr can now POST to a **webhook**, an **ntfy** topic, or an **Apprise**
  endpoint when a file is replaced or a job fails. Targets are managed on the
  Settings page, each with its own URL, optional bearer token (write-only — stored
  but never returned), and per-event toggles so you can be alerted on failures only,
  replacements only, or both.
- Message rendering (`NotificationMessages`) and per-type request shaping
  (`NotificationRequestBuilder` — JSON for webhook/Apprise, plain text with a Title
  header for ntfy) are pure and unit tested. Delivery is **best-effort**: it runs
  after the replacement is committed or the job is already marked failed, with a 10s
  timeout, so a target that is offline or rejects the POST is logged and never
  affects processing.

### Sign in to Plex and Jellyfin instead of pasting a token

- Adding a Plex or Jellyfin watcher no longer requires hunting down a raw token.
  **Sign in with Plex** runs Plex's OAuth/PIN flow — Optimisarr creates a PIN,
  opens `app.plex.tv` for you to approve, and polls until Plex issues a token,
  which it fills into the form. **Quick Connect** does the Jellyfin equivalent:
  it shows a code to enter in your Jellyfin session and polls until you approve,
  then exchanges it for an access token. Emby keeps the manual API key (it has no
  comparable flow), and pasting a token by hand still works for all three.
- Plex ties an issued token to a client identifier, so Optimisarr generates a
  stable one once (`connect.plexClientIdentifier`) and reuses it across the
  create-PIN and poll steps and across restarts. The JSON parsing for both flows
  (`PlexPinParser`, `JellyfinQuickConnectParser`) is pure and unit tested; the
  `/api/connect/*` endpoints report a provider that can't be reached as a 502.

### Refresh media servers after a replacement

- After a verified replacement (and after a rollback), Optimisarr now asks the
  connected media servers to re-scan the changed title, so Plex/Jellyfin/Emby pick
  up the new file without waiting for their own scheduled scan. It reuses the same
  server connections configured for activity-pause — configure each server once.
- A new **Refresh after replacements** toggle on each watcher (default on) controls
  this; the watcher list shows a "refresh" badge for enabled targets. Plex is asked
  to refresh its sections (`/library/sections/all/refresh`); Jellyfin and Emby are
  notified of the changed folder via `/Library/Media/Updated` so the scan is
  targeted. The request shaping is a pure, unit-tested `LibraryRefreshRequestBuilder`.
- The refresh is strictly **best-effort**: it runs only after the replacement is
  already safely committed, and a server that is offline or rejects the call is
  logged and ignored — it can never affect the replacement's outcome or safety.

### Pause processing while a media server is streaming

- New **activity watchers** let Optimisarr pause the queue while Plex, Jellyfin, or
  Emby has active playback, so a transcode never competes with someone's stream.
  Running jobs are never interrupted — the gate only decides whether *new* jobs may
  start, alongside the existing processing-window and free-disk gates, and the
  pause reason ("Paused while Living room Plex is active (1 stream)") shows on the
  Queue page.
- Watchers are a dedicated table with CRUD on the Settings page (type, base URL,
  token/API key, enabled). Tokens are write-only — they are stored but never
  returned to the browser, and a blank token on edit keeps the stored secret. Plex
  is polled via `/status/sessions` (XML) and Jellyfin/Emby via the shared
  MediaBrowser `/Sessions` (JSON); a session counts only when it is actually
  playing something.
- The parsing (`PlexSessionsParser`, `JellyfinSessionsParser`) and the pause
  decision (`ActivityPauseEvaluator`) are pure and unit tested. An **unreachable**
  server is treated as not-active on purpose, so one offline server or a stale
  token can never wedge the queue. `ActivityMonitor` caches results briefly so the
  dispatch loop and status endpoint share one set of HTTP calls.

### Quarantine retention: purge old originals

- The `replacement.quarantineRetentionDays` setting is now enforced. A background
  worker sweeps quarantine on startup and every six hours, and once a replaced
  original has sat in quarantine longer than the configured window it is deleted
  and its replacement is marked **Purged** (recorded with a `PurgedAt` timestamp,
  added by a new additive migration). The default of `0` keeps originals
  indefinitely, so nothing is ever purged until a retention window is set.
- The decision of which originals have expired is a pure, unit-tested
  `QuarantineRetentionEvaluator`; the `QuarantinePurgeService` only ever touches
  `Replaced` rows and is best-effort about a file that is already gone, so a
  failed delete never aborts the sweep. Purging deliberately discards the rollback
  path — the Quarantine page shows a Purged badge, drops the Roll back action, and
  notes that purged originals can no longer be restored.

### Live queue progress over SignalR

- The Queue page now subscribes to the jobs SignalR hub instead of only polling:
  the server pushes live transcode telemetry and the UI updates instantly (a slow
  poll remains as a safety net and to refresh free-disk/running counts).
- Transcoding rows show a determinate bar with **encode speed and ETA**, parsed
  from FFmpeg's stderr by a new pure, unit-tested `FfmpegProgressParser`. The
  probing and verifying phases show an indeterminate sweep, and queued rows read
  "waiting" — every phase now communicates state instead of a bare dash.
- Added a `jobProgress` hub event carrying `{ progress, fps, speed, etaSeconds }`
  so telemetry streams without a database round-trip; `job.Progress` is still
  persisted for durability.

### UI: consistent control primitives

- Polished and unified the form controls into a small, consistent set: every
  button, input, select, and checkbox now shares one emerald focus ring, selects
  draw a custom chevron instead of the raw OS widget, and a new `Toggle` switch
  replaces bare checkboxes for on/off feature settings (with the whole row
  clickable and keyboard-operable). Added a `.btn-ghost` variant, replacing the
  ad-hoc `!border-0 !bg-transparent` overrides in the sidebar and folder picker.
- Simplified the Settings page: the two duplicate Save buttons became a single
  Save action, and Replacement moved out of the Verification card into its own
  section so each card covers one concern.

### Safe replacement: cross-filesystem guard

- Replacement now refuses by default to fall back to a cross-filesystem
  copy-plus-delete, since the atomic rename is what makes quarantine-then-replace
  safe. A new `replacement.allowCrossFilesystem` setting opts into the fallback
  for intentional split-mount layouts, and `replacement.quarantineRetentionDays`
  records how long quarantined originals are kept (`0` = indefinitely). Both are
  stored in `AppSettings` (no migration) and exposed on the Settings page.

### Phase 6: scheduling and resource controls

- Added queue dispatch policy controls for processing windows and free disk
  safety. The worker now checks the configured local processing window and the
  free space on the work filesystem before starting new jobs; running jobs are
  not interrupted by these gates.
- Expanded global settings with `scheduleEnabled`, `scheduleWindowStart`,
  `scheduleWindowEnd`, and `minFreeDiskBytes`. These are stored in the existing
  `AppSettings` table, so no schema migration is required.
- Added `GET /api/queue/status`, exposing whether dispatch can currently start
  work, the blocked reason, running/max jobs, work root, and measured free disk
  space.
- Added a global CPU thread limit setting, wired into generated FFmpeg arguments
  as `-threads`; `0` leaves thread selection to FFmpeg.
- Added hardware capability detection for FFmpeg hardware accelerators, known
  CPU/NVENC/QSV/VAAPI encoders, NVIDIA runtime availability, and `/dev/dri`
  mapping. Surfaced through `GET /api/system/hardware` and the Tools page.
- Added global encoder mode selection (`Auto`, `CPU`, `NVIDIA NVENC`, `Intel QSV`,
  `VAAPI`). The worker validates the requested mode against detected FFmpeg
  encoders before starting a job and uses the selected encoder in generated
  FFmpeg arguments.
- Added configurable verification policy settings for duration tolerance, audio
  retention, subtitle retention, and required size reduction. Decode health,
  output readability, and video-stream presence remain mandatory safety gates.
- UI: the Settings page now edits the processing window and minimum free work
  disk threshold plus encoder mode, CPU thread limit, and verification gates; the
  Queue page shows whether dispatch is ready or paused.
- Added tests for the new settings defaults, persistence, and invalid-value
  fallback, building on the pure `DispatchPolicyEvaluator` tests.
- Fixed hardware encoders being reported as available purely because FFmpeg was
  built with them, which made `Auto` mode pick `hevc_nvenc` on a host with no
  usable GPU and fail every job immediately (`Cannot load libcuda.so.1`). A
  hardware encoder is now only available when the hardware is actually usable:
  NVENC requires a working NVIDIA runtime and QSV/VAAPI require a DRI render
  device, so `Auto` correctly falls back to CPU when no GPU is present.

### Phase 5: safe replacement and rollback

- A verified `ReadyToReplace` job can now replace its original — the first
  destructive action in Optimisarr, and a fully reversible one. The original is
  moved to **quarantine** (`/trash`) *first*, then the verified output is moved
  into the original's place; the move is recorded as a `Replacement` so it can be
  rolled back. If any step fails, the original is restored from quarantine, so a
  failure never loses data.
- The output takes the original's directory and base name but the output's
  extension (a transcode may change container, e.g. `.avi` → `.mkv`), computed by
  the pure, unit-tested `ReplacementPlanner`. Quarantine paths are timestamped so
  same-named files never collide and rollback always has a unique source.
- Cross-filesystem aware: an atomic rename is used when source and destination
  share a filesystem; otherwise a **verified copy-plus-delete** runs (the source is
  removed only after the copy exists and its size matches). The fallback is
  recorded and surfaced in the UI as a "copied" badge.
- After replacement a final-path integrity check confirms the placed file matches
  the verified output, and the inventory is re-probed from the file now at the
  original's location. The job moves to `Completed`.
- **Rollback** restores the original from quarantine and removes the replacement
  output; the `Replacement` is marked `RolledBack`. Originals are retained in
  quarantine (never auto-purged) so rollback stays available.
- Added the `Replacement` entity (`AddReplacements` migration) and endpoints:
  `POST /api/jobs/{id}/replace`, `GET /api/replacements`,
  `POST /api/replacements/{id}/rollback`.
- UI: the **Quarantine** page (nav enabled) lists replacements with size saving,
  cross-filesystem indicator, and a roll-back action; the **Queue** page gained a
  **Replace** action on verified `ReadyToReplace` jobs.
- The compose example documents putting `/trash` on the same filesystem as `/data`
  so replacement can use an atomic move.

### Phase 4: verification

- A clean ffmpeg exit no longer sends a job straight to `ReadyToReplace`. The
  worker now runs a real **`Verifying`** step first: a full software-decode health
  check (`ffmpeg -v error -xerror -i <output> -f null -`, via the new
  `DecodeHealthCheck`), an ffprobe of the output, and a comparison against the
  original. Only a passing report advances the job toward replacement; a failing
  report marks the job `Failed` with the failed gate names, **retaining the output
  for inspection**. The original is never touched either way.
- Added a pure, fully unit-tested `VerificationEvaluator` (in `Optimisarr.Core`)
  that turns gathered evidence into a `VerificationReport` of per-check outcomes:
  decode health, output readable, video stream present, duration within tolerance,
  audio retention, subtitle retention, and size saving. Thresholds live in a
  conservative `VerificationPolicy.Default` (1% duration tolerance, audio must be
  retained, output must be smaller; subtitle retention off by default).
- Added `VerificationService` (the only place verification touches FFmpeg/disk),
  which gathers the decode + probe results and hands them to the pure evaluator.
- Persisted the result on the job: `OutputSizeBytes`, `VerificationPassed`,
  `VerificationReportJson`, and `VerifiedAt` (`AddJobVerification` migration,
  additive and backwards-safe). Surfaced through `GET /api/jobs`.
- UI: the **Queue** page gained a Verification column showing pass/fail and the
  output size, expandable to the full per-check report with reasons.

### Phase 3: transcode queue (worker)

- Added `JobEnqueueService` + `POST /api/libraries/{id}/enqueue`, which turns a
  library's eligible candidates into queued jobs. Idempotent: a media file with an
  active (non-terminal) job is never enqueued twice.
- Added `QueueDispatcher`, a `BackgroundService` that drives the queue: a single
  loop owns all job-state writes (SQLite has one writer), selects work via the
  pure `JobScheduler` up to the global `maxConcurrentJobs`, and runs ffmpeg
  out-of-process through an argument list (never a shell) with a `CancellationToken`
  and captured output. Progress is parsed from ffmpeg and pushed live over SignalR
  (`JobsHub`). A job only ever writes to the work directory; the original is never
  touched (successful jobs land in `ReadyToReplace`, pending safe replacement).
- Crash recovery: on startup, jobs left mid-flight are reset to Queued (or Failed
  after too many attempts) and their partial outputs cleaned up.
- Added `GET /api/jobs` and `POST /api/jobs/{id}/cancel` (cancelling stops the
  running ffmpeg and marks the job Cancelled).
- UI: new **Queue** page (nav enabled) listing jobs with status, a live progress
  bar for the running transcode, and cancel; it polls while open. Library cards
  gained an **Enqueue** action that queues the library's eligible files.
- Per-library **move-on-complete**: a library can opt to move a finished output
  to a target folder (with the `AddLibraryMoveOnComplete` migration and a pure,
  unit-tested `MoveTarget` resolver). The original is still never touched; this
  only relocates our own work output, falling back to copy+delete across
  filesystems. Off by default — outputs stay in the work directory as
  `ReadyToReplace`. The library form gained a "Completed output" toggle and a
  target-folder picker.
- Fixed `GET /api/jobs` returning HTTP 500 (the Queue page failed to load):
  SQLite cannot translate an `ORDER BY` over the `DateTimeOffset` `EnqueuedAt`
  column, so the priority/enqueue ordering is now applied client-side after
  materialisation. Extracted into `JobQueries.ListAsync` with a regression test.

### Phase 3: transcode queue (foundation)

- Added the `Job` entity and `JobStatus` state machine (Queued → Probing →
  Transcoding → Verifying → ReadyToReplace → Completed, plus Failed/Cancelled),
  with the `AddJobs` migration and indexes for the scheduler's queries. A job
  never touches the original; it only produces an output under `/work`.
- Added a pure, unit-tested `JobScheduler` that selects which queued jobs to start
  given the running count and global concurrency limit, ordered priority-desc then
  FIFO (enqueue time, then id).
- Added a pure, unit-tested `FfmpegCommandBuilder` that emits an ffmpeg argument
  list (never a shell string): codec→encoder mapping (libx265/libx264/libsvtav1),
  CRF and preset, remux-only (`-c copy`), HDR→SDR tone-map filter, `-map 0`, and
  audio/subtitle passthrough.
- Added a pure, unit-tested `TranscodeSpecResolver` that builds a `TranscodeSpec`
  from a library's resolved rules and a media file (work-root output path, target
  codec/container, and tone-map only when re-encoding an HDR source that the
  library asks to tone-map).
- Added per-library encoder settings (`QualityCrf`, `EncoderPreset`) via the
  `AddLibraryEncoderSettings` migration, surfaced in the library config card.
- Polished the library config card: free-text fields are now dropdowns (target
  codec, container, encoder preset, HDR handling, resolution limit, priority),
  quality is a CRF slider with an "encoder default" toggle, and the form is
  grouped into "Target output" and "Eligibility & queue" sections.
  `GET /api/library-options` now also returns the codec/container/preset vocab.

### Per-library configuration and global queue settings

- Each library can now override how it is optimised, on top of its rule-profile
  preset: target video codec, target container, HDR handling, minimum file size,
  maximum resolution (height), path exclusions, and a queue priority. Overrides
  are resolved by a new pure `RuleResolver` (profile defaults + non-null
  overrides), kept fully unit tested.
- Reworked HDR handling from a boolean into an `HdrHandling` enum
  (`Preserve` / `Exclude` / `TonemapToSdr`); `Exclude` remains the safe default
  for the conservative and compatibility profiles. `RuleSettings` also gained an
  explicit `TargetContainer` (replacing the hard-coded matroska keyword set).
- New `Library` columns (`Priority`, `MinFileSizeBytes`, `MaxHeight`,
  `TargetVideoCodec`, `TargetContainer`, `HdrHandling`, `ExcludePaths`) via the
  `AddLibraryRuleOverrides` migration; all nullable/defaulted, so applying it to
  an existing database is non-destructive.
- `GET /api/candidates` now evaluates each file against its library's resolved
  rules (including overrides). `GET /api/library-options` also returns the HDR
  handling vocabulary.
- New global settings: `GET`/`PUT /api/settings` with `maxConcurrentJobs`
  (default 1), stored via `SettingsStore`. This is the global concurrency limit
  the upcoming transcode queue will honour.
- UI: the Libraries page is now Add-button + expandable cards — each card expands
  to a handling form (preset, target codec/container, HDR, size/resolution
  limits, path exclusions, priority). New global **Settings** page for the
  concurrency limit; the Settings nav item is now enabled.

### Phase 2: candidate rules

- Added a pure, fully unit-tested eligibility engine in `Optimisarr.Core`
  (`CandidateEvaluator`) that decides whether a probed file should be optimised
  under a rule profile — without ever running FFmpeg. Every decision carries a
  human-readable reason, so the UI can always explain why a file is eligible or
  skipped. Checks: no video stream, path exclusions, HDR/Dolby Vision exclusion,
  minimum file size, resolution limit, already-target-codec, and (for
  remux/cleanup) already-clean container.
- Each `RuleProfile` resolves to concrete `RuleSettings` via `RuleProfileDefaults`
  (HEVC/H264/AV1 targets, remux-only has no target codec; conservative profiles
  exclude HDR by default).
- Moved the domain enums `MediaType` and `RuleProfile` from `Optimisarr.Data` to
  `Optimisarr.Core` (`Optimisarr.Core.Domain`) so rules logic owns its vocabulary.
  Stored as strings, so no migration was required.
- Probing now detects HDR/HLG (transfer characteristics) and Dolby Vision (stream
  side data); persisted via the new `MediaFile.IsHdr` column
  (`AddMediaFileIsHdr` migration, non-destructive default `false`).
- New endpoint `GET /api/candidates` (optional `libraryId` filter) backed by
  `CandidateService`, which evaluates each probed file against its library's
  profile. New **Candidates** page in the UI with all/eligible/skipped filters
  and a per-file reason column.

### Continuous integration (Node 24)

- Opted CI into Node 24 for JavaScript-based actions
  (`FORCE_JAVASCRIPT_ACTIONS_TO_NODE24`) ahead of GitHub forcing it on
  2026-06-16, and verified the pipeline passes on Node 24.

### Multiple libraries with per-library rules

- Replaced the single `library.root` setting with a first-class `Library`
  entity: each library has a name, path, media type (Film/Tv/Music/Other) and
  rule profile (ConservativeHevc/CompatibilityH264/ExperimentalAv1/RemuxCleanup),
  so different content can be optimised by different rules. Rule enforcement
  lands in Phase 2; profiles are stored per library now.
- `MediaFile` now belongs to a `Library` (nullable FK, cascade delete). The
  `LibraryId` is nullable so the schema applies to an existing database without
  a foreign-key violation; scans always set it.
- Added the `AddLibraries` migration and an idempotent startup seeder that
  migrates any pre-existing `library.root` into a default library and relinks
  already-discovered files to it.
- New endpoints: `GET /api/libraries`, `POST /api/libraries`,
  `PUT/DELETE /api/libraries/{id}`, `POST /api/libraries/{id}/scan`,
  `POST /api/libraries/scan` (all enabled), `GET /api/library-options`, and
  `GET /api/fs/browse` for directory browsing. `GET /api/media` accepts an
  optional `libraryId` filter.
- Added tests for library-scoped scanning, idempotency, and cascade delete.

### Web UI redesign (yawamf-style sidebar)

- Rebuilt the frontend around a collapsible sidebar shell with dark mode and
  hash-based routing (Tailwind CSS v4 via the Vite plugin).
- Pages: Dashboard, Libraries (add/edit/scan/delete), Inventory (per-library
  filter + probe), Tools. Queue/Verification/Quarantine/Schedule/Settings appear
  as disabled "soon" items to show the roadmap.
- Library paths are chosen with a folder-picker dialog (backed by
  `GET /api/fs/browse`) instead of free-text entry.

### Continuous integration

- Added `.github/workflows/ci.yml`: backend build (`-warnaserror`) and tests,
  frontend `npm run check`, and a Docker image build.
- The Docker job publishes to GHCR as `ghcr.io/jellman86/optimisarr` using the
  built-in `GITHUB_TOKEN` (no PAT required): `dev` -> `:dev`, `main` ->
  `:main` and `:latest`, and `vX.Y.Z` tags -> semver tags. Pull requests build
  the image but never push.
- Fixed the `Dockerfile` to copy `Optimisarr.slnx` (the repo uses the `.slnx`
  solution format); it previously referenced a non-existent `Optimisarr.sln`,
  which would have failed the image build.
- Codified the CI/CD process and image-tagging rules in `CLAUDE.md` (§9).
- Added `curl` to the runtime image so container healthchecks (e.g.
  `GET /api/health`) work out of the box.
- Fixed the container failing to start with `exec: "/entrypoint.sh":
  permission denied`: `entrypoint.sh` was tracked as non-executable, so the
  copied file had no execute bit. Copy it with `--chmod=0755` and mark it
  executable in git.

### Engineering standards

- Added `CLAUDE.md` as the authoritative engineering standard for the repo
  (safety-first, test-driven development, database excellence and idempotency,
  self-documenting code, clean operational UI, definition of done, local
  commands, and project layout).
- Added `AGENTS.md` pointing all agents and contributors to `CLAUDE.md`.

### Phase 1: media discovery and inventory (first slice)

- Switched startup database creation from `EnsureCreated` to EF Core migrations
  (`Database.MigrateAsync`) for versioned, idempotent schema management, and
  added the `InitialCreate` migration.
- Added the `MediaFile` entity and `DbSet` with a unique index on `Path`,
  enum-as-string status, and probe-result columns.
- Added `SettingKeys` and a single configurable library root stored in
  `AppSettings`.
- Added `LibraryScanner` (Core): recursive, settling-aware media discovery with
  extension filtering; pure and unit tested.
- Added `MediaProbeService` (Core): ffprobe JSON inspection via an explicit
  argument list, with a unit-tested parser.
- Added `SettingsStore` and `LibraryInventoryService` (Api) for idempotent scan
  upserts and probe persistence.
- Added endpoints: `GET /api/settings`, `PUT /api/settings/library-root`,
  `POST /api/library/scan`, `GET /api/media`, `POST /api/media/{id}/probe`.
- Added a Library/Inventory panel to the Svelte UI: set library root, scan, view
  discovered media, and probe individual files.
- Added xUnit tests for the scanner and ffprobe parser (6 tests, all passing).

### Project setup

- Created the `Jellman86/optimisarr` GitHub repository.
- Created and pushed the `dev` branch.
- Added initial planning documents:
  - `docs/product-and-architecture.md`
  - `docs/roadmap.md`
- Chose the implementation stack:
  - C# / ASP.NET Core on .NET 10 LTS for the backend and worker host.
  - Svelte 5 + TypeScript + Vite for the frontend.
  - SQLite under `/config` for local state.
  - FFmpeg and ffprobe as external media tools.
  - SignalR reserved for live job and queue updates.
- Installed .NET SDK `10.0.300` locally under `/tmp/dotnet` for this session
  because WSL did not have `dotnet` installed globally.

### Backend scaffold

- Added `Optimisarr.sln`.
- Added .NET 10 projects:
  - `src/Optimisarr.Api`
  - `src/Optimisarr.Core`
  - `src/Optimisarr.Data`
  - `tests/Optimisarr.Tests`
- Added EF Core SQLite package references.
- Added `OptimisarrDbContext` with an initial `AppSetting` table.
- Added startup database creation for `/config/optimisarr.db` or local
  `config/optimisarr.db` outside Docker.
- Replaced template weather endpoint with:
  - `GET /api/health`
  - `GET /api/system/tools`
- Added FFmpeg/ffprobe detection through `ToolDetectionService`.
- Added an empty SignalR `JobsHub` at `/hubs/jobs`.

### Frontend scaffold

- Added Svelte 5 TypeScript app under `web`.
- Replaced the Vite starter page with an Optimisarr status dashboard.
- The dashboard calls:
  - `/api/health`
  - `/api/system/tools`
- Configured Vite to build static assets into
  `src/Optimisarr.Api/wwwroot` so ASP.NET Core can serve the UI.

### Docker scaffold

- Added `.env.example`.
- Added `compose.example.yml` using media-stack style mounts:
  - `/config`
  - `/data`
  - `/work`
  - `/trash`
- Added optional `/dev/dri` mapping for Intel/AMD VAAPI/QSV.
- Documented the NVIDIA Compose GPU reservation block.
- Added a multi-stage Dockerfile:
  - Node 24 builds the Svelte UI.
  - .NET 10 SDK publishes the API.
  - .NET 10 ASP.NET runtime image runs the app.
  - Runtime image installs FFmpeg, ffprobe, gosu, and timezone data.
- Added `docker/entrypoint.sh` with `PUID`, `PGID`, and `UMASK` support.

### Current verification status

- `dotnet build Optimisarr.slnx` succeeds with zero warnings.
- `dotnet test Optimisarr.slnx` is green (6 tests passing).
- `npm run check` is clean (zero errors, zero warnings).
