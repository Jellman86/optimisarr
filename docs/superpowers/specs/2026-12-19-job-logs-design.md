# Job logs, two logging levels, and the end of diagnostic capture

**Date:** 2026-12-19
**Status:** Draft, awaiting approval

## Why

When a job does something odd, there is no single place to see what happened. The container log
mixes every job together and rotates away. A job keeps FFmpeg output only for some failures. Worker
logs stay on the worker. Diagnostic capture has to be switched on before the job runs, so it is
never on when it is needed, and it leaves out the raw text that explains most problems.

Every job should have one readable log, from its first moment, that can be opened, searched, copied
and downloaded in the web app.

## Goals

- Every job has a log, always, with nothing to switch on first.
- Two levels: **Normal** and **Verbose**. No third mode.
- The log covers the whole job: every attempt, on this server and on workers.
- The log is a file on disk, in a folder the operator can choose.
- Logging is configured in the web app, unless an environment variable sets it.
- Logs clear themselves up.

## Non-goals

- Shipping logs to outside systems, log search across jobs, or alerts.
- Moving the work or quarantine folders into the web app (see "Environment variables").
- Translating log lines. The screens around the log are translated; the lines are English, like the
  container log, so they can be shared when asking for help.

## Anti-goals

- A logging problem must never stop, slow, or change the result of a job.
- A log is never evidence. No verification gate or replacement decision reads it.
- No secrets in a log, at either level.

## Decided with the operator

- Two levels, a file per job, and a log that is always readable in the web app.
- The file is written at both levels, so the screen and the file are the same log.
- An environment variable can set the folder.
- Retention can be configured.
- Each logging setting is changed in the web app unless its environment variable is set.
- Diagnostic capture is removed.

Everything else below is a proposal.

## Approaches considered

1. **One file per job, written as it happens (chosen).** One call records a step in both the job's
   file and the container log. The viewer, the copy button and the download all read the file.
   Costs: file handling, retention and a folder setting.
2. **Database rows.** Easy to query, but it grows the database with bulky text, makes every backup
   larger, and still needs a separate step to produce a file.
3. **Filter the container log by job.** Least work, but it depends on Docker's rotation, has no
   worker lines, and gives no file. Any message that forgets its job number is lost.

## What each level records

| | Normal | Verbose adds |
|---|---|---|
| Steps | Queued, claimed, fetch, quality search, encode, verify, retry, replace, with the machine and encoder | |
| Results | Scores against targets, predicted and final sizes, each check's outcome | Every measured window and sample |
| Problems | Warnings and errors, and the output of an FFmpeg run that failed | |
| Commands | The command of a run that failed | Every FFmpeg and ffprobe command |
| Output | | All FFmpeg output except progress updates, and probe results |

Normal is the default. A change applies from the next line, including to running jobs and workers.

## The file

- `<log folder>/jobs/job-<id>.jsonl`: one JSON object per line with the time, attempt, source
  (server or worker name), level, kind (step, result, command, output), a stable code, the text, and
  optional values. The first line identifies the job.
- A retry adds to the same file. Earlier attempts stay readable.
- If a restored database reuses a job number, the identifying first line will not match. The old file
  is replaced, never added to.
- A half-written last line, for example after a power cut, is ignored when reading.
- Each file is limited to 10 MB. Detailed output stops first, with a line saying so; the last 1 MB is
  kept for steps and problems. This limit is fixed.
- Writing happens away from the job through a bounded queue. If lines are dropped, the log says how many.

Jobs that finished before this change show whatever was captured for them at the time, or say that
they predate job logs. New jobs stop using the old `ProcessLog` column. The column stays, so older
jobs remain readable.

## Server log

Scans, schedules and anything not tied to a job go to `<log folder>/server/`, as well as to the
container log, which does not change. Normal matches what the container log shows today. Verbose adds
Optimisarr's own debug messages. Files roll at 10 MB and at most five are kept, so a noisy server
cannot push out job logs.

## Settings

**Settings → System → Logging:**

| Setting | Default | Environment variable |
|---|---|---|
| Level: Normal or Verbose | Normal | `OPTIMISARR_LOG_LEVEL` |
| Log folder | `logs` inside the config folder (`/config/logs`) | `OPTIMISARR_LOG_DIR` |
| Keep logs for: 1 to 3,650 days, or until the job is deleted | 90 days | `OPTIMISARR_LOG_KEEP_DAYS` (`0` means until deleted) |
| Use at most: 50 MB to 100 GB | 500 MB | `OPTIMISARR_LOG_MAX_MB` |

- A set variable wins. Its control stays visible but locked, showing the value in use and
  "Set by `OPTIMISARR_LOG_DIR`. Change it there and restart." The API refuses a change to a locked
  setting.
- Removing the variable brings back the last value saved in the web app.
- An invalid variable is ignored, with a warning at startup and beside the setting. The control is
  then usable.
- There is always a size limit, because the default folder shares a disk with the database.
- Settings backups include the level and both retention settings, but not the folder, which belongs
  to one machine.

### Environment variables today

No setting has this pattern yet. Today's server variables cover folders (`OPTIMISARR_CONFIG_DIR`,
`OPTIMISARR_WORK_DIR`, `OPTIMISARR_TRASH_DIR`), media tools, the admin token and a test switch, and
none of those appear in Settings. The nearest is the one that disables remote workers, which hides
its setting instead of explaining why. This change gives that setting the same locked control.

The work and quarantine folders stay environment-only. Quarantine holds the originals needed for
rollback, so moving it from a web page is a safety decision of its own.

### Changing the folder

- The folder must be an absolute path that Optimisarr can write to. It cannot be inside, or contain,
  a library or the work or quarantine folders. This applies to the variable too.
- New lines go to the new folder. Finished logs are copied across, checked, then removed from the old
  one. Running jobs finish where they started. Until the move is done, both places are read.
- If the folder is unavailable, logging falls back to the default folder and the app shows a warning.
  If that fails too, jobs carry on, lines go to the container log only, and the log view says why.

## Retention

An hourly tidy removes job logs older than the limit, then the oldest finished logs until the total
is under the size limit. It also removes logs whose job no longer exists. Deleting a job deletes its
log straight away.

It never touches the log of a job that is still in progress or awaiting a decision. It only deletes
files it can recognise by name inside its own `jobs` and `server` folders, and never follows links.

## Log view

- **Open log** appears in Job details, in place of the diagnostic capture section, with a one-line
  summary of attempts and problems. It also appears on failed jobs and in the Queue row menu.
- A dialog, full screen on a phone: **All / Problems** filter, search, **Copy**, and **Download** as
  text or JSON.
- Lines are grouped by attempt, with the machine, encoder and outcome. Scores, sizes and encoder
  names are highlighted. Warnings and errors have a symbol and a word as well as colour, so they work
  in colour-blind mode.
- FFmpeg output is folded under the step that produced it.
- A running job's log follows along. Scrolling up pauses that, with a button to catch up.
- Long logs open at the end, with **Load earlier**.
- **Hide file names** applies to the view, Copy and Download together, so what is shared is what is
  seen. It replaces the job's paths, file names and title, and leaves out FFmpeg's file tag lines. The
  switch says to read the log through before posting it.
- The **server log** opens in the same view from the Logging settings.
- Loading, empty, removed by retention, and unavailable each have their own message.

Copy includes every line that matches the current filter and search, not only those loaded on screen.

## Workers

- The server's check-in and lease replies tell a worker the current level. A worker that hears no
  level is talking to an older server and sends nothing.
- A worker sends its lines in small numbered batches for the job it holds. Repeats are ignored, so a
  retry after a dropped connection cannot duplicate lines.
- Lines wait on the worker's disk until the server confirms them, up to 10 MB a job. After a lost
  connection, sleep or restart, the worker catches up, for up to 24 hours after its lease ends.
- Times are corrected when the worker's clock differs from the server's.
- A worker can only write to the log of a job it holds or recently held. Its text is untrusted: size
  limited, cleaned of secrets again on the server, and always shown as plain text.
- Older workers keep working. Their jobs show the server's side, with a note that this worker needs an
  update to send its own.

The Mac, Windows and Linux workers all need an update.

## Secrets

Every line passes through one filter before it is written. It removes the server's stored tokens, API
keys, webhook addresses and admin token, worker credentials, pairing codes, and anything shaped like
an authorisation header or a secret in a web address. Workers filter their own lines as well.

## Removing diagnostic capture

Removed: the settings panel, banner and Job details section; the capture downloads and endpoints; the
server code that records captures; the journal and "Export local diagnostics" menu in each worker app;
their translations, tests and documentation.

`GET /api/diagnostics`, the support summary, is separate and stays. Its recent failures come from the
job logs.

**Data.** A migration deletes saved captures but leaves the three empty tables. The previous version
reads those tables whenever a worker checks in, so dropping them now would break workers for anyone
who goes back a version. A linked issue covers dropping them in a later release. Deleting captures is
deliberate: the feature that reads them is gone and they were always temporary. The release notes must
say so, so people can download any they want first.

Older workers send diagnostics only when the server asks, so they are unaffected.

## API

- `GET /api/jobs/{id}/log`: keeps its address and plain text. It now covers every job, and takes
  options for JSON, problems only, and hiding file names.
- A paged read for the view, which can ask for lines after a position.
- `GET` and `PUT /api/settings/logging`: each value, where it came from, and its variable.
- A matching read for the server log, and one worker endpoint for sending lines.
- All but the worker endpoint sit behind the admin token when one is set.

## Documentation and packaging

Configuration guide (with one table of every server variable), API reference and `openapi.json`,
troubleshooting, worker guides, Unraid template (an optional log folder), compose examples,
screenshots, changelog, and an issue template that asks for a job log.

## Build order

Three pull requests into `dev`, released together:

1. Server logs, settings, retention and the log view.
2. The three worker apps sending their lines.
3. Removing diagnostic capture from the server, web app and workers.

## How we will know it works

- A job that fails, retries on another machine, and then succeeds reads as one story from its log.
- Verbose switched on during an encode shows more detail from the next line, locally and on a worker.
- A full disk, a read-only folder and a missing mount each leave the job's result unchanged.
- A worker cut off mid-encode delivers its missing lines once, in order.
- Planted tokens never appear in any file, view or download.
- Retention never removes an active job's log or a file it did not create.
- The previous release starts and accepts workers on a database upgraded by this one.

## Left to the builder

Exact codes and wording of lines, batch sizes and timings, how the view keeps long logs responsive,
and how existing server messages are grouped into steps.
