# Safe replacement and rollback

```text
scan → eligibility → queue → transcode in /work → verify → ready to replace
                                                        │
                                   manual replacement or opt-in auto-replace
                                                        │
original → /trash quarantine → verified output → library path
                                                        │
                                             approve purge or roll back
```

Before the first replacement, Quarantine is empty. Replaced originals appear
there for review and rollback.

**Libraries → Configure → Schedule & replace** asks one question, **After a file
passes its checks**, with three answers. **Replace the original after I press
Replace** is the default. **Replace the original automatically** removes
the manual replacement step for every library type, including already-ready jobs.
**Save optimised files in another folder** never replaces anything and sends
nothing to Quarantine: the original stays in the library and the new file is saved
under a folder outside every library, the working space and Quarantine. Completed
save-elsewhere jobs whose saved output still exists in that target folder show a
side-by-side **Compare files** panel on **Job details**.

Replacing automatically is never the default. Enabling it requires a risk acknowledgement and confirmation,
then **Save**. Misconfigured settings can damage files or lose quality, tracks and
metadata; passing only covers the checks you enabled. Test a small manual batch
and keep an independent backup first.

Replacing automatically preserves originals in Quarantine. It does not approve or purge them.
Approval and retention cleanup still remove rollback ability. Switching the option
off and saving stops new automatic replacements, including jobs still encoding or
preparing to replace. An action already moving files finishes its protected moves.

Screenshots in this page use fabricated dummy media created for documentation.
No copyrighted material is used.

![Quarantine page showing replaced or finished entries, savings, and rollback state](../images/optimisarr-quarantine-main-dark.png)

A clean FFmpeg exit never replaces an original by itself. Optimisarr probes and
verifies the output, including decode health, stream policy, duration, and the
configured saving requirement. Failed jobs leave originals untouched.

Replacement first records a pending rollback path in the database, then
quarantines the original, moves the verified output into its place, and validates
the final path. If the process stops between those steps, startup recovery uses
the pending record to restore the original or finish the already-completed
replacement before queue processing resumes. Same-filesystem paths use atomic
moves (`RENAME_NOREPLACE`); on Linux filesystems that reject `RENAME_NOREPLACE`
with `EINVAL` (such as Unraid `shfs` / FUSE user shares), Optimisarr falls back
to creating a hard link at the destination and removing the old name without
copying data. Verified cross-filesystem copy-plus-delete is allowed by default
(and can be turned off in **Settings → Files & safety**). When the work folder
and library sit on different filesystems and the library folder supports atomic
rename, Optimisarr copies and verifies the output beside the original as a
hidden `.optimisarr-incoming-<job>.partial` file before moving the original,
keeping the library path filled while the copy runs.

The source and candidate must still match the SHA-256 identities that earned the
passing verdict. Both are checked again before replacement and verified after
their moves; after a same-filesystem rename, Optimisarr carries a settled
SHA-256 proof locally when the file's atomic identity, size, and modification
time are unchanged, while a newly staged cross-filesystem copy, any write, a
copy, or a file changed within the last two seconds is still hashed in full.
Historical ready outputs without those identities require a fresh verified attempt;
the upgrade does not invent evidence from an old pass flag or matching file size.
Refusal records a failed **File identity** gate, so the job can be retried normally.

If another file appears at a destination during replacement, recovery preserves it
and the quarantined original. The pending recovery record remains protected from
queue clearing and retention. Inspect the paths and logs before resolving that
conflict; automatic recovery does not overwrite an unidentified file. A partial
remnant whose identity cannot be proven is protected in the same way.

Strict sidecar verification still offloads media probing, decoding and quality
scoring. The server retains database coordination, candidate delivery, file hashing,
replacement and quarantine ownership. These additional full-file hash reads cost
storage I/O; strict sidecar verification does not mean zero server work.

Auto-replace is per-library, disabled by default, and runs only after every
verification gate passes. It does not bypass quarantine or rollback.

## Who checked the file, and what Quarantine is for

A pass means the measurements met your limits. It is only as reliable as the machine that took them:

- **Encoded and checked on this server.** The server ran every check itself.
- **Encoded on a worker, strict verification off.** The server runs the checks again, but accepts the
  worker's VMAF scores when they match the delivered file.
- **Encoded on a worker, strict verification on.** The worker takes every media measurement. The
  server confirms which files the report is about, reads the file size and applies your limits, but
  it does not decode or score the file again.

Strict verification keeps heavy work off the server. In return, you rely on the worker to report
honestly. A faulty or compromised worker could send a bad file with good-looking numbers, and the
hashes would still match, because they show which file was reported on and not whether the report is
true. The report names who took each measurement. See
[what you trust a worker with](../setup/remote-workers.md#what-you-trust-a-worker-with) for the full
list and the trade-offs.

**Quarantine is a recovery window, not another check.** It keeps the original so that you can put it
back. Nothing in Quarantine inspects the replacement again, and a file that has sat there for a month
is no more proven than it was on the first day. The window closes when you approve the entry or when
the number of days in **Keep replaced originals** has passed. After that Optimisarr cannot restore the
original.

If you use workers you do not fully control:

- Set the [admin token](../setup/configuration.md#admin-token) first. Without it, a worker can call
  the server's own controls, including replacement, whatever else you choose below.
- Leave automatic replacement off, and compare the two files before you approve anything.
- Leave **Keep replaced originals** at **Until I approve each one**, its default, so that originals are
  not removed on a timer.
- Use **Only on this server** for libraries where you want every measurement taken here.
- Keep an independent backup.

Under **Soundtrack quality**, the optional **Refuse files that sound too different** applies to retained
re-encoded video audio.
Every supported track/channel/sample must meet your explicit limit; unavailable evidence
blocks replacement. Reporting alone leaves the verdict unchanged, and copied audio uses the
existing retention checks. Sampled evidence does not guarantee unassessed sections or lip-sync.
See [soundtrack controls and limits](../setup/configuration.md#assess-re-encoded-video-soundtracks).
Strict soundtrack assessment requires protocol 14 and full-verification contract 3 and stays on the worker.

**Lock replacing (dry-run)** is global. When it is on in **Settings → Files & safety → Replacement and cleanup**, Optimisarr
still scans, queues, transcodes, and verifies, but replacement and quarantine
purge actions are refused. Verified outputs stop at **Ready to replace** so you
can review the exact work that would have been applied. The timed cleanup may
still remove expired failed outputs from `/work`; it retains their diagnostic
records and never touches an original.

In **Quarantine**, open an entry to use its full-page review with a breadcrumb back to the list.
Compare the original and replacement players, sizes, and verification report, or open the **Job log**
card (**Open log** or **View job details**). Reject a replacement to restore the original or approve it to
allow purge. Once an original is purged, Optimisarr cannot restore it; keep an
independent backup for media that cannot be replaced.

![Full-page Quarantine review with a breadcrumb, original and replacement sizes, synthetic media comparison players, verification, and Job log card](../images/optimisarr-quarantine-review-dark.png)

![Quarantine verification report with passed decode, duration, stream, VMAF, and size checks](../images/optimisarr-quarantine-verification-dark.png)

Rollback stages the optimised file before restoring the quarantined original. If
the restore fails, the optimised file is put back at the library path and the
replacement remains available for another rollback attempt.

## What can be safely cleared

- **Queue → Clear errored** removes failed/cancelled queue entries and any retained
  `/work` outputs, except jobs with a live or pending rollback record; originals are untouched. This also removes their diagnostic rows.
- **Queue → Clear completed** removes completed queue entries only.
- **Queue → Clear pending** removes queued and ready-to-replace work and stops
  running jobs; originals are not touched, but verified outputs are discarded.
- **Quarantine → Clear finished** removes history rows for already purged or
  rolled-back entries; it does not touch active files.
- **Approve** permanently deletes a quarantined original. Do this only after
  reviewing the replacement.

The **Keep replaced originals** setting applies to both quarantined originals and failed
outputs under `/work`. With **For a number of days**, expired files are removed every six
hours, and once at startup. Failed-job reports and FFmpeg logs remain after their scratch
output is deleted. With **Until I approve each one** nothing is deleted on a timer: a failed
output stays until you remove its job. **Clean up now** previews
the eligible files and bytes, then runs the same policy after confirmation. It does
not purge quarantined originals in dry-run mode or remove files inside the retention
window.

Dry-run mode blocks replacement and purge actions. It does not block scanning,
probing, preview, transcoding, verification, retry, or rollback records that
already exist.
