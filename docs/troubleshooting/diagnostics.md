# Troubleshooting

## Start with health and logs

```bash
# Liveness: the web process is responding.
curl http://localhost:8787/api/health

# Readiness: SQLite, required writable paths, FFmpeg, and ffprobe are usable.
curl http://localhost:8787/api/ready
docker compose logs --tail=200 optimisarr
```

`/api/ready` returns a generic `503` (`Service is not ready.`) without internal
paths, tool names, or exception details when Optimisarr cannot safely start work.
Inspect container logs (`docker compose logs`), the admin-protected
`GET /api/setup/readiness` endpoint, or `GET /api/diagnostics` to see which
mount, database check, or required tool failed before placing jobs in the queue.
Docker's health check uses this readiness endpoint.

Use **Settings → System → Tools** to verify the required FFmpeg/ffprobe executables, the optional
`libvmaf` measurement capability, and the actual encoder test result. For a failed job,
open Queue details and read the FFmpeg error and verification report before retrying.
The Queue **Failures** tab and `GET /api/jobs/failures` also include failed preview and personal
quality comparisons. Each sample identifies its job type and returns structured failed verification
checks with the measured detail; closing the comparison removes its media but retains that small
diagnostic row until **Clear errored** is used.

Screenshots in this page use fabricated dummy media created for documentation.
No copyrighted material is used.

![System Tools card showing FFmpeg, VMAF, and ffprobe availability and executable paths](../images/optimisarr-settings-tools-dark.png)

## Job logs and server logs

Every job writes its own readable log file from the moment it is queued, across every attempt on
this server and on protocol 17 sidecars, with nothing to switch on first.

- Open a job from **Queue** (or use **Open log** on a failed job, row menu, or a Quarantine
  review page's **Job log** card) to view its log,
  switch between **All** and **Problems**, search, follow a running job live, **Copy** all matching
  lines, or **Download** as plain text or JSON (`.jsonl`).
- **Sidecar operational logs**: paired Linux, Windows, and macOS sidecars stream their on-device
  operational logs (startup, pairing, capability probes, and runtime events) to the main server
  (`POST /api/workers/log`), stored with automatic rotation, deduplication, secret filtering, and
  retention alongside the server log. View, filter, search, copy, or download any worker's log from
  **Settings → Remote workers** (**Open log**) or **Settings → System → Logging → Worker logs**.
- Turn on **Hide file names** before copying or downloading to replace the job's paths, file names,
  and title and omit FFmpeg file tag lines. The switch applies to the screen, **Copy**, and
  **Download** together, so what you share matches what you see. Still read the log through before
  posting it publicly.
- Configure logging under **Settings → System → Logging** (unless locked by an environment
  variable):
  - **Normal** (default): every step, verification score, size outcome, warning, error, and the
    command and output of any FFmpeg or ffprobe run that fails.
  - **Verbose**: adds every FFmpeg/ffprobe command, FFmpeg output (excluding progress lines),
    probe results, every adaptive quality window measurement, and Optimisarr's debug messages.
    Changing the level applies from the next line, including to running jobs and connected workers.
  - **Log folder**: defaults to `/config/logs` (per-job files in `jobs/job-<id>.jsonl`, non-job
    server logs in `server/`). Cannot overlap a library, work, or quarantine folder. Changing the
    folder moves finished logs across safely while running jobs finish where they started.
  - **Retention**: hourly tidy removes job logs older than **Keep logs for** (default 90 days;
    `0` keeps until the job is deleted) and then the oldest finished logs until total size stays
    under **Use at most** (default 500 MB; 50 MB to 100 GB). Logs for jobs in progress or awaiting
    a decision are never pruned. Each job log is capped at 10 MB (reserving the last 1 MB for steps
    and problems), and server logs roll at 5 × 10 MB.
- **Remote workers**: protocol 17 sidecars spool their own lines on disk (up to 10 MB per job),
  send them in numbered batches while the job runs, and catch up after sleep, a lost connection, or
  a restart for up to 24 hours after the lease ends. Older workers keep working and show the
  server's side of the job with a note to update the worker.
- **Safety and secrets**: logging never slows, alters, or fails a job. If the log folder fills up or
  becomes unwritable, logging falls back to the default folder (or the container log) with a warning
  in Settings while jobs carry on. Stored tokens, API keys, webhook URLs, admin tokens, worker
  credentials, pairing codes, and authorisation headers are stripped before writing on both the
  worker and the server.
- **Support summary**: `GET /api/diagnostics` remains available behind the admin token (when set)
  and reads recent failed job logs from the job log files, falling back to legacy `ProcessLog`
  entries for jobs finished before job logs existed.

![Logging settings showing Normal and Verbose levels, log folder, retention, and server log link](../images/optimisarr-settings-logging-dark.png)

![Job log viewer showing attempts, search, problems filter, and Hide file names switch](../images/optimisarr-job-log-dark.png)

## Common causes

| Symptom | Check |
|---|---|
| `/api/ready` returns `503` | `/api/ready` returns a generic `503` without internal details. Check `docker compose logs`, admin-protected `GET /api/setup/readiness`, or `GET /api/diagnostics` — the cause is usually an unwritable `/config`, `/work`, or `/trash` mount, a database migration/open failure, or missing FFmpeg/ffprobe. Fix readiness before queueing jobs. |
| Library cannot scan | Container path exists below `/data`; PUID/PGID can read it. |
| Replace fails / "cannot write" | The library folder must be writable by PUID/PGID. Optimisarr checks access when you add or save a library and again during scans; check the reported error and the mount ownership. |
| Replace/approve says dry-run mode is enabled | **Lock replacing (dry-run)** is on under **Settings → Files & safety → Replacement and cleanup**. Jobs can still transcode and verify, but originals and quarantined originals are not moved or purged until dry-run is disabled. Expired failed `/work` outputs can still be cleaned because originals are untouched. |
| Jobs do not start | A library's auto-optimise window being closed (its jobs only run in-window), the concurrency limit, activity pause, or free `/work` space. The Queue shows a reason when a backlog is waiting on a window. |
| `/work` keeps growing | Set **Keep replaced originals** to **For a number of days** and save. The panel shows what is currently reclaimable; **Clean up now** runs the same policy after confirmation. The startup/six-hour sweep also removes expired failed outputs while preserving their job reports and logs. Active and ready-to-replace outputs are never removed. |
| GPU mode unavailable | Device mapping/NVIDIA toolkit, group permissions, then Tools test encode. |
| Replacement cannot be atomic | Put `/data`, `/work`, and `/trash` on one filesystem or explicitly allow fallback. |
| No rollback available | Original may have been approved or purged by retention; restore from backup. |
| Config import is rejected | The import validates the whole JSON before writing. Check the listed field errors, especially unsupported settings from a newer build, invalid enum names, and auto-enqueue windows that are not `HH:mm`. |
| UI looks stale after updating the image | Refresh the browser tab first; `index.html` is served no-cache, but an already-open SPA can still be running old JavaScript until it reloads. If it persists, confirm the container was recreated and `docker compose logs --tail=200 optimisarr` shows the new startup. |

## Verification failures

Verification failures mean the original is still in place. Read the Queue detail
sheet before retrying:

- **Duration**, **tail integrity**, or **timestamp integrity** failures usually
  indicate a truncated or malformed output. In a personal quality check, inspect the structured
  failure details: the reference and candidate should describe the same requested sample window.
- **Audio retained**, **subtitle retained**, **A/V sync**, **loudness**, and
  **true peak** failures indicate stream or audio changes outside the configured
  policy. Preview and Personal quality video candidates are exactly trimmed after
  their bounded seek, so a remaining A/V sync failure is not accepted as ordinary
  long-GOP pre-roll.
- **Size reduction** failure means the output was not smaller than the original.
  Either leave the file alone or change the library rules deliberately.
- **VMAF** failures come from the video re-encode quality gate (enabled at the Visually lossless tier
  for new video re-encode libraries and configurable on the library page); image **SSIM/metadata** failures come from the default-on
  image gates. When a gate is enabled, a missing measurement fails closed, but an unmeasured VMAF
  result does not trigger a higher-quality re-encode or immediate automatic exclusion.
- **Source video timeline** means the original's primary audio materially outlasts its picture
  packets. Optimisarr leaves that source untouched and reports the inherited gap separately from an
  output-tail truncation. Subtitle, chapter, data, and attachment timelines do not trigger this
  failure because they may legitimately continue beyond the programme.

Use **Retry** only after changing the underlying cause: preset, hardware mode,
source file, mount access, or verification policy. Use **Exclude** for files you
do not want Optimisarr to offer again.
