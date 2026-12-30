# Exact-copy journal and claim foundation

> **Historical record (reconciled 2026-12-30):** D3 manual exact-copy quarantine/restore and
> opt-in daily Film/TV exact-copy cleanup have since shipped (`ExactDuplicateEndpoints`,
> `DedupeQuarantineService`, `DedupeCleanupRunner`, `AutoDedupeService`; see
> [`../usage/exact-copies.md`](../usage/exact-copies.md)). The sections below are preserved as the
> dated record of the D3a/D3b safety foundation and concurrency gates.

D3a of [issue #397](https://github.com/Jellman86/optimisarr/issues/397), 11 October 2026.
This is the first safety foundation for D3. Manual exact-copy quarantine and restore are still
unavailable. There is no dedupe mutation endpoint, confirmation button, automatic cleanup or
new filesystem move implementation in this slice.

The [audio/image parity work](adaptive-audio-image-parity.md) this was deferred behind has closed, so
the remaining D3 ownership, preflight and recovery gates tracked in #397 are active again. No file
action is enabled until they pass.

## Durable intent

An additive migration introduces `DedupeActions`, `DedupeActionFiles` and `DedupeFileClaims`.
These are independent of encode replacement records and their automatic retention policy.
Every preparation freezes the keeper and copy paths, library roots, physical identities,
expected full-file hashes, sizes, modification observations and copy restore destinations.
The complete plan has a versioned digest and an explicit `UntilRestored` retention contract.
Quarantine does not imply freed space.

The journal store is mechanical persistence, not an action preflight. Its expected hash can come
from a review snapshot; that hash alone never authorizes a move. The store currently accepts
independent physical-file snapshots only. Linked or overlapping references require the complete
alias adapter before actions can be offered. Valid absolute paths and matching snapshot hashes
are necessary record checks, not proof of storage, permissions, content freshness or ownership.

Preparation and all reservations commit in one SQLite transaction. Repeating an identical
preparation preserves its timestamp and rows. Reusing an action ID with a different plan fails.
Retries cannot reactivate a cancelled action or silently accept missing reservations. Conflicting
paths, identities, destinations, active snapshot jobs and process claims reject preparation.
History has no cascading foreign key to a library or inventory row; deleting either cannot lose
the recorded restore paths. Claims and snapshots prevent deletion of their owning journal.

Only an untouched `Prepared` action can be cancelled. Cancellation records the terminal state
and releases its claims in the same transaction. An action with move intent cannot be dismissed
as an untouched preparation. This store has no completion method that could assert a successful
move or restore without a separately qualified file adapter.

## Shared replacement guards

`FileOperationClaims` acquires the complete key set atomically in a deterministic order. It uses
inventory IDs, canonical paths and known filesystem identities. Two inventory IDs or hard-link
names cannot bypass the physical claim. Failed acquisition claims nothing; disposal is
idempotent. Case folding is conservative on Windows and macOS and can exclude independent
case-sensitive names rather than permit an overlap.

Replacement, rollback and interrupted replacement recovery now use this shared coordinator and
check persisted dedupe reservations. Claims include the source, work output and expected final
path for replacement, and all three recorded paths for rollback/recovery. Existing finalization
capacity and cancellation semantics remain. An unresolved dedupe reservation defers replacement
or rollback without moving either file.

These guards coordinate this server's replacement paths. They do not exclude another process,
an external importer or every queue/worker operation. Completing that wider contract is a
prerequisite for enabling D3 actions, not something this foundation claims to have delivered.

## Restart behaviour

Journal recovery starts after database migration and before queue/background workers.
`Prepared`, `Quarantining` and `Restoring` intents become `NeedsAttention` on restart. They retain
all reservations. A stable `Quarantined` state also retains its reservations. No state transition
is treated as filesystem evidence, and startup never guesses that a file was moved or restored.

Missing reservations are rebuilt from the frozen plan. Unsupported contracts or retention,
changed rollback evidence and conflicting unresolved reservations fail startup instead of
allowing file operations with uncertain protection. Recovery itself creates no media directory,
never moves a file and never releases an unresolved claim. Repeating it is idempotent.

## Tests and limits

Tests own disposable SQLite databases and synthetic files. They cover atomic and reversed-order
claims, a real hard-link alias, duplicate disposal, immutable plan signatures, retries,
conflicts, prepared cancellation, interrupted states, missing-reservation repair, corrupted
contracts/paths, migration reapplication and history surviving inventory/library deletion.
Replacement regressions prove process and durable claims leave originals and outputs intact.

The full Release solution builds with warnings treated as errors and zero warnings on all
three available development hosts. Native backend results:

| Platform | SDK | Result |
| --- | --- | --- |
| Mac, Arm64 | 10.0.302 | 2,981 passed |
| Quark, Linux | 10.0.300 | 2,981 passed |
| Picard, native Windows | 10.0.401 | 2,973 passed, eight existing platform skips |

All 755 backend source/fixture hashes match the tested source archive on Quark and Picard.
The real hard-link claim test passes on all three hosts, including Windows. This proves claim
identity agreement, not Windows link-count or destructive-action qualification. The final source
adds 35 backend cases over D2. Python checks pass 105 tests; documentation links, generated
OpenAPI and Unraid metadata checks pass. Riker's active migration backup and production services
remain untouched. No installed worker, host security policy or media library changed.

These are SSD-backed synthetic fixtures. They do not qualify USB/SMR storage, atomic dedupe moves, permissions, Windows link
counts, fresh action hashes, external-manager reconciliation or a destructive action workflow.
The UI and documentation screenshots are unchanged in D3a.

## D3b first step: transactional job admission

The next concurrency slice checks reservations at the asynchronous persistence boundary for new
active jobs, active status/source/output changes and newly held worker leases. This includes normal,
preview and calibration jobs, retries, local starts and delivered-candidate verification. It opens
SQLite's write transaction before reading reservations and retains it through the job/lease commit.
Preparation uses the same writer. A stale context cannot rely on an old navigation or job source:
the guard checks both pending and current persisted references. Terminal diagnostic updates remain
possible. Reservation and inventory queries are batched rather than repeated for each queued job.

The application injects the live file-identity adapter into its database contexts. Isolated data
consumers without that adapter protect inventory IDs and canonical paths only. The key format is
shared pure Core logic; existing claim digests and the journal contract do not change. Existing
hard-link aliases are covered when their identities are available. This is an application write
guard, not an exclusion mechanism for external writers or arbitrary SQL. New operational paths
must use the guarded asynchronous context and must not bulk-update admission fields.

Enqueue holds the writer across its candidate decision and commit, after fetching network import
activity. Local and delivered-candidate claims hold it across their status check and commit.
Worker claims reuse their existing transaction and skip a reserved candidate. Preview checks
before replacing an earlier preview; calibration checks before source probing and again at job
commit. Candidates show a reservation reason. Interactive admission conflicts return an API conflict
with a fallback explanation; calibration retains its existing unavailable-response contract.

Preparation also checks active job source/output identities, independently held leases and all
paths of pending, rollback-pending or still-retained replacements, including another inventory ID.
This prevents admission against known rollback history; it does not complete cleanup coordination.

New tests use separate contexts sharing a real migrated SQLite database. They race preparation
against new normal/preview/calibration jobs and local/worker/verification claims, check stale
references and worker leases with tracked and untracked jobs, and exercise both commit orders for
real hard links. HTTP tests cover preview, retry, calibration and enqueue refusals. They never
change library content. This slice has no schema, frontend, sidecar or file-action changes.

The final native Release builds have zero warnings: Mac and Quark each pass 3,006 backend tests;
Picard passes 2,998 with the same eight existing Windows platform skips. All 760 backend
source/fixture hashes agree on both remote hosts and the local source. This adds 25 backend cases,
including the pending-inventory and temporary-ID regressions found during review. The Mac final
backend suite uses four managed processors. Browser qualification is recorded separately. No
thresholds or platform skips were changed. Quark passes the complete 325-test Chromium suite,
95 frontend units and zero-warning Svelte checks; all 188 web source/fixture hashes match the
tested archive. Its missing browser libraries were extracted from Fedora RPMs into the disposable
test root using the earlier D2 recipe, without installing system packages.

## D3b second step: retention and delivery finalization

Manual quarantine approval, timed quarantine purge and failed-output retention cleanup now
reserve the SQLite writer, reload current records and acquire shared file claims before the
bounded filesystem mutation. Durable reservations are checked inside that same writer, which
remains held through the record commit. A reserved or busy file is preserved; manual approval
returns its existing unavailable response and timed cleanup skips it. Cleanup previews exclude durable reservations,
so a reservation added after a browser preview invalidates that confirmation. Retained failed
jobs keep their output reference and diagnostics. Leased jobs, unknown active states and
independently held leases protect failed output paths too.

Worker delivery finalization checks the staging file, final destination and current/snapshot
source references before promotion or acceptance cleanup. It retains staging bytes on a conflict,
including a hash-mismatched upload, and leaves the job and lease unchanged. Existing cancellation,
revocation, expiry, assignment and candidate-hash checks still apply. Network transfer and full
candidate hashing happen before the short writer transaction. This is a finalization fence;
it does not yet fence chunk append, initial staging creation or interrupted-transfer cleanup.
Those paths require their own durable coordination before D3 actions can be enabled.

Tests exercise durable ID/path/physical-identity conflicts, shared process claims, stale tracked
replacement state, changed confirmations and retained diagnostics. Separate SQLite contexts and
independent coordinators prove both writer orderings: a committed reservation prevents deletion,
and preparation cannot enter while cleanup holds the writer for its mutation and commit. The
mechanical preparation can record cached evidence after a file vanished; this is deliberately
not fresh action preflight and never performs a move. Delivery tests cover single-shot and
resumable refusals, hash mismatch, retry after a process claim ends and a reservation committed
during streaming without holding a database writer over the network.

The 12 October Release builds have zero warnings on Mac (SDK 10.0.302) and Quark
(SDK 10.0.300), with 3,028 backend tests passing on each. All 762 backend source/fixture
hashes agree between the tested Mac source and Quark. This adds 22 backend cases over D3b1.
Mac passes all 325 Chromium tests, 95 frontend units and zero-warning Svelte checks. Picard
is unreachable over both LAN and Tailscale during this qualification, so this record makes no
new native Windows hardware claim. The required Windows CI remains a separate gate. No UI,
sidecar, schema, installed worker or production-media change is included.

## D3b third step: interactive disposable cleanup

Preview deletion and blind-calibration deletion now acquire the SQLite writer and an exclusive
process cleanup claim before cancellation, recursive deletion or record/session changes. The
writer and claim remain held through the diagnostic record commit. Existing shared file claims
exclude cleanup, and cleanup excludes new claims. Because opaque reservation keys do not prove
that an entire subtree is independent of an absent destination or aliased parent, any unresolved
duplicate intent or durable claim conservatively defers these recursive operations globally.
Unknown action states, incomplete intents and leftover claims also defer cleanup. This does not
qualify selective subtree cleanup or complete physical-reference capture.

Refused interactive cleanup returns `409 work.cleanupDeferred`, preserving files, job state,
output references and calibration sessions. Preview recreation keeps the previous preview when
its cleanup is deferred. Calibration expiration retains blocked sessions and retries on later
sweeps without stopping the background service. Failed diagnostic rows remain after successful
cleanup, with their output references cleared only when scratch removal succeeds. Missing
previews and sessions still return not found.

Tests cover actual HTTP refusals and retries, nested and absent paths, physical-identity-only and
unrelated claims, failed diagnostics, expiration, exclusive-claim contention and cancellation.
Independent SQLite coordinators prove both reservation/recursive-cleanup writer orderings.
This backend slice changes no schema, sidecar or file-action eligibility. Startup disposable
purge, recovery/cancelled outputs, orphan directories and other queue scratch operations are
separate remaining gates; a delayed whole-root purge must never remove newly created work.

The 12 October native Release builds have zero warnings on Mac (SDK 10.0.302) and Quark
(SDK 10.0.300), with all 3,050 backend tests passing on each, including 22 new cases.
All 764 backend and 188 web source/fixture hashes agree. Both hosts pass all 325 Chromium
tests, 95 frontend units and zero-warning Svelte checks. The Mac browser run uses one worker
while unrelated Xcode work is active; Quark uses four workers and task-local Fedora browser
libraries without system package changes. Picard is unavailable and excluded as requested.
Production services, installed workers and the Riker migration backup are unchanged.

## D3b fourth step: deferred startup recovery

Startup cleanup captures a fixed set of disposable, interrupted and cancelled jobs, plus
ownerless numeric scratch directories already older than seven days. Every retry acquires the
SQLite writer and
exclusive recursive cleanup claim before checking durable reservations, current job/source
snapshots, independent held leases and references. Unresolved intents and leftover claims defer
this pass globally, including unrelated reservations. The writer and claim remain held through
filesystem cleanup and the job/diagnostic commit. Database contention or cleanup failure retries
from the queue loop instead of ending the hosted service.

Only captured preview and calibration job trees are removed. Neither disposable root nor a
whole calibration session is swept, so comparisons created during deferral survive, including
new candidates in the same session. A changed or removed captured job is retired from the plan
without changing its files. Captured jobs remain excluded from local dispatch while pending;
other new work can continue. Failed disposable rows retain diagnostics and lose their output
references only after successful scratch removal. Retained calibration diagnostics with no
session or output are retired from later startup plans without inferring a missing tree.
Repeated startup remains a no-op for those rows. Interrupted local work is requeued or failed
at the existing retry limit only after its output is removed; delivered remote candidates return
to awaiting verification with their bytes intact. Cancelled work keeps its reference until
cleanup succeeds. The queue logs deferral once and completion after retry.

Fresh job outputs, media sources, library roots and replacement paths protect overlapping
cleanup targets. Numeric orphan cleanup also preserves queued/active/unknown jobs without
output references and independent held leases. Unknown job types and lease states also
preserve numeric scratch ownership. Changed directory timestamps retire captured
orphans rather than applying an old cleanup plan to newer work. Outside-root paths, unexpected
file/directory types, symlink/reparse trees and locally reserved scratch directories refuse
cleanup. These checks strengthen this bounded startup pass; they do not qualify arbitrary
parent aliases, external filesystem writers, bind mounts or the full D3 reference model.
Unowned preview/calibration trees without a captured job are retained. Other runtime scratch
helpers and streaming upload ownership remain separate gates.

The startup regressions reproduce 17 unsafe cases against the former algorithm, then pass
29 cases covering preserved bytes and rows, retry, diagnostics, fresh same-session candidates,
changed jobs/sources, superseded work excluded from orphan capture, independent lease state,
failed removal, delivered candidates, repeated restart and both SQLite writer orderings. This slice changes no schema, UI, sidecar or file-action eligibility.

The 12 October native Release builds have zero warnings on Mac (SDK 10.0.302) and Quark
(SDK 10.0.300), with all 3,079 backend tests passing on each, including 29 new startup cases.
All 766 backend and 188 web source/fixture hashes agree. Both hosts pass all 325 Chromium
tests, 95 frontend units and zero-warning Svelte checks. Mac uses one browser worker and
Quark uses four, with Fedora browser libraries extracted only into the task directory.
Python (105), OpenAPI, release metadata and Unraid checks pass. Picard remains unavailable
and excluded as requested. Production, installed workers and the Riker backup are unchanged.

## D3b fifth step: bounded staging and completion seals

Worker single-shot and resumable delivery now acquire the SQLite writer, reload current
credentials/lease/job/source and check shared process/durable file reservations immediately
before creating a directory/file or appending a bounded buffer. Each write is at most 1 MiB;
flush and handle close complete inside the fence. Network reads take place outside it. Offsets
are checked again inside the writer, so independent coordinators cannot replay an append.
Source paths/hashes, media ID, worker holder, job and lease attempts, output container and output reference
must still match. A generation fences a superseded request, including its interrupted cleanup.
Reserved staging and diagnostics are preserved. Interrupted resumable writes report the real
file length on the next offset query, including bytes flushed before an interrupted commit.

An additive migration records each lease's upload generation, source/attempt binding, staging
path and optional sealed byte count. The schema rejects partial ownership records and negative
sealed lengths. Existing leases default to no upload record; legacy partials can be adopted
without truncation. A new single-shot generation replaces only unsealed staging under the same
fence. Interrupted single-shot cleanup uses a separate bounded cancellation token, fresh writer
and generation check; failed or reserved cleanup retains its ownership and bytes for retry.

Completion persists a seal before full-file hashing outside the writer. Every append or
single-shot retry observes that seal across coordinators and restarts. Full hashing counts bytes
actually read; acceptance checks the same generation/binding, sealed length, current assignment,
reservations and physical length before promotion. A competing completion cannot mutate a
newer generation or overwrite a different final file. If promotion succeeds but commit fails,
the seal and final bytes remain, and retry hashes that final candidate to finish the same
assignment. Offset queries report the sealed final bytes after promotion, so the real resumable
worker reaches completion instead of trying to append at zero. A hash mismatch clears ownership only after staging removal succeeds. This contract
coordinates application upload operations; it is not exclusion against an external file editor,
unknown parent aliases, arbitrary SQL or every remaining runtime scratch helper.

### Measured design choice

The disposable [study](../../tools/Optimisarr.UploadStudy/Program.cs) compares the actual append
fence with an optimistic durable-owner prototype, using 256 MiB synthetic transfers, three
passes per variant and a concurrent independent SQLite control writer on each host. The
prototype assumes an owner already excludes every other file writer; it does not implement
reservation integration, owner fencing or crash reconciliation and cannot be shipped as measured.
[Raw results](worker-upload-staging-study.json) include every pass and writer latency/sample count.

| Strategy | Mac MiB/s range | Quark MiB/s range | Observation |
| --- | ---: | ---: | --- |
| Guarded 128 KiB | 110-205 | 35-61 | Repeated transactions dominate and control writers can wait over a second. |
| Guarded 1 MiB, no pause | 633-1,751 | 226-515 | Some passes complete before the other writer gets a turn. |
| Guarded 1 MiB, 1 ms pause | 225-408 | 179-256 | Selected: more writer opportunities without a hard latency guarantee. |
| Guarded 1 MiB, 5 ms pause | 68-93 | 100-107 | Extra delay costs throughput without consistently improving maximum wait. |
| Ideal durable owner | 5,367-11,925 | 2,758-3,333 | Faster upper bound with substantially more ownership/recovery work still required. |

The selected pause runs outside transactions/claims and keeps bounded memory and I/O while
avoiding exclusive ownership over a network wait. It is a measured implementation choice,
not a hard fairness or latency guarantee: maximum competing-writer waits were about 304 ms
on Mac and 902 ms on Quark. These are SSD/page-cache fixtures without fsync or real network
traffic. They do not qualify USB/SMR storage, production latency or external-writer exclusion.
SQLite serializes writers across connections, which is the authority used by both preparation
and staging; see [SQLite transactions](https://www.sqlite.org/lang_transaction.html).
File buffering must be flushed/closed within that authority; see
[.NET stream I/O](https://learn.microsoft.com/en-us/dotnet/standard/io/).

The final native Release builds on 12 October have zero warnings. Mac and Quark each pass
3,110 backend tests, including 31 new cases covering reservation/body-read races, independent
coordinator offsets and both writer orderings, cancellation/revocation/reassignment/expiry,
persistent source/holder binding, older attempts, interrupted cleanup/resume, completion seals,
changed lengths, no-overwrite final paths, promotion-before-commit retry and migration
preservation/idempotency/schema constraints. Both hosts pass all 325 Chromium tests, 95 frontend
units and zero-warning Svelte checks. All 770 backend plus two study-tool source/fixture hashes
and 188 web hashes agree. Python (105), OpenAPI, release, documentation and Unraid checks pass.
Picard remains unavailable and excluded as requested. No UI or installed sidecar changed;
production services and the Riker backup are untouched. Required exact-head CI is recorded in
the delivery PR before merge. D3 file actions remain disabled.

## D3b sixth step, part one: operator queue cleanup

Remove, manual Retry, Clear finished and Clear pending now acquire the same conservative
cleanup fence as preview and calibration cleanup before touching scratch files. The caller
owns the SQLite writer from its fresh job/status read through filesystem deletion and the
job transition/commit. A reservation committed by an independent coordinator is observed;
a coordinator arriving during cleanup must wait until that transition commits. In-memory
claims also defer cleanup while another local file operation is active. Unknown intents,
intents without complete claims and leftover claims all fail closed, including unrelated
and absent destinations whose opaque keys cannot establish ancestor safety.

Deferred cleanup retains the job, output path, verification evidence and diagnostics. Bulk
operations remove only successfully cleaned jobs and return the actual cleared count.
Clear pending refreshes jobs in batches of 64 rather than holding the writer for the whole
queue. Manual retry preserves the existing `dedupe.reserved` response for a directly
reserved file, checking it before deleting any candidate.

Cleanup refuses live worker leases and active local encode directories, other jobs' outputs
(including terminal jobs and canonical aliases), held upload staging paths, live replacement
paths, configured library trees and indexed source names. The current source's physical
identity also protects a source reached through a different symlink or hard-link name.
Redirects inside the work root, directory-valued output paths and failed deletions retain
the job. Missing files or missing child directories are safe to retry; outputs outside the
work root are retained when queue history is removed.

Validation on 13 October: 3,172 backend tests and zero-warning builds pass on macOS and
native Quark Linux, including 25 new cases; all five changed code/test files agree across
both hosts. All 325 Chromium tests pass locally. Regression runs reproduced reserved/busy
cleanup, missing parent directories, directory-valued paths and linked-source deletion before
the fixes. Picard is unreachable, so this delivery does not qualify Windows symlink behavior.
Installed services and user media were untouched.

This is a bounded operator-cleanup delivery, **not completion of D3b6 or D3**. The next
part below extends it to stopped-process candidate cleanup. Adaptive samples, verification
references and move-on-completion still require coordination. Cross-disk completion moves
need durable destination/staging/rollback ownership and crash recovery; a long copy must not
simply hold the database writer for its entire duration. Exhaustive physical aliases,
external writers and import/manager coordination remain unqualified. Dedupe file actions
remain disabled, and quality-based keeper recommendations are not introduced here.

## D3b sixth step, part two: stopped-process candidate cleanup

The local queue claim and delivered-candidate claim now return their execution-attempt
number in the transaction that claims the job. Local hardware setup fallback, local and
worker decoder-corruption retry, higher-quality retry, failure cleanup and cancellation
carry that number to their cleanup transaction. Retry also requires the expected output
path and an active transcode/verification state; changed attempts, paths and terminal
states are left alone. A late encoder failure cannot replace an explicit cancellation.

After FFmpeg has exited or been reaped, runtime cleanup uses the same reservation,
source, sharing and recovery guards as operator cleanup. Its enclosing encode-directory
reservation may remain held, but still protects pruning. The filesystem deletion, retry
archive/reset and job transition stay within one SQLite writer. The old unconditional
`DeleteWorkOutput` helper has been removed. No process starts from a deferred retry.

A blocked automatic retry retains the candidate, verdict, hashes, process evidence and
retry budget, and records an actionable failed job for manual retry after the conflict is
resolved. It does not increment the media failure tally or trigger auto-exclusion. An
actual encoder failure still records its real error/log and counts once, even if its
partial output must be retained. Cancellation retains reserved evidence without counting
a media failure. Successful retries still invalidate verified hashes and require every
configured gate to pass again. Duplicate callbacks cannot archive or spend the budget twice.

Native macOS and Quark Linux builds pass with zero warnings and all 3,191 backend tests,
including 19 additional runtime cases. All six changed code/test files agree across hosts.
The tests cover both independent writer orderings, cancellation/claim release, blocked
local/worker decoder and quality retries, source/hash evidence, exactly-once retry budgets,
genuine failure tracking, retained terminal outputs and superseded/cancelled callbacks.
A concurrent Mac validation run hit an existing timing-sensitive VMAF process assertion;
the complete backend suite passes when rerun separately without changing the assertion.
All 325 Chromium tests pass on a separate local port with two workers. The earlier
concurrent browser run had eight UI timing failures; no assertion or timeout was relaxed.
Quark's installed server and sidecar remained healthy with zero restarts; only owned
native test sources/builds were removed after evidence capture.

These are cleanup-boundary guards, not a durable execution lease for every progress/write
callback. Adaptive sample/reference ownership, cross-process encode lifetime, import/manager
coordination, exhaustive aliases and recorded completion moves/recovery remain unqualified.
D3 file actions remain disabled; quality-based keeper recommendations remain planned.

## D3b sixth step, part three: adaptive and disposable reference workspaces

Adaptive output samples and non-retained preview references now use separate, unique
workspaces under their job's expected work root. Creation reserves the SQLite writer and
cleanup guard before creating the folder and an exclusive random ownership marker. It
refuses changed attempts, wrong job roots, configured library trees and redirects inside
the work root. Calibration references intentionally retained for blind comparison keep
their existing paths and panel-owned retention lifecycle.

After each producing process exits or is reaped, the workspace captures each explicit
leaf file's physical identity, length and modification generation. Capture cannot adopt
replacement bytes from a repeated callback, including a name already cleaned once.
Deletion reacquires the writer and the existing reservation/reference guard, checks the
marker and file generation, and rechecks execution attempt, media, library, job type and
calibration ownership. It leaves the main candidate path and diagnostic fields unchanged.
Sample deletion preserves the workspace for the next window. Disposal stops at the first
deferred file rather than multiplying unavailable-writer waits across the search.

There is no recursive runtime workspace deletion. Only captured files may be removed;
unknown files, nested directories, changed markers, new references or changed owners
retain the workspace and produce a diagnostic warning. An empty workspace loses its
marker and is removed non-recursively while the caller still owns the database writer.
Unavailable cleanup services defer best-effort cleanup instead of invalidating a completed
quality measurement. No database schema or migration is introduced.

Verification delegates disposable reference cleanup to an explicit caller owner. Calls
without ownership retain the reference for the caller; they do not use an unsafe fallback.
Partial-reference creation failures are captured before they escape to the enclosing
workspace. Reference paths equal to either input, or resolving to an input's physical
identity, are rejected before FFmpeg starts. Reference cancellation waits for process exit
and drains its captured pipes before returning to cleanup. All existing verification gates
and retained-calibration behavior remain unchanged.

Validation on 13 October: zero-warning builds and all 3,219 backend tests pass on macOS
and native Quark Linux. Twenty-nine ownership/process cases replace the old direct-deletion
helper test, including both independent writer orderings, changed media/type ownership,
foreign content, duplicate callbacks, unavailable cleanup services, partial creation,
reference cancellation and direct/physical input collisions. All six changed code/test files
agree across hosts. Chromium passed 324 cases initially; the single duplicate-review reload
timeout passed its unchanged isolated rerun, completing all 325 cases. No timeout or assertion
was relaxed. Windows workspace/process behavior remains unqualified by this delivery.

These markers and captured metadata are bounded runtime cleanup evidence, **not** a
complete durable action/recovery journal or proof against unmanaged external writers.
Restart does not adopt a leftover marker as fresh action authority. When startup recovery
handles an interrupted normal job, it reclaims that job's own workspaces under its media work
root: the folder name must carry the job id and a 32-hex nonce, the marker must hold the same
nonce, and the folder may contain only plain files. Other jobs' workspaces, unmarked or
mismatched folders, nested folders, links and anything overlapping a library or retained path
are kept. Before this, every restart during a search left that attempt's samples behind. Later startup and
panel cleanup still use their own existing reservation/reference fences. Remaining metric
and source-window helpers, retained-tree ownership, exhaustive aliases, import/manager
coordination, persistent execution lifetime and recorded completion moves still require
qualification. D3 file actions remain disabled; quality-based keeper ranking remains planned.

## D3 action preflight rule

`DedupeActionPreflight` (Core, pure) is the last gate before an exact copy may move. Given the
prepared plan, a fresh observation of every planned file and the library/server context, it
refuses when the plan is invalid; the library is connected to a media manager; storage is not
qualified; the plan breaks the journal's path rules; any file has active work, is missing,
unobserved, a link, hard linked or not classified by the observer as a standalone file (bundle
members and anything unclassifiable), changed in
identity, size or modification time, was not read in full now, or no longer matches the reviewed
hash; two paths are one physical file; or a copy's folder is not writable, its quarantine
destination is occupied, a link or file stands in its path, or the move cannot be shown to stay
on one filesystem. Equal volume identifiers are evidence, not proof: separate bind mounts of one
filesystem share a device yet refuse rename, so the eventual move must be rename-only. Keepers never
move, so only content and identity are judged for them. Every refusal is reported together.

The rule has no filesystem access and enables nothing: no endpoint or mover calls it yet. Links,
hard links, bundles and manager-connected libraries are refused rather than given adapters, and
Windows needs its own observer and link/identity qualification before any action is enabled
there; it is out of scope because the server ships as a Linux container.

## Remaining D3 work, in dependency order

1. Complete cleanup, inventory reconciliation and import/manager ownership coordination after
   transactional job admission and bounded retention/delivery finalization. Fence remaining runtime scratch helpers before their filesystem I/O. Upload staging and
   interrupted-transfer cleanup are fenced as described above. Bounded startup recovery is guarded as described above;
   cleanup of unowned disposable trees still needs qualified ownership. Cover aliases of parent
   directories for absent destinations. Capture every physical alias and all affected references without silently widening the selected scope. Add races between each
   operation and dedupe preparation. No action can become eligible until these tests pass.
2. `DedupeFileObserver` gathers the fresh observations the preflight rule judges (link counts,
   identity, volume, write access, full reads and standalone-file classification) and only reads.
   A hash is reported only when the same file was unchanged, by its change time, across the whole
   read, and the file was last changed more than two seconds earlier. A process writing through an
   already dirtied writable memory mapping can change bytes without moving that time, which no
   metadata check can see. This is a recorded limit, not a gate: it needs such a writer active on a
   media file during the read, and the action only renames a copy into quarantine, where it stays
   restorable and is never purged automatically. Disc structures are refused by
   folder and extension anywhere in the full path; a sidecar beside a copy is left in place and
   restored paths are unaffected. Scope and generation checks, and calling the rule before
   any move, come with the mover.
   Block connected-manager paths, unknown/read-only storage and unsupported bundles. Qualify
   Windows identity and link probing before enabling Windows actions.
3. `DedupeQuarantineService` implements the no-overwrite same-filesystem move and restore behind no
   endpoint. The journal records intent before any move; progress per file is read back from the
   files themselves rather than stored, because a stored step could disagree with the disk. A full
   preflight read precedes the action; keepers are rechecked by identity, size, modification time and
   the change time from that read before each move and after the last, redirected folders are refused
   on both sides of each move, and restore re-reads the file and proves its hash. Any failure or
   cancellation returns what moved. Unmanaged writers racing a check remain out of scope, as above.
   Any enabled media-manager connection refuses the action, because connections are not
   scoped to a library. Tests cover refusal, keeper loss, an occupied restore path and stopping at
   each move; ambiguous files keep their journal and claims.
4. Add concrete media-rich preview and separate confirmation to the current library review:
   keepers, selected copies, destinations, retained bytes and restore rules. Add conflict-safe
   restore and journal attention states. Exercise keyboard, both themes, mobile/wide layouts,
   enlarged text, failed artwork and stale evidence, then run native hardware and container CI.

D3 remains incomplete until these action and recovery gates pass. Broader image, audio and video
matching remains D4 through D6, with the research and keeper strategy requirements in issue #397.
