<script lang="ts">
  import InfoTip from '../components/InfoTip.svelte'
  import LogDialog from '../components/LogDialog.svelte'
  import { tick, untrack } from 'svelte'
  import { flip } from 'svelte/animate'
  import { modal } from '../modal'
  import { motionMs } from '../motion'
  import { followDetailPage } from '../detail-page.svelte'
  import { badgeClass, belowTargetHeading, fullReport, isActive, jobName, jobTitle, statusLabel } from '../job-details'
  import { isWorkingJob } from '../job-presentation'
  import JobDetails from '../components/JobDetails.svelte'
  import WorkingJob from '../components/WorkingJob.svelte'
  import MediaCompare from '../components/MediaCompare.svelte'
  import { api, type BatchFailure, type BulkReplacementResult, type Job, type Library, type QueueStatus } from '../api'
  import { defaultQueueSort, matchesQueueQuery, sortQueueJobs, type QueueFilter, type QueueSort } from '../queue-controls'
  import { formatSize } from '../format'
  import type { JobProgress as Telemetry } from '../realtime'
  import { i18n, t, plural } from '../i18n/i18n.svelte'
  import { jobFailureStory } from '../i18n/jobErrors'
  import { router } from '../stores/ui.svelte'
  import { activity } from '../stores/activity.svelte'
  import { counts as shellStatus } from '../stores/counts.svelte'
  import Icon from '../components/Icon.svelte'
  import OkMark from '../components/OkMark.svelte'
  import Banner from '../components/Banner.svelte'
  import PageHeader from '../components/PageHeader.svelte'
  import TableSkeleton from '../components/TableSkeleton.svelte'
  import FailuresPanel from '../components/FailuresPanel.svelte'
  import Thumbnail from '../components/Thumbnail.svelte'
  import PlaybackHolds from '../components/PlaybackHolds.svelte'
  import BatchResult from '../components/BatchResult.svelte'
  import ConfirmDialog from '../components/ConfirmDialog.svelte'
  import DataTable from '../components/DataTable.svelte'
  import SelectionCheckbox from '../components/SelectionCheckbox.svelte'
  import SelectionToolbar from '../components/SelectionToolbar.svelte'
  import Segmented from '../components/Segmented.svelte'
  import Chip from '../components/Chip.svelte'
  import FilterBar from '../components/FilterBar.svelte'
  import { createSelection } from '../selection.svelte'

  let jobs = $state<Job[]>([])
  let libraries = $state<Library[]>([])
  let queueStatus = $state<QueueStatus | null>(null)
  // Live transcode telemetry keyed by job id, pushed over SignalR between reloads.
  let live = $state<Record<number, Telemetry>>({})
  let error = $state<string | null>(null)
  let loading = $state(true)
  let removingId = $state<number | null>(null)
  let replacingId = $state<number | null>(null)
  let replacingAll = $state(false)
  let replacementTarget = $state<Job | 'all' | null>(null)
  let replacementError = $state<string | null>(null)
  let replacementFailures = $state<BulkReplacementResult['failures']>([])
  const replacementPending = $derived(replacingAll || replacingId !== null)

  function closeReplacement() {
    if (!replacementPending) replacementTarget = null
  }

  function replaceAll() {
    replacementError = null
    replacementFailures = []
    replacementTarget = 'all'
  }

  // Set when the dialog is accepting a failed job below its picture-quality target, not replacing a passed one.
  let acceptingBelowTarget = $state(false)

  function replace(job: Job) {
    replacementError = null
    replacementFailures = []
    acceptingBelowTarget = false
    replacementTarget = job
  }

  function acceptBelowTarget(job: Job) {
    replacementError = null
    replacementFailures = []
    acceptingBelowTarget = true
    replacementTarget = job
  }

  async function confirmReplacement() {
    if (!replacementTarget || replacementPending) return
    replacementError = null
    replacementFailures = []
    if (replacementTarget === 'all') await performReplaceAll()
    else await performReplace(replacementTarget, acceptingBelowTarget)
  }

  let retryingId = $state<number | null>(null)
  let approvingSizeId = $state<number | null>(null)
  let excludingId = $state<number | null>(null)
  let clearingScope = $state<'errored' | 'finished' | null>(null)
  let clearingPending = $state(false)
  let filter = $state<QueueFilter>('all')
  let sortChoice = $state<QueueSort | null>(null)
  let libraryFilter = $state<number | 'all'>('all')
  let searchText = $state('')
  let searchField: HTMLInputElement | undefined = $state()
  const activeSort = $derived<QueueSort>(sortChoice ?? defaultQueueSort(filter))
  // Queue (live work) vs Failures (failed jobs grouped by reason, with the captured ffmpeg log).
  // /queue/failures opens straight onto the Failures tab, so the Dashboard can link to the why.
  let activeTab = $state<'queue' | 'failures'>(router.path === '/queue/failures' ? 'failures' : 'queue')

  // A job's details are its own page. They share this component with the list, so the list keeps its
  // filter, its page and its selection while a job is open.
  const selectedJobId = $derived(Number(router.path.match(/^\/queue\/(\d+)$/)?.[1]) || null)
  let detailHeading: HTMLHeadingElement | undefined = $state()
  const detailPage = followDetailPage({
    openId: () => selectedJobId,
    heading: () => detailHeading,
    opener: id => document.getElementById(`queue-job-${id}`) ?? document.getElementById(`working-job-${id}`),
  })
  $effect(() => {
    const id = selectedJobId
    untrack(() => {
      selectedDetail = null
      detailRequestId++
      error = null
      if (id !== null) ensureDetailLoaded(id)
    })
  })
  // The lane breakdown starts folded to one row of counts so the list leads the page.
  let lanesOpen = $state(false)
  let toolbarHeight = $state(0)
  // The multi-select over the job table. The operator picks rows and acts on them in bulk; the
  // selection survives a change of filter and a change of page, so a large queue can be worked
  // through without losing the rows already picked.
  let selection = createSelection()
  let batchAction = $state<'retry' | 'remove' | null>(null)
  let batchConfirmOpen = $state(false)
  let batchBusy = $state(false)
  let batchOutcome = $state<{ title: string; succeeded: number; failures: BatchFailure[] } | null>(null)
  // The job whose log is open. It can be opened from a row or over the job's details.
  let logJobId = $state<number | null>(null)
  let loadError = $state<string | null>(null)
  let requestId = 0
  let disposed = false
  let progressRevision = 0
  // Whether replacing is locked for every library, and how long a replaced original is kept.
  // Unknown until the settings arrive; the server refuses a replacement under dry-run either way.
  let dryRun = $state(false)
  let retentionDays = $state<number | null>(null)
  // How long a replaced original stays in Quarantine, worded as JobResult says it. Every
  // confirmation shows it, because retention or approval can end the chance to put it back.
  const replaceUndo = $derived(retentionDays === null
    ? i18n.m.jobResult.replace_undo
    : retentionDays === 0
      ? i18n.m.jobResult.replace_undo_kept
      : plural(retentionDays, i18n.m.jobResult.replace_undo_days_one, i18n.m.jobResult.replace_undo_days_other))

  async function loadReplacementSettings() {
    try {
      const settings = await api.settings()
      if (disposed) return
      dryRun = settings.dryRunMode
      retentionDays = settings.replacementQuarantineRetentionDays
    } catch {
      /* The result card then says only what holds whatever the settings are. */
    }
  }
  const progressVersions = new Map<number, number>()

  // Updates arrive over SignalR (jobsChanged + jobProgress). A slow poll is kept
  // only as a safety net and to refresh queue status (free disk, running counts),
  // which is not pushed.
  // A busy queue announces several changes a second (each replacement, lease and finish),
  // and each used to fetch the whole list. The first change refreshes at once (keeping reconnects
  // and single transitions immediate); changes arriving together or while a refresh is in flight
  // share one trailing refresh, and the safety poll skips a beat while a refresh is on its way.
  const CHANGE_SETTLE_MS = 1000
  let changeTimer: ReturnType<typeof setTimeout> | null = null
  let lastChangeLoadAt = -Infinity
  let reloadQueued = false
  let loadsInFlight = 0
  function loadSoon() {
    if (loadsInFlight > 0) {
      reloadQueued = true
      return
    }
    const elapsed = Date.now() - lastChangeLoadAt
    if (elapsed >= CHANGE_SETTLE_MS) {
      lastChangeLoadAt = Date.now()
      void load()
      return
    }
    if (changeTimer !== null) return
    changeTimer = setTimeout(() => {
      changeTimer = null
      if (loadsInFlight > 0) {
        reloadQueued = true
        return
      }
      lastChangeLoadAt = Date.now()
      void load()
    }, CHANGE_SETTLE_MS - elapsed)
  }

  $effect(() => {
    // The settings decide whether a toolbar button carries a reason beside it, so the first list
    // waits for both rather than moving when the second arrives.
    void Promise.all([loadReplacementSettings(), load()]).then(() => { if (!disposed) loading = false })
    void api.libraries().then(list => { if (!disposed) libraries = list }, () => {})
    const unsubscribe = activity.subscribe({
      onChanged: loadSoon,
      onProgress: applyProgress,
    })
    const timer = setInterval(() => {
      if (document.hidden || loadsInFlight > 0) return
      // When SignalR is live, job list transitions arrive via onChanged; only poll queueStatus
      // (free disk, playback holds) on the timer instead of re-fetching the entire job history.
      if (activity.connectionStatus === 'live') void loadStatusOnly()
      else void load()
    }, 10000)
    return () => {
      disposed = true
      requestId++
      detailRequestId++
      clearInterval(timer)
      if (changeTimer !== null) clearTimeout(changeTimer)
      unsubscribe()
    }
  })

  // The status strip pauses and resumes the queue from any page; follow it at once rather than
  // on the next poll, so the paused banner below never contradicts the strip above.
  let seenRevision = shellStatus.revision
  $effect(() => {
    if (shellStatus.revision !== seenRevision) {
      seenRevision = shellStatus.revision
      void load()
    }
  })

  function applyProgress(progress: Telemetry) {
    progressVersions.set(progress.jobId, ++progressRevision)
    live[progress.jobId] = progress
    const job = jobs.find((j) => j.id === progress.jobId)
    if (job) job.progress = progress.progress
  }

  async function loadStatusOnly() {
    try {
      const nextStatus = await api.queueStatus()
      if (!disposed) queueStatus = nextStatus
    } catch {
      // Status is best-effort; SignalR events or the next tick reconcile.
    }
  }

  async function load() {
    if (changeTimer !== null) {
      clearTimeout(changeTimer)
      changeTimer = null
    }
    reloadQueued = false
    const request = ++requestId
    const startedAtRevision = progressRevision
    loadsInFlight++
    try {
      const [nextJobs, nextStatus] = await Promise.all([api.jobs(), api.queueStatus()])
      if (request !== requestId || disposed) return
      const currentJobs = new Map(jobs.map(job => [job.id, job]))
      for (const nextJob of nextJobs) {
        const current = currentJobs.get(nextJob.id)
        const sameStage = current?.status === nextJob.status && current?.remoteStage === nextJob.remoteStage
        // A poll started before a live update must not rewind it. A new stage,
        // however, owns its own progress and must be allowed to start from zero.
        if (current && sameStage && isWorkingJob(nextJob) && (progressVersions.get(nextJob.id) ?? 0) > startedAtRevision) {
          nextJob.progress = current.progress
        }
        if (!sameStage) delete live[nextJob.id]
      }
      jobs = nextJobs
      queueStatus = nextStatus
      // Drop stale telemetry for jobs that are no longer encoding, here or on a worker.
      const transcoding = new Set(nextJobs.filter((j) => j.status === 'Transcoding' || (j.status === 'Leased' && j.remoteStage === 'Encoding')).map((j) => j.id))
      for (const id of Object.keys(live)) {
        if (!transcoding.has(Number(id))) delete live[Number(id)]
      }
      const present = new Set(nextJobs.map(job => job.id))
      for (const id of progressVersions.keys()) if (!present.has(id)) progressVersions.delete(id)
      loadError = null
      if (selectedJobId !== null) ensureDetailLoaded(selectedJobId)
    } catch (err) {
      if (request === requestId && !disposed) loadError = err instanceof Error ? err.message : i18n.m.queue.error_load
    } finally {
      loadsInFlight--
      if (reloadQueued && loadsInFlight === 0 && !disposed) {
        reloadQueued = false
        loadSoon()
      }
    }
  }

  // The list leaves out the report, arguments and attempt history of waiting, finished and
  // cancelled jobs; the open details read them for their one job. Without an answer the row's own
  // fields stay, and a newer list state (such as a retried job) never blends with an older detail.
  const LIGHT_STATUSES = new Set(['Queued', 'Completed', 'Cancelled'])
  let selectedDetail = $state<Job | null>(null)
  let detailRequestId = 0

  function detailMatchesRow(detail: Job | null, row: Job): detail is Job {
    return detail !== null
      && detail.id === row.id
      && detail.status === row.status
      && detail.executionAttempt === row.executionAttempt
      && detail.finishedAt === row.finishedAt
      && detail.verifiedAt === row.verifiedAt
  }

  function ensureDetailLoaded(id: number) {
    const row = jobs.find(job => job.id === id)
    if (!row || !LIGHT_STATUSES.has(row.status)) {
      selectedDetail = null
      detailRequestId++
      return
    }
    if (detailMatchesRow(selectedDetail, row)) return
    void loadDetail(id)
  }

  async function loadDetail(id: number) {
    const request = ++detailRequestId
    try {
      const detail = await api.job(id)
      if (request === detailRequestId && selectedJobId === id && !disposed) selectedDetail = detail
    } catch {
      // The details still show everything the list row carries.
    }
  }

  // The endpoint returns the exact suspension outcome so unsupported/partial states stay honest.
  async function stopAndRemove(job: Job) {
    if (!confirm(t(i18n.m.queue.confirm_remove, { name: jobName(job) }))) return
    removingId = job.id
    try {
      if (isActive(job.status)) await api.cancelJob(job.id)
      await api.removeJob(job.id)
      if (selectedJobId === job.id) router.replace('/queue')
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_remove
    } finally {
      removingId = null
    }
  }

  function isInProgress(status: string) {
    return isActive(status) && status !== 'ReadyToReplace' && status !== 'AwaitingSizeReview'
  }

  async function approveSizePreflight(job: Job) {
    if (!confirm(t(i18n.m.queue.confirm_encode_anyway, { name: jobName(job) }))) return
    approvingSizeId = job.id
    try {
      await api.approveSizePreflight(job.id)
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_approve_size
    } finally {
      approvingSizeId = null
    }
  }

  async function retry(job: Job, higherQuality = false) {
    retryingId = job.id
    try {
      await api.retryJob(job.id, higherQuality)
      if (selectedJobId === job.id) {
        selectedDetail = null
        detailRequestId++
      }
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_retry
    } finally {
      retryingId = null
    }
  }

  async function exclude(job: Job) {
    if (!confirm(t(i18n.m.queue.confirm_exclude, { name: jobName(job) }))) return
    excludingId = job.id
    try {
      await api.excludeFile(job.mediaFileId)
      if (selectedJobId === job.id) router.replace('/queue')
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_exclude
    } finally {
      excludingId = null
    }
  }

  async function clear(scope: 'errored' | 'finished') {
    clearingScope = scope
    try {
      await api.clearJobs(scope)
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_clear
    } finally {
      clearingScope = null
    }
  }

  // Reset the pending queue (e.g. after a rules change): removes queued, size-held and ready-to-replace
  // jobs and cancels anything in flight. No original is touched — ready-to-replace outputs are
  // verified-but-not-applied, so only recomputable work is discarded.
  async function clearPending() {
    const warning = plural(
      pendingCount,
      i18n.m.queue.confirm_clear_pending_one,
      i18n.m.queue.confirm_clear_pending_other,
      pendingCount.toLocaleString(),
    ) + (counts.review > 0 ? `\n\n${t(i18n.m.queue.clear_review_included, { count: counts.review })}` : '')
    if (!confirm(warning)) return
    clearingPending = true
    try {
      await api.clearPendingJobs()
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_clear_queue
    } finally {
      clearingPending = false
    }
  }

  function matchesFilter(job: Job): boolean {
    switch (filter) {
      // Each filter is one status bucket, so the counts never overlap: work still moving, work
      // waiting on a decision, and finished outcomes.
      case 'active': return isInProgress(job.status)
      case 'review': return job.status === 'AwaitingSizeReview'
      case 'ready': return job.status === 'ReadyToReplace'
      case 'completed': return job.status === 'Completed'
      case 'failed': return job.status === 'Failed'
      default: return true
    }
  }

  let processingJobs = $derived(jobs.filter(isWorkingJob))
  // Pin the lead by identity; small progress updates must not reorder cards under the pointer.
  let leadId = $state<number | null>(null)
  $effect(() => { if (!processingJobs.some(job => job.id === leadId)) leadId = processingJobs[0]?.id ?? null })
  let leadJob = $derived(processingJobs.find(job => job.id === leadId) ?? processingJobs[0] ?? null)
  let remainingJobs = $derived(jobs.filter(job => !isWorkingJob(job)))
  let scopedJobs = $derived(remainingJobs.filter(job =>
    (libraryFilter === 'all' || job.libraryId === libraryFilter) && matchesQueueQuery(job, searchText),
  ))
  let failedCount = $derived(jobs.filter(job => job.status === 'Failed').length)
  // What "Clear errored" really removes: the server clears failed and cancelled jobs, except
  // those still holding a rollback, so the button is shown and counted from the same rows.
  let erroredClearable = $derived(jobs.filter(job => (job.status === 'Failed' || job.status === 'Cancelled') && job.clearable).length)
  let counts = $derived({
    all: scopedJobs.length,
    active: scopedJobs.filter(job => isInProgress(job.status)).length,
    review: scopedJobs.filter(job => job.status === 'AwaitingSizeReview').length,
    ready: scopedJobs.filter(job => job.status === 'ReadyToReplace').length,
    completed: scopedJobs.filter(job => job.status === 'Completed').length,
    failed: scopedJobs.filter(job => job.status === 'Failed').length,
  })
  let visibleJobs = $derived(sortQueueJobs(scopedJobs.filter(matchesFilter), activeSort))
  let hasActiveSearchOrLibrary = $derived(libraryFilter !== 'all' || searchText.trim().length > 0)

  // Render the table one page at a time so a large queue (thousands of jobs) stays responsive; the
  // chips above still count the whole set. The page is clamped, so it stays valid as jobs change.
  const QUEUE_PAGE_SIZE = 100
  let queuePage = $state(1)
  let queuePageCount = $derived(Math.max(1, Math.ceil(visibleJobs.length / QUEUE_PAGE_SIZE)))
  let queuePageStart = $derived((Math.min(queuePage, queuePageCount) - 1) * QUEUE_PAGE_SIZE)
  let pagedJobs = $derived(visibleJobs.slice(queuePageStart, queuePageStart + QUEUE_PAGE_SIZE))

  // The bulk actions work on the rows the operator picked. A range is chosen over the rows on
  // screen; "select all" covers every row the current filter shows, pages included.
  let filteredJobIds = $derived(visibleJobs.map((job) => job.id))
  let pagedJobIds = $derived(pagedJobs.map((job) => job.id))
  // Every picked job, not only the ones the current filter shows: a selection survives a change
  // of filter, so the actions have to account for the rows that are no longer on screen.
  let selectedJobs = $derived(jobs.filter((job) => selection.isSelected(job.id)))
  // Only a failed or cancelled job can be retried, so a retry covers that part of the selection.
  // The confirmation says so before anything is sent, and the jobs that cannot be retried keep
  // their place in the selection.
  let retryableJobIds = $derived(
    selectedJobs.filter((job) => job.status === 'Failed' || job.status === 'Cancelled').map((job) => job.id),
  )
  // A job the server still counts as active cannot be removed as it stands: the batch has to be
  // told to stop those first, and the operator is told how many rows that will be.
  let selectedActive = $derived(selectedJobs.filter((job) => isActive(job.status)).length)

  function toggleJobSelection(jobId: number, extend: boolean) {
    selection.toggle(jobId, pagedJobIds, extend)
  }

  function toggleSelectAllJobs() {
    if (selection.isEverySelected(filteredJobIds)) selection.remove(filteredJobIds)
    else selection.selectAll(filteredJobIds)
  }

  function askBatch(action: 'retry' | 'remove') {
    batchAction = action
    batchConfirmOpen = true
  }

  async function runBatch() {
    if (!batchAction || batchBusy || selection.isEmpty) return
    const action = batchAction
    batchBusy = true
    try {
      const result = action === 'retry'
        ? await api.batchRetryJobs(retryableJobIds)
        // Only an active job is stopped when the operator is told it will be. Everything else
        // is removed as it stands, and a job that became active meanwhile is refused.
        : await api.batchRemoveJobs(selection.ids, selectedActive > 0)
      batchOutcome = {
        title: action === 'retry' ? i18n.m.queue.batch_result_retry : i18n.m.queue.batch_result_remove,
        succeeded: result.succeeded.length,
        failures: result.failures,
      }
      // The rows that were handled leave the selection; the ones that were refused stay picked,
      // so the operator can act on them again.
      selection.remove(result.succeeded)
      await load()
    } catch (err) {
      error = err instanceof Error ? err.message : i18n.m.queue.error_retry
    } finally {
      batchBusy = false
      batchAction = null
      batchConfirmOpen = false
    }
  }

  function selectFilter(key: QueueFilter) {
    filter = key
    // Reset explicit sort on tab switch so Completed/Failed land on newest-finished and Active/All on queue order.
    sortChoice = null
    queuePage = 1
  }

  function selectSort(event: Event) {
    sortChoice = (event.currentTarget as HTMLSelectElement).value as QueueSort
    queuePage = 1
  }

  function selectLibrary(event: Event) {
    const raw = (event.currentTarget as HTMLSelectElement).value
    libraryFilter = raw === 'all' ? 'all' : Number(raw)
    queuePage = 1
  }

  function updateSearch(event: Event) {
    searchText = (event.currentTarget as HTMLInputElement).value
    queuePage = 1
  }

  function clearSearch() {
    searchText = ''
    queuePage = 1
    searchField?.focus()
  }

  function searchKey(event: KeyboardEvent) {
    if (event.key !== 'Escape' || searchText === '') return
    event.preventDefault()
    clearSearch()
  }

  function clearQueueFilters() {
    searchText = ''
    libraryFilter = 'all'
    filter = 'all'
    sortChoice = null
    queuePage = 1
  }

  // The Queue and the Failures tab show different sets of rows, so a pick made on one does not
  // belong to the other: leaving a tab drops the selection instead of carrying rows the
  // operator never saw into a list that is not showing them. Keeping the URL in step lets
  // Quick Jump and `g q` reach the chosen tab from either side.
  $effect(() => {
    const routeTab = router.path === '/queue/failures' ? 'failures' : 'queue'
    if (routeTab !== activeTab) {
      activeTab = routeTab
      selection.clear()
    }
  })

  function selectTab(tab: 'queue' | 'failures') {
    if (tab === activeTab) return
    activeTab = tab
    selection.clear()
    router.go(tab === 'failures' ? '/queue/failures' : '/queue')
  }

  async function showSizeReviews() {
    selectFilter('review')
    await tick()
    const heading = document.getElementById('queue-list-title')
    heading?.focus({ preventScroll: true })
    heading?.scrollIntoView({ block: 'start' })
  }

  function goToQueuePage(next: number) {
    queuePage = Math.max(1, Math.min(next, queuePageCount))
  }

  let selectedJob = $derived.by(() => {
    const row = jobs.find(job => job.id === selectedJobId)
    if (!row) return null
    if (!LIGHT_STATUSES.has(row.status)) return row
    const detail = detailMatchesRow(selectedDetail, row) ? selectedDetail : null
    if (!detail) return row
    // The row stays the authority on status and progress; the details only fill what it leaves out.
    return {
      ...row,
      verificationReportJson: row.verificationReportJson ?? detail.verificationReportJson,
      ffmpegArguments: row.ffmpegArguments ?? detail.ffmpegArguments,
      attemptHistoryJson: row.attemptHistoryJson ?? detail.attemptHistoryJson,
      perceptualSearchJson: row.perceptualSearchJson ?? detail.perceptualSearchJson,
      soundtrackSearchJson: row.soundtrackSearchJson ?? detail.soundtrackSearchJson,
      savedElsewhereOutput: row.savedElsewhereOutput || detail.savedElsewhereOutput,
    }
  })

  const busyWithSelected = $derived(selectedJobId === null ? null
    : approvingSizeId === selectedJobId ? 'approving' : retryingId === selectedJobId ? 'retrying'
    : excludingId === selectedJobId ? 'excluding' : removingId === selectedJobId ? 'removing'
    : replacingId === selectedJobId ? 'replacing' : null)
  function withSelected(act: (job: Job) => void) {
    if (selectedJob) act(selectedJob)
  }

  let logJob = $derived(jobs.find(job => job.id === logJobId) ?? null)

  let queuedCount = $derived(jobs.filter(job => job.status === 'Queued').length)
  const LANE_LABELS = $derived({ Video: i18n.m.queue.lane_video, NonVideo: i18n.m.queue.lane_nonvideo, Evidence: i18n.m.queue.lane_evidence, Finalization: i18n.m.queue.lane_finalization, Workers: i18n.m.queue.lane_workers })
  function laneLabel(lane: 'Video' | 'NonVideo' | 'Evidence' | 'Finalization' | 'Workers'): string { return LANE_LABELS[lane] }
  async function performReplaceAll() {
    replacingAll = true
    try {
      const result = await api.replaceReadyJobs()
      replacementFailures = result.failures
      await load()
      if (result.failures.length > 0) {
        replacementError = t(i18n.m.queue.bulk_replace_failed, { count: result.failures.length.toLocaleString() })
      } else {
        replacementTarget = null
        if (result.replaced > 0) router.go('/quarantine')
      }
    } catch (err) {
      replacementError = err instanceof Error ? err.message : i18n.m.queue.error_replace_all
    } finally {
      replacingAll = false
    }
  }

  async function performReplace(job: Job, belowTarget = false) {
    replacingId = job.id
    try {
      if (belowTarget) await api.acceptJobBelowTarget(job.id, job.executionAttempt ?? 0)
      else await api.replaceFromJob(job.id)
      await load()
      replacementTarget = null
      router.go('/quarantine')
    } catch (err) {
      replacementError = err instanceof Error ? err.message : belowTarget ? i18n.m.queue.error_accept : i18n.m.queue.error_replace
    } finally {
      replacingId = null
    }
  }

  let activeCount = $derived(jobs.filter((j) => isActive(j.status)).length)
  let readyToReplaceCount = $derived(
    jobs.filter((job) => job.status === 'ReadyToReplace' && job.verificationPassed === true).length,
  )
  // Two clear buckets: finished = completed; errored = failed or cancelled.
  let finishedClearable = $derived(jobs.filter((j) => j.status === 'Completed' && j.clearable).length)
  let finishedProtected = $derived(jobs.filter((j) => j.status === 'Completed' && !j.clearable).length)
  // Pending = not-yet-applied work that a reset can safely discard (queued + verified-but-unreplaced).
  let pendingCount = $derived(jobs.filter((j) => j.status === 'Queued' || j.status === 'ReadyToReplace' || j.status === 'AwaitingSizeReview').length)
</script>

{#if selectedJobId !== null}
  <JobDetails job={selectedJob} {loading} error={error ?? (selectedJob ? null : loadError)} queue={queueStatus} telemetry={live[selectedJobId]} {dryRun} {retentionDays}
    busy={busyWithSelected} replaceBlocked={replacingAll || replacingId !== null} bind:headingEl={detailHeading}
    onapprove={() => withSelected(approveSizePreflight)} onretry={higher => withSelected(job => retry(job, higher))}
    onexclude={() => withSelected(exclude)} onremove={() => withSelected(stopAndRemove)}
    onreplace={() => withSelected(replace)} onaccept={() => withSelected(acceptBelowTarget)}
    onunlocked={() => (dryRun = false)} onlog={() => (logJobId = selectedJobId)} />
{:else}
<div class="queue-layout">
  <PageHeader title={i18n.m.nav.queue} subtitle={i18n.m.queue.subtitle}>
    {#snippet actions()}
      <Segmented label={i18n.m.queue.view_label} value={activeTab} onselect={selectTab} items={[
        { value: 'queue', label: i18n.m.nav.queue, count: activeCount > 0 ? activeCount : undefined },
        { value: 'failures', label: i18n.m.queue.tab_failures, count: failedCount > 0 ? failedCount : undefined },
      ]} />
    {/snippet}
  </PageHeader>
  {#if activeTab === 'queue' && (activity.connectionStatus === 'reconnecting' || activity.connectionStatus === 'polling')}
    <p class="mb-3 text-caption text-ink-3" role="status">{i18n.m.common.live_updates_paused}</p>
  {/if}
  {#if activeTab === 'failures'}
    <FailuresPanel />
  {:else if loading}
    <!-- Alerts and working jobs sit above the list, so drawing the list first would push it down. -->
    <TableSkeleton density="compact" />
  {:else}
    {#if counts.review > 0}
      <button class="queue-review-alert card tone-warn focus-ring" onclick={showSizeReviews} aria-controls="queue-list">
        <Icon name="warning" />
        <span><strong>{i18n.m.queue.filter_review} · {counts.review}</strong><small>{i18n.m.queue.size_review_detail}</small></span>
        <Icon name="arrow-right" />
      </button>
    {/if}
    {#if loadError}<Banner kind="error" class="mb-4">{loadError}<button class="btn ml-3" onclick={load}>{i18n.m.setup.retry}</button></Banner>{/if}
    {#if error}<Banner kind="error" class="mb-4">{error}</Banner>{/if}
    {#if queueStatus?.manuallyPaused}
  <!-- The manual pause suspends running encodes, unlike the automatic gates below, which let
       them finish — so it gets its own banner rather than the dispatch_paused wording. The
       reason from the backend states exactly what pausing did on this platform. -->
  <div class="card tone-warn mb-4 flex flex-wrap items-center gap-2 p-3 text-sm">
    <Icon name="pause" class="h-4 w-4 shrink-0" />
    <span>
      {queueStatus.blockedReason}{#if queueStatus.manualPauseMode === 'suspended'}{' '}{i18n.m.queue.paused_manually_hint}{/if}
    </span>
  </div>
{:else if queueStatus && !queueStatus.canStart}
  <div class="card tone-warn mb-4 p-3 text-sm">
    {#if queueStatus.playbackHolds?.length}
      <p class="font-semibold">{i18n.m.queue.playback_waiting_title}</p>
      <p class="mt-0.5 text-xs">{i18n.m.queue.playback_waiting_hint}</p>
    {:else}
      {t(i18n.m.queue.dispatch_paused, { reason: (queueStatus.blockedReason ?? '').replace(/\.$/, '') })}
    {/if}
    <PlaybackHolds holds={queueStatus.playbackHolds ?? []} />
  </div>
{:else if queueStatus?.waitingReason}
  <div class="card tone-warn mb-4 p-3 text-sm">
    {t(i18n.m.queue.waiting_window, { reason: queueStatus.waitingReason })}
  </div>
{/if}

    {#if queueStatus?.workloadLanes?.length && (activeCount > 0 || queuedCount > 0)}
      {@const lanes = queueStatus.workloadLanes.filter(lane => lane.lane !== 'Finalization' || lane.active > 0 || lane.waiting > 0)}
      {#if lanes.length > 0}
      <!-- One row of counts, so the list stays high on the screen; the disclosure says what is
           waiting in each lane and why, for when the counts are not enough. -->
      <section class="mb-3" aria-label={i18n.m.queue.lanes_title}>
        <div class="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1.5">
          <button type="button" class="btn btn-sm btn-ghost -ml-2.5 font-semibold text-ink-2" aria-expanded={lanesOpen} aria-controls={lanesOpen ? 'queue-lane-details' : undefined} onclick={() => (lanesOpen = !lanesOpen)}><Icon name="chevron" class="h-3.5 w-3.5 transition-transform motion-reduce:transition-none {lanesOpen ? '' : '-rotate-90'}" />{i18n.m.queue.lanes_title}</button>
          <ul class="flex min-w-0 flex-wrap items-center gap-1.5">
            {#each lanes as lane (lane.lane)}
              <li class="min-w-0"><Chip><span>{laneLabel(lane.lane)}</span><strong class="shrink-0 font-semibold tabular-nums text-ink">{lane.active} / {lane.capacity}</strong>{#if lane.waiting > 0}<span aria-hidden="true">·</span><span class="shrink-0 font-semibold tabular-nums text-ink">{t(i18n.m.queue.lane_waiting, { count: lane.waiting })}</span>{/if}</Chip></li>
            {/each}
          </ul>
        </div>
        {#if lanesOpen}
          <div id="queue-lane-details" class="card mt-2 grid gap-3 p-4">
            <p class="text-caption text-ink-3">{i18n.m.queue.lanes_hint}</p>
            <dl class="grid grid-cols-[repeat(auto-fit,minmax(min(100%,14rem),1fr))] gap-x-6 gap-y-3">
              {#each lanes as lane (lane.lane)}
                <div class="min-w-0">
                  <dt class="flex items-baseline justify-between gap-2 text-label font-semibold text-ink-2"><span class="min-w-0">{laneLabel(lane.lane)}</span><span class="flex-none tabular-nums text-ink">{lane.active} / {lane.capacity}</span></dt>
                  <dd class="mt-0.5 text-caption text-ink-3">{t(i18n.m.queue.lane_waiting, { count: lane.waiting })}</dd>
                  {#if lane.reason && lane.waiting > 0}<dd class="mt-1 text-caption text-ink-2 [overflow-wrap:anywhere]">{lane.reason}</dd>{/if}
                </div>
              {/each}
            </dl>
          </div>
        {/if}
      </section>
      {/if}
    {/if}


    {#if leadJob}
      <section class="grid gap-2" aria-label={i18n.m.queue.working_now}>
        <div class="flex items-baseline gap-2 text-caption"><h2 class="font-semibold text-ink-2">{i18n.m.queue.working_now}</h2><span class="text-ink-3">{processingJobs.length}</span></div>
        <WorkingJob job={leadJob} queue={queueStatus} telemetry={live[leadJob.id]} onopen={() => detailPage.remember(leadJob!.id)} />
        {#each processingJobs.filter(job => job.id !== leadJob?.id) as job (job.id)}
          <WorkingJob {job} queue={queueStatus} telemetry={live[job.id]} compact onopen={() => detailPage.remember(job.id)} />
        {/each}
      </section>
    {:else if jobs.length > 0}
      <p class="queue-idle"><Icon name="pause" />{i18n.m.queue.nothing_processing}{#if queuedCount > 0}{plural(queuedCount, i18n.m.queue.queued_waiting_one, i18n.m.queue.queued_waiting_other, queuedCount.toLocaleString())}{/if}</p>
    {/if}

    <section id="queue-list" aria-labelledby="queue-list-title" style:--queue-toolbar-height={`${toolbarHeight}px`}>
      <div class="queue-section-heading">
        <h2 id="queue-list-title" class="focus-ring" tabindex="-1">{filter === 'review' ? i18n.m.queue.filter_review : i18n.m.queue.next_recent}</h2>
        <!-- The housekeeping the queue used to hide behind a toggle: it is always on show, and it
             only appears when it would do something. -->
        <div class="queue-heading-actions">
          {#if jobs.length > 0}
            <div class="relative w-full min-w-0 sm:w-52">
              <label class="sr-only" for="queue-search">{i18n.m.queue.search_label}</label>
              <Icon name="search" class="pointer-events-none absolute top-1/2 left-2.5 h-3.5 w-3.5 -translate-y-1/2 text-ink-4" />
              <input id="queue-search" bind:this={searchField} type="search" class={['input sm:h-8 sm:py-1 pl-8 text-xs [&::-webkit-search-cancel-button]:appearance-none', searchText && 'pr-8']} placeholder={i18n.m.queue.search_placeholder} value={searchText} oninput={updateSearch} onkeydown={searchKey} autocomplete="off" spellcheck="false" data-queue-search />
              {#if searchText}<button type="button" class="btn btn-ghost btn-icon btn-sm absolute top-1/2 right-0.5 -translate-y-1/2" aria-label={i18n.m.inventory.clear_search} onclick={clearSearch}><Icon name="x" class="h-3.5 w-3.5" /></button>{/if}
            </div>
            {#if libraries.length > 1}
              <label class="sr-only" for="queue-library">{i18n.m.inventory.library_label}</label>
              <select id="queue-library" class="input sm:h-8 w-auto max-w-44 sm:py-1 text-xs" value={libraryFilter} onchange={selectLibrary} data-queue-library>
                <option value="all">{i18n.m.inventory.all_libraries}</option>
                {#each libraries as library (library.id)}<option value={library.id}>{library.name}</option>{/each}
              </select>
            {/if}
            <label class="sr-only" for="queue-sort">{i18n.m.queue.sort_label}</label>
            <select id="queue-sort" class="input sm:h-8 w-auto sm:py-1 text-xs" value={activeSort} onchange={selectSort} data-queue-sort>
              <option value="queue">{i18n.m.queue.sort_queue}</option>
              <option value="newest_finished">{i18n.m.queue.sort_newest_finished}</option>
              <option value="newest_queued">{i18n.m.queue.sort_newest_queued}</option>
              <option value="largest_saving">{i18n.m.queue.sort_largest_saving}</option>
              <option value="largest_file">{i18n.m.queue.sort_largest_file}</option>
            </select>
          {/if}
          {#if pendingCount > 0}<button class="btn btn-sm btn-ghost" onclick={clearPending} disabled={clearingPending}>{clearingPending ? i18n.m.queue.clearing : t(i18n.m.queue.clear_queue, { count: pendingCount.toLocaleString() })}</button>{/if}
          {#if counts.completed > 0}<span class="inline-flex items-center gap-4"><button class="btn btn-sm btn-ghost" onclick={() => clear('finished')} disabled={clearingScope !== null || finishedClearable === 0} aria-describedby="clear-completed-effect">{clearingScope === 'finished' ? i18n.m.queue.clearing : finishedClearable > 0 ? t(i18n.m.queue.clear_completed, { count: finishedClearable }) : t(i18n.m.queue.completed_protected, { count: finishedProtected })}</button><InfoTip id="clear-completed-effect" label={t(i18n.m.common.about_information, { label: finishedClearable > 0 ? t(i18n.m.queue.clear_completed, { count: finishedClearable }) : t(i18n.m.queue.completed_protected, { count: finishedProtected }) })} text={finishedClearable > 0 ? i18n.m.queue.clear_completed_title_available : i18n.m.queue.clear_completed_title_protected} /></span>{/if}
        </div>
      </div>
      {#if jobs.length > 0}
        <!-- One toolbar, two states. The filters and the batch bar share a single grid cell, so
             picking a row replaces the filters where they stood: the table below never moves.
             It stays in view over a long list, with the table's header held just beneath it. -->
        <div class="queue-toolbar" data-queue-toolbar bind:offsetHeight={toolbarHeight}>
          <div class="queue-toolbar-layer" class:queue-toolbar-hidden={selection.count > 0} inert={selection.count > 0} data-queue-filters>
            <FilterBar label={i18n.m.queue.filter_label} value={filter} onselect={selectFilter} items={([
              ['all', i18n.m.queue.filter_all], ['active', i18n.m.queue.filter_active], ['review', i18n.m.queue.filter_review],
              ['ready', i18n.m.queue.filter_ready], ['completed', i18n.m.queue.filter_completed], ['failed', i18n.m.queue.filter_failed],
            ] as const).filter(([key]) => key !== 'review' || counts.review > 0 || filter === 'review').map(([value, label]) => ({ value, label, count: counts[value] }))} />
            <div class="queue-toolbar-actions">
              {#if readyToReplaceCount > 0}{#if dryRun}<span id="replace-all-locked" class="text-xs text-ink-3" data-replace-all-locked>{i18n.m.jobResult.locked_reason}</span>{/if}<button class="btn btn-primary" onclick={replaceAll} disabled={dryRun || replacingAll || replacingId !== null} aria-describedby={dryRun ? 'replace-all-locked' : undefined}><Icon name="replace" />{replacingAll ? i18n.m.queue.action_replacing : t(i18n.m.queue.replace_all, { count: readyToReplaceCount.toLocaleString() })}</button>{/if}
              {#if erroredClearable > 0}<span class="inline-flex items-center gap-4"><button class="btn btn-ghost queue-clear-errors" onclick={() => clear('errored')} disabled={clearingScope !== null} aria-describedby="clear-errored-effect">{clearingScope === 'errored' ? i18n.m.queue.clearing : t(i18n.m.queue.clear_errored, { count: erroredClearable })}</button><InfoTip id="clear-errored-effect" label={t(i18n.m.common.about_information, { label: t(i18n.m.queue.clear_errored, { count: erroredClearable }) })} text={i18n.m.queue.clear_errored_title} /></span>{/if}
            </div>
          </div>
          <div class="queue-toolbar-layer" class:queue-toolbar-hidden={selection.count === 0} inert={selection.count === 0} data-queue-batch>
            <SelectionToolbar
              variant="inline"
              count={selection.count}
              total={jobs.length}
              limited={selection.isFull}
              onclear={() => selection.clear()}
            >
              {#snippet actions()}
                <button
                  class="btn btn-ghost"
                  onclick={() => askBatch('retry')}
                  disabled={batchBusy || retryableJobIds.length === 0}
                  aria-describedby={retryableJobIds.length === 0 ? 'batch-retry-unavailable' : undefined}
                >
                  <Icon name="retry" class="h-4 w-4" />
                  {i18n.m.queue.batch_retry}
                </button>
                {#if retryableJobIds.length === 0}<span id="batch-retry-unavailable" class="text-xs text-ink-3" data-batch-retry-unavailable>{i18n.m.queue.batch_retry_unavailable}</span>{/if}
                <button
                  class="btn btn-danger"
                  onclick={() => askBatch('remove')}
                  disabled={batchBusy}
                >
                  <Icon name="trash" class="h-4 w-4" />
                  {i18n.m.queue.batch_remove}
                </button>
              {/snippet}
            </SelectionToolbar>
          </div>
        </div>
      {/if}
      {#if batchOutcome && visibleJobs.length > 0}
        <BatchResult
          title={batchOutcome.title}
          succeeded={batchOutcome.succeeded}
          failures={batchOutcome.failures}
          ondismiss={() => (batchOutcome = null)}
        />
      {/if}
      <DataTable data-keyboard-list density="compact" rowCount={pagedJobs.length} error={loadError} labelledby="queue-list-title" footer={visibleJobs.length > 0 ? queuePagination : undefined}>
        {#snippet head()}
          <tr><th scope="col" class="selection-column"><SelectionCheckbox checked={selection.isEverySelected(filteredJobIds)} indeterminate={selection.isSomeSelected(filteredJobIds) && !selection.isEverySelected(filteredJobIds)} label={i18n.m.queue.batch_select_all} onchange={toggleSelectAllJobs} /></th><th scope="col" class="data-table-primary">{i18n.m.queue.col_file}</th><th scope="col" class="w-[37%] sm:w-1/4">{i18n.m.queue.col_status}</th><th scope="col" class="verification-column hidden w-[17%] sm:table-cell">{i18n.m.queue.col_verification}</th><th scope="col" class="action-column hidden w-[15%] sm:table-cell"><span class="sr-only">{i18n.m.queue.view_job}</span></th></tr>
        {/snippet}
        {#each pagedJobs as job (job.id)}
          <tr animate:flip={{ duration: motionMs('base') }}>
            <td class="selection-column"><SelectionCheckbox checked={selection.isSelected(job.id)} label={t(i18n.m.selection.select_row, { name: jobName(job) })} onchange={(extend) => toggleJobSelection(job.id, extend)} /></td>
            <td class="data-table-primary"><a id={`queue-job-${job.id}`} href={`#/queue/${job.id}`} data-row-primary class="group flex w-full min-w-0 items-center gap-2.5 rounded-md text-left focus-ring max-sm:min-h-(--control-lg) sm:gap-3.5" onclick={() => detailPage.remember(job.id)}><Thumbnail mediaFileId={job.mediaFileId} size="xs" /><span class="min-w-0"><strong class="block text-label font-medium text-ink group-hover:text-accent">{job.relativePath?.split(/[\\/]/).pop() ?? jobName(job)}</strong><small class="mt-1.5 block text-micro text-ink-3">{job.videoEncoder ?? job.enqueueReason ?? '—'}</small></span></a></td>
            <td><span class="badge whitespace-normal {badgeClass(job.status)}">{statusLabel(job.status)}</span>{#if job.status === 'Queued' && job.waitingForResources}<small class="mt-1.5 block text-micro text-warn">{i18n.m.queue.waiting_resources_row}</small>{:else if job.status === 'Queued' && job.waitingForWorker}<small class="mt-1.5 block text-micro text-warn">{job.waitingForUpscaler ? i18n.m.queue.waiting_upscaler_row : i18n.m.queue.waiting_for_worker}</small>{:else if job.status === 'Failed'}<small class="mt-1.5 block text-micro text-bad">{jobFailureStory(job.failureCategory, job.errorMessage, fullReport(job)?.checks, i18n.m).headline}</small>{:else if job.status === 'AwaitingSizeReview'}<small class="mt-1.5 block text-micro text-warn">{i18n.m.queue.size_review_title}</small>{/if}</td>
            <td class="verification-column hidden sm:table-cell">{#if job.verificationPassed !== null}<a href={`#/queue/${job.id}`} class="group inline-flex rounded text-left cursor-pointer items-center gap-1 focus-ring" class:text-ink-2={job.verificationPassed} class:text-bad={!job.verificationPassed && !job.acceptedBelowTargetAt} class:text-warn={!!job.acceptedBelowTargetAt} onclick={() => detailPage.remember(job.id)}>{#if job.verificationPassed}<OkMark class="h-3 w-3" />{:else if !job.acceptedBelowTargetAt}<Icon name="x" class="h-3 w-3 flex-none" />{/if}<span class="underline decoration-ink-4/75 underline-offset-[3px] group-hover:decoration-current">{job.verificationPassed ? i18n.m.queue.verify_passed : job.acceptedBelowTargetAt ? i18n.m.quarantine.accepted_below_target : i18n.m.queue.verify_failed}</span></a>{#if job.outputSizeBytes != null && job.outputSizeBytes > 0}<small class="mt-1.5 block text-micro text-ink-3">{formatSize(job.outputSizeBytes)}</small>{/if}{:else}<span class="text-ink-4">—</span>{/if}</td>
            <td class="action-column hidden sm:table-cell"><div class="flex items-center justify-end gap-1">{#if job.status === 'ReadyToReplace' && job.verificationPassed && !job.finalizing && dryRun}<a class="btn btn-sm btn-ghost max-w-full whitespace-normal" href={`#/queue/${job.id}`} onclick={() => detailPage.remember(job.id)}>{i18n.m.queue.view_job}</a>{:else if job.status === 'ReadyToReplace' && job.verificationPassed && !job.finalizing}<button class="btn btn-sm btn-primary max-w-full whitespace-normal" onclick={() => replace(job)} disabled={replacingAll || replacingId !== null}>{replacingId === job.id ? i18n.m.queue.action_replacing : i18n.m.queue.action_replace}</button>{:else if job.status === 'Failed' || job.status === 'Cancelled'}<a class="btn btn-sm btn-ghost max-w-full whitespace-normal" href={`#/queue/${job.id}`} onclick={() => detailPage.remember(job.id)}>{i18n.m.queue.view_job}</a>{/if}<button class="btn btn-sm btn-ghost btn-icon flex-none" onclick={() => (logJobId = job.id)} aria-label={t(i18n.m.log.open_for, { name: jobName(job) })} title={i18n.m.log.open}><Icon name="log" class="h-4 w-4" /></button></div></td>
          </tr>
        {/each}
        {#snippet empty()}
          <p>{jobs.length > 0 ? i18n.m.queue.no_matches : i18n.m.queue.empty}</p>
          {#if hasActiveSearchOrLibrary}<button type="button" class="btn mt-2" onclick={clearQueueFilters}>{i18n.m.queue.clear_filters}</button>{/if}
        {/snippet}
      </DataTable>
    </section>
  {/if}

  <ConfirmDialog
    bind:open={batchConfirmOpen}
    title={batchAction === 'remove'
      ? plural(selection.count, i18n.m.queue.batch_confirm_remove_title_one, i18n.m.queue.batch_confirm_remove_title_other, selection.count.toLocaleString())
      : plural(retryableJobIds.length, i18n.m.queue.batch_confirm_retry_title_one, i18n.m.queue.batch_confirm_retry_title_other, retryableJobIds.length.toLocaleString())}
    confirmLabel={batchAction === 'remove' ? i18n.m.queue.batch_remove : i18n.m.queue.batch_retry}
    danger={batchAction === 'remove'}
    busy={batchBusy}
    onconfirm={runBatch}
    oncancel={() => { batchConfirmOpen = false; batchAction = null }}
  >
    {#snippet body()}
      <p>{batchAction === 'remove' ? i18n.m.queue.batch_confirm_remove_body : i18n.m.queue.batch_confirm_retry_body}</p>
      {#if batchAction === 'remove' && selectedActive > 0}
        <p class="callout tone-warn mt-3">
          {plural(
            selectedActive,
            i18n.m.queue.batch_confirm_remove_running_one,
            i18n.m.queue.batch_confirm_remove_running_other,
            selectedActive.toLocaleString(),
          )}
        </p>
      {/if}
      {#if batchAction === 'retry' && retryableJobIds.length < selection.count}
        <p class="callout tone-warn mt-3">
          {t(i18n.m.queue.batch_confirm_retry_partial, {
            count: retryableJobIds.length.toLocaleString(),
            total: selection.count.toLocaleString(),
          })}
        </p>
      {/if}
    {/snippet}
  </ConfirmDialog>
</div>
{/if}

{#if logJobId !== null}
  <LogDialog source={{ job: logJobId }} name={logJob ? jobTitle(logJob) : ''} live={!!logJob && !['Completed', 'Failed', 'Cancelled'].includes(logJob.status)} onclose={() => (logJobId = null)} />
{/if}

{#snippet queuePagination()}
  <span>{t(i18n.m.queue.range, { start: (queuePageStart + 1).toLocaleString(), end: Math.min(queuePageStart + QUEUE_PAGE_SIZE, visibleJobs.length).toLocaleString(), total: visibleJobs.length.toLocaleString() })}</span>
  {#if queuePageCount > 1}<div class="data-table-pages"><button class="btn btn-ghost btn-icon" onclick={() => goToQueuePage(queuePage - 1)} disabled={queuePage <= 1} aria-label={i18n.m.queue.prev_page}><Icon name="arrow-left" /></button><span>{t(i18n.m.queue.page_of, { page: Math.min(queuePage, queuePageCount), count: queuePageCount })}</span><button class="btn btn-ghost btn-icon" onclick={() => goToQueuePage(queuePage + 1)} disabled={queuePage >= queuePageCount} aria-label={i18n.m.queue.next_page}><Icon name="arrow-right" /></button></div>{/if}
{/snippet}

{#if replacementTarget}
  <dialog id="queue-replacement-dialog" class="app-modal replacement-confirmation" use:modal={closeReplacement} aria-labelledby="replacement-title" aria-busy={replacementPending}>
    <h2 id="replacement-title" class="mb-4 text-lg font-semibold">{replacementTarget !== 'all' && acceptingBelowTarget ? belowTargetHeading(replacementTarget) : i18n.m.queue.action_replace_original}</h2>
    <p class="mb-4 whitespace-pre-line">{replacementTarget === 'all'
      ? t(i18n.m.queue.confirm_replace_all, { count: readyToReplaceCount.toLocaleString() })
      : acceptingBelowTarget ? i18n.m.queue.accept_body : i18n.m.queue.confirm_replace}</p>
    <p class="mb-4" data-replace-undo>{replaceUndo}</p>
    {#if replacementTarget !== 'all'}
      {@const target = replacementTarget}
      <p class="mb-4 break-words">{jobName(target)}</p>
      <!-- What Replace would put in place, next to what it replaces, before anything moves. -->
      <!-- Unmounted while replacing, so neither file is held open while it moves. -->
      {#if target.mediaKind && target.mediaKind !== 'Unknown' && !replacementPending}
        <div class="mb-5" data-replacement-compare>
          <MediaCompare mediaKind={target.mediaKind} poster={api.jobArtworkUrl(target.id)} playbackNote={i18n.m.shared.playback_note_short}
            left={{ label: i18n.m.shared.original, url: api.mediaContentUrl(target.mediaFileId), sizeBytes: target.sourceSizeBytes }}
            right={{ label: i18n.m.shared.encoded, url: api.jobOutputContentUrl(target.id), sizeBytes: target.outputSizeBytes }} />
        </div>
      {/if}
    {/if}
    {#if replacementError}
      <Banner kind="error" class="mb-4">
        {replacementError}
        {#if replacementFailures.length > 0}
          <ul class="mt-3 space-y-3 text-sm">
            {#each replacementFailures as failure (failure.jobId)}
              <li><strong>{jobs.find(job => job.id === failure.jobId)?.relativePath ?? t(i18n.m.queue.job_fallback, { id: failure.jobId })}</strong><span class="block text-ink-2">{failure.message}</span></li>
            {/each}
          </ul>
        {/if}
      </Banner>
    {/if}
    <div class="flex justify-end gap-3">
      <button class="btn btn-ghost" onclick={closeReplacement} disabled={replacementPending}>{i18n.m.common.cancel}</button>
      <button class="btn btn-primary" onclick={confirmReplacement} disabled={replacementPending}>{acceptingBelowTarget && replacementTarget !== 'all'
        ? replacementPending ? i18n.m.queue.action_accepting : i18n.m.queue.action_accept_confirm
        : replacementPending ? i18n.m.queue.action_replacing_ellipsis : i18n.m.queue.action_replace}</button>
    </div>
  </dialog>
{/if}

<style>
  .replacement-confirmation { width: min(42rem, calc(100vw - 2rem)); padding: 1.5rem; overflow-y: auto; overflow-wrap: anywhere; }
  .replacement-confirmation:has([data-replacement-compare]) { width: min(64rem, calc(100vw - 2rem)); }
  #queue-list-title { scroll-margin-block-start: .75rem; }
  .queue-review-alert { width: 100%; display: flex; align-items: center; gap: .875rem; margin-bottom: 1.25rem; padding: 1rem 1.125rem; text-align: left; box-shadow: var(--lift-1); transition: transform var(--motion-base) var(--motion-ease-standard), box-shadow var(--motion-base) var(--motion-ease-standard); }
  .queue-review-alert:hover, .queue-review-alert:focus-visible { transform: translateY(-2px); box-shadow: var(--lift-3); }
  .queue-review-alert > :global(svg) { flex: none; }
  .queue-review-alert span { min-width: 0; flex: 1; display: grid; gap: .25rem; }
  .queue-review-alert strong { color: var(--ink); font-size: .8125rem; }
  .queue-review-alert small { color: var(--ink-3); font-size: .75rem; line-height: 1.45; }
  .queue-section-heading { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: .5rem 1rem; margin: 1.25rem 0 .5rem; }.queue-section-heading h2 { font-size: .875rem; color: var(--ink-2); font-weight: 600; }.queue-heading-actions { display: flex; align-items: center; justify-content: flex-end; gap: .5rem; flex-wrap: wrap; }.queue-idle { display: flex; align-items: center; gap: .75rem; font-size: .8125rem; color: var(--ink-3); padding: 1.25rem; border-radius: .875rem; background: var(--panel); }
  /* The filters and the batch bar share one grid cell, sized to the taller of the two, so
     picking a row swaps one for the other and the table below never moves. */
  .queue-toolbar { display: grid; grid-template-columns: minmax(0, 1fr); margin-bottom: .75rem; }
  /* From tablet width up (with vertical room) it sticks at the top of the scroll container on the
     page's own fill, and the table header stacks directly beneath it. Vertical padding keeps focus
     rings clear of the scrollport edge and wrapped rows clear of the table header. */
  @media(min-width: 640px) and (min-height: 540px) { #queue-list { --data-table-sticky-top: var(--queue-toolbar-height); }.queue-toolbar { position: sticky; top: 0; z-index: 20; background: var(--ground); }[data-queue-filters] { padding-block: .375rem; }#queue-list :global(tbody :is(tr, button, a, input)) { scroll-margin-block-start: calc(var(--queue-toolbar-height) + 2.75rem); } }
  .queue-toolbar-layer { grid-area: 1 / 1; display: flex; align-items: center; justify-content: space-between; gap: .5rem .75rem; flex-wrap: wrap; min-height: 3rem; transition: opacity var(--motion-base) var(--motion-ease-standard), transform var(--motion-base) var(--motion-ease-standard), visibility 0s linear var(--motion-base); }
  .queue-toolbar-layer:not(.queue-toolbar-hidden) { transition: opacity var(--motion-base) var(--motion-ease-standard), transform var(--motion-base) var(--motion-ease-standard), visibility 0s; }
  .queue-toolbar-hidden { opacity: 0; visibility: hidden; pointer-events: none; transform: translateY(-.25rem); }
  .queue-toolbar-actions { display: flex; align-items: center; justify-content: flex-end; gap: .5rem; flex-wrap: wrap; }.queue-toolbar-actions .btn { font-size: .75rem; }
  /* Clearing failed and cancelled jobs is quiet until it is pointed at, then it says what it does. */
  .queue-clear-errors { color: var(--ink-3); }.queue-clear-errors:hover { color: var(--bad); background: var(--bad-soft); }
  @media(max-width: 639px) { .queue-toolbar-actions,.queue-heading-actions { justify-content: flex-start; } }
</style>
