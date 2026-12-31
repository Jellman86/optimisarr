<script lang="ts">
  // One job's own page: where it stands, the proof behind that, how it ran, and what can be done
  // about it. The queue owns the job and everything that changes it; this only shows and asks.
  import { api, type Job, type JobAttemptSnapshot, type PerceptualSearchSummary, type QueueStatus, type SoundtrackSearchSummary, type VerificationCheck, type VerificationReport } from '../api'
  import { formatAbsoluteDateTime, formatDateTime, formatSize, sizeChangePercent } from '../format'
  import { i18n, t } from '../i18n/i18n.svelte'
  import { jobFailureStory } from '../i18n/jobErrors'
  import { badgeClass, belowTargetHeading, fullReport, isActive, jobTitle, statusLabel } from '../job-details'
  import { isJobSuspended, isWorkingJob, jobLocation, verificationPhase } from '../job-presentation'
  import { pictureQualityWasMeasured, plainCheckName } from '../plain-checks'
  import type { JobProgress as Telemetry } from '../realtime'
  import { activity } from '../stores/activity.svelte'
  import AudioQualityReport from './AudioQualityReport.svelte'
  import Banner from './Banner.svelte'
  import Breadcrumbs from './Breadcrumbs.svelte'
  import DetailHeader from './DetailHeader.svelte'
  import Icon from './Icon.svelte'
  import ImagePerceptualReport from './ImagePerceptualReport.svelte'
  import InfoTip from './InfoTip.svelte'
  import JobLogSection from './JobLogSection.svelte'
  import JobProgress from './JobProgress.svelte'
  import JobResult from './JobResult.svelte'
  import JobStages from './JobStages.svelte'
  import MediaCompare from './MediaCompare.svelte'
  import PerceptualSearchReport from './PerceptualSearchReport.svelte'
  import SizeChange from './SizeChange.svelte'
  import SoundtrackQualityReport from './SoundtrackQualityReport.svelte'
  import SoundtrackSearchReport from './SoundtrackSearchReport.svelte'
  import UsageGraph from './UsageGraph.svelte'
  import VerificationChecks from './VerificationChecks.svelte'

  let { job, loading, error, queue, telemetry, dryRun, retentionDays, busy, replaceBlocked, headingEl = $bindable(),
    onapprove, onretry, onexclude, onremove, onreplace, onaccept, onunlocked, onlog }: {
    /** Null while the queue loads, and when the job is no longer in it. */
    job: Job | null
    loading: boolean
    error: string | null
    queue: QueueStatus | null
    telemetry?: Telemetry
    /** Replacing is locked for every library. */
    dryRun: boolean
    retentionDays: number | null
    /** What is being done to this job right now. */
    busy: 'approving' | 'retrying' | 'excluding' | 'removing' | 'replacing' | null
    /** A replacement is under way, of this job or another. */
    replaceBlocked: boolean
    headingEl?: HTMLHeadingElement
    onapprove: () => void
    onretry: (higherQuality: boolean) => void
    onexclude: () => void
    onremove: () => void
    onreplace: () => void
    onaccept: () => void
    onunlocked: () => void
    onlog: () => void
  } = $props()

  const report = $derived(job ? fullReport(job) : null)
  const checks = $derived(report?.checks ?? null)
  const suspended = $derived(job !== null && isJobSuspended(job, queue))
  const earlierAttempts = $derived(job ? attemptHistory(job) : [])
  const lastAttempt = $derived(earlierAttempts.at(-1))
  const hasActions = $derived(job !== null && (isActive(job.status) || job.status === 'Failed' || job.status === 'Cancelled'))
  const retryUnderWay = $derived(lastAttempt !== undefined && job !== null
    && ['Queued', 'Probing', 'Transcoding', 'Leased', 'AwaitingVerification', 'Verifying'].includes(job.status))
  const hasOutcome = $derived(job !== null && (
    isWorkingJob(job)
    || ['ReadyToReplace', 'Failed', 'AwaitingSizeReview'].includes(job.status)
    || (job.status === 'Queued' && (!!job.waitingForResources || !!job.waitingForUpscaler))
    || (job.status === 'Cancelled' && !!job.errorMessage)
    || (retryUnderWay && (job.retryReason === 'SoftwareDecode' || job.retryReason === 'AvoidIntelQsv'))
    || !!job.acceptedBelowTargetAt))
  const hasEvidence = $derived(job !== null && (report !== null || searchReport(job) !== null || soundtrackSearch(job) !== null))

  let replacementId = $state<number | null>(null)
  let replacementCheckedJobId: number | null = null
  $effect(() => {
    const id = job?.status === 'Completed' ? job.id : null
    if (id === null) {
      replacementId = null
      replacementCheckedJobId = null
      return
    }
    if (id === replacementCheckedJobId) return
    replacementCheckedJobId = id
    replacementId = null
    let current = true
    // Best-effort lookup so completed jobs with a Quarantine entry offer a direct review link.
    api.replacements().then(
      list => { if (current) replacementId = list.find(item => item.jobId === id)?.id ?? null },
      () => { if (current) replacementId = null },
    )
    return () => { current = false }
  })

  function belowTargetRefusal(refusal: string): string | null {
    if (refusal === 'NotVideo') return i18n.m.queue.accept_refused_not_video
    if (refusal === 'SuperResolution') return i18n.m.queue.accept_refused_super_resolution
    if (refusal === 'SavesToAnotherFolder') return i18n.m.queue.accept_refused_saves_elsewhere
    if (refusal === 'NoVerifiedIdentity') return i18n.m.queue.accept_refused_no_identity
    return null
  }

  // A hardware encoder is named <codec>_<vendor> (e.g. hevc_nvenc, hevc_qsv, h264_vaapi);
  // anything else (libx265, …) is a CPU/software encoder.
  function isGpuEncoder(encoder: string): boolean {
    return /_(nvenc|qsv|vaapi|amf|videotoolbox)$/.test(encoder)
  }

  // GPU graph is shown only while the selected job is actually encoding; when the host can't
  // expose GPU stats without elevation the broadcaster reports it unsupported.
  let gpuUnavailable = $derived(
    activity.metrics && !activity.metrics.gpuSupported ? i18n.m.dashboard.gpu_unavailable : null,
  )

  function detailLocation(job: Job): string {
    const location = jobLocation(job)
    return location === 'worker' ? job.workerName ?? i18n.m.queue.lane_workers
      : location === 'transfer' ? i18n.m.queue.location_transfer : i18n.m.dashboard.this_server
  }
  function detailPhase(job: Job): string | null {
    if (job.finalizing) return i18n.m.queue.finalizing_detail
    const phase = verificationPhase(job)
    return phase === 'waiting' ? i18n.m.queue.status_awaitingverification
      : phase === 'evidence' ? i18n.m.queue.phase_evidence
      : phase === 'media' ? i18n.m.queue.phase_media : null
  }

  // What a size change means, in words: a saving, a file that came out the same size, or a
  // file that grew. The direction is in the wording, so a larger output is never dressed up
  // as a saving, and a change that cannot be judged gets no words beside its "—".
  function sizeChangeSentence(change: number | null): string | null {
    if (change === null) return null
    if (change < 0) return t(i18n.m.queue.percent_smaller, { percent: Math.abs(change) })
    if (change > 0) return t(i18n.m.queue.percent_larger, { percent: change })
    return i18n.m.queue.percent_unchanged
  }

  function searchReport(job: Job): PerceptualSearchSummary | null {
    const final = fullReport(job)?.perceptualSearch
    if (final) return final
    try {
      const partial = JSON.parse(job.perceptualSearchJson ?? 'null') as PerceptualSearchSummary | null
      return partial?.result?.decision ? partial : null
    } catch { return null }
  }

  function soundtrackSearch(job: Job): SoundtrackSearchSummary | null {
    const final = fullReport(job)?.soundtrackSearch
    if (final) return final
    try { return JSON.parse(job.soundtrackSearchJson ?? 'null') as SoundtrackSearchSummary | null } catch { return null }
  }

  function attemptHistory(job: Job): JobAttemptSnapshot[] {
    if (!job.attemptHistoryJson) return []
    try {
      const entries: unknown = JSON.parse(job.attemptHistoryJson)
      return Array.isArray(entries) ? entries as JobAttemptSnapshot[] : []
    } catch {
      return []
    }
  }

  function attemptChecks(attempt: JobAttemptSnapshot): VerificationCheck[] {
    if (!attempt.verificationReportJson) return []
    try {
      return (JSON.parse(attempt.verificationReportJson) as VerificationReport).checks ?? []
    } catch {
      return []
    }
  }

  function isVmafOnlyFailure(job: Job): boolean {
    const failed = fullReport(job)?.checks.filter((check) => check.outcome === 'Failed') ?? []
    return failed.length === 1 && failed[0].name === 'Perceptual quality (VMAF)'
  }

  // A higher-quality retry is worth offering only when a measured score fell short and the
  // quality search has not already tried its highest setting: otherwise it repeats a known miss.
  function canRetryHigher(job: Job): boolean {
    if (!isVmafOnlyFailure(job) || searchReport(job)?.result?.decision?.fellBack === true) return false
    return (fullReport(job)?.checks ?? []).some((check) => check.outcome === 'Failed' && pictureQualityWasMeasured(check))
  }

  function vmafSamplingLabel(value: string): string {
    if (value === 'Full file') return i18n.m.queue.vmaf_sampling_full
    if (value === 'Three 40-second samples (early, middle and late)') return i18n.m.queue.vmaf_sampling_three
    return value
  }
</script>

<div data-job-details class="space-y-5">
  <Breadcrumbs trail={[{ label: i18n.m.nav.queue, href: '#/queue' }]} current={i18n.m.queue.job_details} />
  <DetailHeader title={job ? jobTitle(job) : i18n.m.queue.job_details} mediaFileId={job?.mediaFileId} pending={loading} meta={job ? meta : undefined} bind:headingEl />
  {#if error}<Banner kind="error">{error}</Banner>{/if}
  {#if !job && loading}
    <div class="card page-pending p-8 text-ink-3" role="status">{i18n.m.common.loading_short}</div>
  {:else if !job}
    {#if !error}<div class="card p-8 text-sm text-ink-3" data-job-gone>{i18n.m.queue.job_gone}</div>{/if}
  {:else}
    <!-- Outcome first: where the job stands, what happened, and what can be done about it. -->
    {#if hasOutcome}
      <section class="card p-5 sm:p-6" aria-label={i18n.m.queue.col_status} data-job-outcome>
        {#if job.status === 'Queued' && job.waitingForResources}
          <div class="callout tone-warn mb-4 p-4 last:mb-0" role="status">
            <p class="font-semibold">{i18n.m.queue.waiting_resources_title}</p>
            <p class="mt-1 text-xs leading-relaxed">{i18n.m.queue.waiting_resources_detail}</p>
          </div>
        {/if}
        {#if job.status === 'Queued' && job.waitingForUpscaler}
          <div class="callout tone-warn mb-4 p-4 last:mb-0" role="status">
            <p class="font-semibold">{i18n.m.queue.waiting_upscaler_title}</p>
            <p class="mt-1 text-xs leading-relaxed">{t(i18n.m.queue.waiting_upscaler_detail, { workers: i18n.m.settings.room_workers, placement: i18n.m.libraries.placement_label })}</p>
          </div>
        {/if}
        {#if job.retryReason === 'SoftwareDecode' && lastAttempt && retryUnderWay}
          <div class="callout tone-warn mb-4 p-4 last:mb-0" role="status">
            <p class="font-semibold">{i18n.m.queue.retry_software_title}</p>
            <p class="mt-1 text-xs leading-relaxed">{t(i18n.m.queue.retry_software_detail, { worker: lastAttempt.workerName ?? i18n.m.dashboard.this_server, encoder: lastAttempt.videoEncoder ?? '—' })}</p>
          </div>
        {/if}
        {#if job.retryReason === 'AvoidIntelQsv' && lastAttempt && retryUnderWay}
          <div class="callout tone-warn mb-4 p-4 last:mb-0" role="status">
            <p class="font-semibold">{i18n.m.queue.retry_qsv_title}</p>
            <p class="mt-1 text-xs leading-relaxed">{t(i18n.m.queue.retry_qsv_detail, { worker: lastAttempt.workerName ?? i18n.m.dashboard.this_server })}</p>
          </div>
        {/if}
        {#if isWorkingJob(job)}
          <JobProgress {job} {queue} {telemetry} />
          <JobStages {job} {queue} />
          {#if detailPhase(job)}<p class="mt-3 text-caption text-ink-3">{detailPhase(job)}</p>{/if}
        {:else if job.status === 'ReadyToReplace'}
          <JobStages {job} {queue} />
        {/if}
        {#if job.status === 'Cancelled' && job.errorMessage}
          <p class="callout tone-neutral mt-4 p-4 text-sm first:mt-0" role="status" data-testid="job-cancelled-reason">{job.errorMessage}</p>
        {/if}
        {#if job.status === 'Failed'}
          {@const story = jobFailureStory(job.failureCategory, job.errorMessage, checks ?? undefined, i18n.m)}
          <div class="callout tone-bad mt-4 p-4 first:mt-0" role="status">
            <p class="font-semibold">{story.headline}</p>
            <!-- "Retry at higher quality" is wrong advice once a search has already tried its highest setting. -->
            {#if searchReport(job)?.result?.decision?.fellBack === true}<p class="mt-1 text-xs leading-relaxed">{i18n.m.quality_first.hint_none_met}</p>
            {:else if story.hint}<p class="mt-1 text-xs leading-relaxed">{story.hint}</p>{/if}
            {#if story.failedChecks.length > 1}<p class="mt-2 text-xs">{t(i18n.m.queue.cause_also, { checks: story.failedChecks.map((name) => plainCheckName(name, i18n.m.checkNames)).join(' · ') })}</p>{/if}
          </div>
          {#if job.errorMessage}<details open={job.errorMessage.startsWith('Size saving prediction:')} class="mt-3 text-caption text-ink-3"><summary class="focus-ring cursor-pointer rounded py-2">{i18n.m.queue.technical_error}</summary><p class="mt-2 whitespace-pre-wrap break-words font-mono">{job.errorMessage}</p></details>{/if}
        {/if}
        <JobResult {job} {checks} {dryRun} {retentionDays}
          canRetryHigher={canRetryHigher(job)}
          replacing={busy === 'replacing'} {replaceBlocked}
          {onreplace} {onunlocked} />
        {#if job.status === 'AwaitingSizeReview'}
          <div class="callout tone-warn mb-4 p-4 last:mb-0" role="status">
            <p class="font-semibold">{i18n.m.queue.size_review_title}</p>
            <p class="mt-1 text-xs leading-relaxed">{job.errorMessage ?? i18n.m.queue.size_review_detail}</p>
          </div>
        {/if}
        {#if job.acceptedBelowTargetAt}<p class="mt-4 text-label text-ink-2" data-accepted-below-target>{i18n.m.queue.accepted_below_target}</p>{/if}
      </section>
    {/if}

    <!-- For save-elsewhere libraries, the original stays untouched and never enters Quarantine,
         so let the user inspect the saved output alongside the original right here. -->
    {#if job.status === 'Completed' && job.savedElsewhereOutput && job.mediaKind && job.mediaKind !== 'Unknown'}
      <section class="card p-4 sm:p-6" aria-labelledby="queue-detail-compare" data-job-compare>
        <h2 id="queue-detail-compare" class="mb-4 text-base font-semibold">{i18n.m.quarantine.compare_title}</h2>
        {#key job.id}
          <MediaCompare
            mediaKind={job.mediaKind}
            poster={api.jobArtworkUrl(job.id)}
            playbackNote={i18n.m.shared.playback_note_short}
            left={{ label: i18n.m.shared.original, url: api.mediaContentUrl(job.mediaFileId), sizeBytes: job.sourceSizeBytes }}
            right={{ label: i18n.m.shared.encoded, url: api.jobOutputContentUrl(job.id), sizeBytes: job.outputSizeBytes }}
          />
        {/key}
      </section>
    {/if}

    <!-- Then the proof that outcome rests on: every check, and what each quality measure found. -->
    {#if hasEvidence}
      <section class="card p-5 sm:p-6" aria-labelledby="queue-detail-verification">
        <h2 id="queue-detail-verification" class="mb-4 text-base font-semibold">{i18n.m.queue.col_verification}</h2>
        {#if report}
          {#if checks && checks.length > 0}
            <div data-job-evidence><VerificationChecks {checks} /></div>
          {/if}
          <AudioQualityReport report={report.audioQuality ?? null} />
          <SoundtrackQualityReport report={report.soundtrackQuality ?? null} />
          <ImagePerceptualReport report={report.imagePerceptualQuality ?? null} />
        {/if}
        <PerceptualSearchReport report={searchReport(job)} active={job.status === 'Probing' || job.status === 'Leased'} />
        <SoundtrackSearchReport report={soundtrackSearch(job)} active={job.status === 'Probing'} />
      </section>
    {/if}

    <!-- Then the facts of the job: how it was encoded, where each step ran, and which file. -->
    <section class="card p-5 sm:p-6" aria-labelledby="queue-detail-facts" data-job-facts>
      <h2 id="queue-detail-facts" class="mb-2 text-base font-semibold">{i18n.m.queue.job_details}</h2>
      <dl class="grid gap-x-8 sm:grid-cols-2 xl:grid-cols-3">
        {#if job.superResolutionRun}
        <div class="hairline-b flex min-w-0 items-baseline justify-between gap-4 py-3 text-label" data-testid="job-super-resolution-run">
          <dt class="text-ink-3">{i18n.m.queue.detail_super_resolution}</dt>
          <dd class="min-w-0 text-right wrap-anywhere">{job.superResolutionRun}</dd>
        </div>
        {/if}
        {#if job.videoEncoder != null || job.videoQualityMode != null}
        <div class="hairline-b flex min-w-0 items-baseline justify-between gap-4 py-3 text-label">
          <dt class="text-ink-3">{i18n.m.queue.detail_encoder}</dt>
          <dd class="min-w-0 text-right wrap-anywhere">{job.videoEncoder ?? '—'}{#if job.videoEncoder}<span class="ml-1 text-ink-4">({isGpuEncoder(job.videoEncoder) ? 'GPU' : 'CPU'})</span>{/if}</dd>
        </div>
        <div class="hairline-b flex min-w-0 items-baseline justify-between gap-4 py-3 text-label">
          <dt class="text-ink-3">{i18n.m.queue.detail_quality}</dt>
          <dd class="min-w-0 text-right wrap-anywhere">
            {#if job.videoQualityMode && job.effectiveVideoQuality != null}
              {job.videoQualityMode} {job.effectiveVideoQuality}
              {#if job.requestedVideoQuality != null && job.requestedVideoQuality !== job.effectiveVideoQuality}
                <span class="text-ink-4">({t(i18n.m.queue.quality_requested, { value: job.requestedVideoQuality })})</span>
                <InfoTip label={t(i18n.m.common.about_information, { label: i18n.m.queue.detail_quality })} text={i18n.m.queue.quality_effective_tip} />
              {/if}
            {:else}—{/if}
          </dd>
        </div>
        {/if}
        <div class="hairline-b flex min-w-0 items-baseline justify-between gap-4 py-3 text-label"><dt class="text-ink-3">{i18n.m.queue.detail_output_size}</dt><dd class="min-w-0 text-right wrap-anywhere">{job.outputSizeBytes != null && job.outputSizeBytes > 0 ? formatSize(job.outputSizeBytes) : '—'}</dd></div>
        <div class="hairline-b flex min-w-0 items-baseline justify-between gap-4 py-3 text-label"><dt class="text-ink-3">{i18n.m.queue.detail_priority}</dt><dd class="min-w-0 text-right wrap-anywhere">{job.priority}</dd></div>
        <div class="hairline-b flex min-w-0 items-baseline justify-between gap-4 py-3 text-label"><dt class="text-ink-3">{i18n.m.queue.detail_verified}</dt><dd class="min-w-0 text-right wrap-anywhere">{#if job.verifiedAt}<time datetime={job.verifiedAt} title={formatAbsoluteDateTime(job.verifiedAt, i18n.locale)}>{formatDateTime(job.verifiedAt, new Date(), i18n.locale)}</time>{:else}—{/if}</dd></div>
      </dl>
      {#if report?.context?.vmafSampling}
        <p class="mt-3 text-caption text-ink-3">
          <span class="font-medium">{i18n.m.queue.detail_vmaf_sampling}:</span>
          {vmafSamplingLabel(report.context.vmafSampling)}
        </p>
      {/if}
      {#if job.status !== 'Queued' && job.status !== 'AwaitingSizeReview'}
        <section class="surface-sunken mt-4 grid gap-3 p-4 sm:grid-cols-3" aria-label={i18n.m.queue.execution_path}>
          <h3 class="col-span-full text-caption font-semibold text-ink-3">{i18n.m.queue.execution_path}</h3>
          <div class="grid min-w-0 gap-1 text-micro text-ink-3"><span>{i18n.m.queue.step_encode}</span><strong class="text-caption font-semibold text-ink wrap-anywhere">{job.workerName ?? i18n.m.dashboard.this_server}</strong></div>
          <div class="grid min-w-0 gap-1 text-micro text-ink-3"><span>{i18n.m.queue.step_verify}</span><strong class="text-caption font-semibold text-ink wrap-anywhere">{job.sidecarVerification ? job.workerName ?? i18n.m.queue.lane_workers : i18n.m.dashboard.this_server}</strong></div>
          <div class="grid min-w-0 gap-1 text-micro text-ink-3"><span>{i18n.m.queue.step_replace}</span><strong class="text-caption font-semibold text-ink wrap-anywhere">{i18n.m.dashboard.this_server}</strong></div>
        </section>
      {/if}
      <div class="mt-4 text-caption text-ink-3"><span>{i18n.m.queue.col_file}</span><p class="mt-1 break-all font-mono text-micro leading-relaxed">{job.relativePath ?? '—'}</p></div>
      {#if job.status === 'Transcoding' || job.status === 'Verifying'}
        <div class="mt-5 mb-3 text-caption text-ink-3">{i18n.m.dashboard.this_server} · {i18n.m.queue.host_usage}</div>
        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <UsageGraph label="CPU" data={activity.cpuHistory} current={activity.metrics?.cpuPercent ?? null} color="var(--accent)" />
          {#if job.status === 'Transcoding'}<UsageGraph label="GPU" data={activity.gpuHistory} current={activity.metrics?.gpuPercent ?? null} color="var(--pulse-orchid)" unavailable={gpuUnavailable} detail={activity.metrics?.gpuEngine} />{/if}
        </div>
      {/if}
    </section>

    {#if earlierAttempts.length > 0}
      <section class="card p-5 sm:p-6" aria-labelledby="queue-detail-attempts">
        <h2 id="queue-detail-attempts" class="text-base font-semibold">{i18n.m.queue.attempts}</h2>
        <ol class="attempt-list" aria-label={i18n.m.queue.attempts}>
          <li class="attempt-item current">
            <div class="surface-sunken min-w-0 bg-lit p-4 text-caption text-ink-3">
              <div class="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 max-sm:flex-col max-sm:items-start">
                <strong class="text-label text-ink">{t(i18n.m.queue.attempt_number, { number: job.executionAttempt ?? earlierAttempts.length + 1 })} · {i18n.m.queue.attempt_current}</strong>
                <span class="badge {suspended ? 'tone-warn' : badgeClass(job.status)}">{suspended ? i18n.m.queue.now_paused : statusLabel(job.status)}</span>
              </div>
              <p class="mt-2 break-words">{job.workerName ?? i18n.m.dashboard.this_server} · {job.videoEncoder ?? '—'}</p>
              {#if job.retryReason === 'SoftwareDecode'}<p class="mt-2 break-words text-ink-2">{i18n.m.queue.retry_software_title}</p>{/if}
              {#if job.retryReason === 'AvoidIntelQsv'}<p class="mt-2 break-words text-ink-2">{i18n.m.queue.retry_qsv_title}</p>{/if}
            </div>
          </li>
          {#each [...earlierAttempts].reverse() as attempt (attempt.number)}
            <li class="attempt-item">
              <div class="surface-sunken min-w-0 p-4 text-caption text-ink-3">
                <div class="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 max-sm:flex-col max-sm:items-start">
                  <strong class="text-label text-ink">{t(i18n.m.queue.attempt_number, { number: attempt.number })} · {attempt.outcome === 'Failed' ? i18n.m.queue.attempt_failed : i18n.m.queue.attempt_rejected}</strong>
                  <time class="tabular-nums" datetime={attempt.endedAt} title={formatAbsoluteDateTime(attempt.endedAt, i18n.locale)}>{formatDateTime(attempt.endedAt, new Date(), i18n.locale)}</time>
                </div>
                <p class="mt-2 break-words">{attempt.workerName ?? i18n.m.dashboard.this_server} · {attempt.videoEncoder ?? '—'}{#if attempt.hardwareDecoder}{` · ${attempt.hardwareDecoder}`}{/if}</p>
                {#if attempt.reason}<p class="mt-2 break-words text-ink-2">{attempt.reason === 'HardwareDecodeCorruption' ? i18n.m.queue.attempt_decode_corruption : attempt.reason === 'IntelQsvTimestamps' ? i18n.m.queue.attempt_qsv_timestamps : attempt.reason === 'WorkerHandback' ? i18n.m.queue.attempt_worker_handback : attempt.reason}</p>{/if}
                {#if (attempt.reason === 'WorkerHandback' || attempt.reason === 'IntelQsvTimestamps') && attempt.processLog}
                  <details class="hairline-t mt-3 pt-2">
                    <summary class="focus-ring cursor-pointer rounded py-2 font-semibold text-accent">{i18n.m.queue.attempt_ffmpeg_said}</summary>
                    <pre class="mt-2 max-h-64 overflow-auto whitespace-pre-wrap break-all text-micro leading-relaxed text-ink-2">{attempt.processLog}</pre>
                  </details>
                {/if}
                {#if attemptChecks(attempt).length > 0}
                  <details class="hairline-t mt-3 pt-2">
                    <summary class="focus-ring cursor-pointer rounded py-2 font-semibold text-accent">{i18n.m.queue.attempt_checks}</summary>
                    <div class="mt-3"><VerificationChecks checks={attemptChecks(attempt)} /></div>
                  </details>
                {/if}
              </div>
            </li>
          {/each}
        </ol>
      </section>
    {/if}

    <!-- Last, what is under the hood: the log and the exact command. They are for diagnosing a job
         rather than deciding on it. -->
    <section class="card p-5 sm:p-6" aria-labelledby="job-log-heading">
      <JobLogSection jobId={job.id} version={`${job.status}#${job.executionAttempt}`} onopen={onlog} />
      {#if job.appliedAudioFilter || job.ffmpegArguments}
        <div class="hairline-t mt-4 pt-4 text-caption text-ink-3" data-job-command>
          <!-- The audio filter the command applied stays in sight, so what was done to the audio
               reads without opening the whole command. -->
          {#if job.appliedAudioFilter}
            <p class="mb-1"><span class="font-medium">{i18n.m.queue.applied_audio_filter}:</span> <span class="break-all font-mono">{job.appliedAudioFilter}</span></p>
          {/if}
          {#if job.ffmpegArguments}
            <details>
              <summary class="focus-ring cursor-pointer rounded py-2.5">{i18n.m.queue.ffmpeg_command}</summary>
              <pre class="mt-2 max-h-44 overflow-auto whitespace-pre-wrap break-all rounded-md bg-sunken p-3 font-mono text-caption leading-relaxed text-ink-2">ffmpeg {job.ffmpegArguments}</pre>
            </details>
          {/if}
        </div>
      {/if}
    </section>

    {#if hasActions}
      <!-- Pinned to the bottom of the view while the evidence scrolls by, as a replacement's decision is. -->
      <section class="card sticky-actions px-4 pt-4 sm:px-6" aria-label={i18n.m.queue.job_actions} data-job-actions>
        <div class="flex flex-wrap justify-end gap-2 *:min-h-(--control-lg) max-sm:*:flex-auto">
          {#if job.status === 'AwaitingSizeReview'}
            <button class="btn btn-primary" onclick={onapprove} disabled={busy === 'approving'}>
              {busy === 'approving' ? i18n.m.common.loading_short : i18n.m.queue.action_encode_anyway}
            </button>
          {/if}
          {#if job.status === 'Failed' || job.status === 'Cancelled'}
            <button class="btn btn-ghost" onclick={onexclude} disabled={busy === 'excluding'}>{busy === 'excluding' ? i18n.m.queue.action_excluding : i18n.m.queue.action_exclude}</button>
            {#if canRetryHigher(job)}
              <button class="btn btn-primary" onclick={() => onretry(true)} disabled={busy === 'retrying'}>
                {busy === 'retrying' ? i18n.m.queue.action_retrying_ellipsis : i18n.m.queue.action_retry_higher_quality}
              </button>
              <button class="btn" onclick={() => onretry(false)} disabled={busy === 'retrying'}>
                {i18n.m.queue.action_retry_same}
              </button>
            {:else}
              <button class="btn" onclick={() => onretry(false)} disabled={busy === 'retrying'}>
                {busy === 'retrying' ? i18n.m.queue.action_retrying_ellipsis : i18n.m.queue.action_retry}
              </button>
            {/if}
            {#if job.belowTarget?.eligible}
              <button class="btn" onclick={onaccept} disabled={dryRun || replaceBlocked} aria-describedby={dryRun ? 'accept-below-target-locked' : undefined} data-accept-below-target>
                {i18n.m.queue.action_accept_anyway}
              </button>
            {/if}
            <button class="btn btn-danger" onclick={onremove} disabled={busy === 'removing'}>
              {busy === 'removing' ? i18n.m.queue.action_removing_ellipsis : i18n.m.queue.action_remove_from_queue}
            </button>
          {/if}
          {#if isActive(job.status)}
            <button class="btn btn-danger" onclick={onremove} disabled={busy === 'removing'}>
              {busy === 'removing' ? i18n.m.queue.action_stopping : i18n.m.queue.action_stop_remove}
            </button>
          {/if}
        </div>
        {#if job.status === 'Failed' && job.belowTarget}
          {@const refusal = job.belowTarget.eligible ? null : belowTargetRefusal(job.belowTarget.refusal)}
          {#if job.belowTarget.eligible && dryRun}
            <p id="accept-below-target-locked" class="mt-2 text-xs text-ink-3">{i18n.m.jobResult.locked_reason}</p>
          {:else if refusal}
            <p class="mt-2 text-xs text-ink-3" data-accept-below-target-refused>{belowTargetHeading(job)}. {refusal}</p>
          {/if}
        {/if}
      </section>
    {/if}
  {/if}
  <div class="flex flex-wrap items-center gap-2">
    <a class="btn" href="#/queue"><Icon name="arrow-left" />{i18n.m.nav.queue}</a>
    {#if replacementId !== null}<a class="btn btn-ghost" href={`#/quarantine/${replacementId}`} data-review-in-quarantine>{i18n.m.queue.review_in_quarantine}<Icon name="arrow-right" /></a>{/if}
  </div>
</div>

{#snippet meta()}
  {#if job}
    <span class="badge {suspended ? 'tone-warn' : badgeClass(job.status)}">{suspended ? i18n.m.queue.now_paused : job.finalizing ? i18n.m.queue.phase_finalizing : statusLabel(job.status)}</span>
    {#if job.executionAttempt && job.executionAttempt > 0}<span>{t(i18n.m.queue.attempt_number, { number: job.executionAttempt })}</span>{/if}
    {#if isWorkingJob(job)}<span>{detailLocation(job)}</span>{/if}
    {#if job.sourceSizeBytes != null && job.outputSizeBytes != null && job.outputSizeBytes > 0 && !isWorkingJob(job)}
      {@const change = sizeChangePercent(job.sourceSizeBytes, job.outputSizeBytes)}
      <p class="basis-full text-body tabular-nums">{formatSize(job.sourceSizeBytes)} → {formatSize(job.outputSizeBytes)}{' '}<strong class="font-semibold"><SizeChange sourceSizeBytes={job.sourceSizeBytes} outputSizeBytes={job.outputSizeBytes} label={sizeChangeSentence(change)} /></strong></p>
    {/if}
  {/if}
{/snippet}

<style>
  .attempt-list { list-style: none; margin: 1rem 0 0; padding: 0 0 0 .375rem; }
  .attempt-item { position: relative; border-left: 1px solid var(--divide-soft); padding: 0 0 1rem 1.25rem; }
  .attempt-item:last-child { border-left-color: transparent; padding-bottom: 0; }
  .attempt-item::before { content: ''; position: absolute; top: 1rem; left: -.375rem; width: .6875rem; height: .6875rem; border-radius: 50%; background: var(--ink-4); box-shadow: 0 0 0 .25rem var(--panel); }
  .attempt-item.current::before { background: var(--accent); }
</style>
