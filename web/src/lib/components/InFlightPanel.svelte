<script lang="ts">
  import SizeMeter from './SizeMeter.svelte'
  import type { Job, OptimisationResult, QueueStatus, Worker } from '../api'
  import { barHint } from '../bar-hint.svelte'
  import type { JobProgress } from '../realtime'
  import { formatDateTime, formatSize, mediaTitle } from '../format'
  import FilmBackdrop from './FilmBackdrop.svelte'
  import Icon from './Icon.svelte'
  import OsLogo from './OsLogo.svelte'
  import SizeChange from './SizeChange.svelte'
  import Thumbnail from './Thumbnail.svelte'
  import { i18n, t } from '../i18n/i18n.svelte'
  import { router } from '../stores/ui.svelte'
  import type { DashboardState } from '../dashboard-state'
  import { encoderQualityControl, isEncoding, isJobSuspended, jobLocation, jobPercent, jobStageTone, qualityChipLabel, verificationPhase } from '../job-presentation'
  import { remainingLabel, speedLabel } from '../lead-labels'
  import { counts } from '../stores/counts.svelte'
  import PlaybackHolds from './PlaybackHolds.svelte'
  import PanelHeader from './PanelHeader.svelte'

  let { jobs, telemetry = {}, workers = [], queue = null, state: queueState, lastResult = null }: {
    jobs: Job[]
    /** What the encoder last reported for each running job, by job id. A job with none says nothing. */
    telemetry?: Record<number, JobProgress>
    /** The paired machines, so a job can carry the mark of the one it is on. */
    workers?: Worker[]
    queue?: QueueStatus | null
    state: DashboardState | null
    /** The most recent finished optimisation, shown while nothing runs so the panel is never blank. */
    lastResult?: OptimisationResult | null
  } = $props()

  let lastTitle = $derived(lastResult ? mediaTitle(lastResult.relativePath) : null)

  // The stage a job reports is not always the stage its status names: a job selecting a
  // per-title quality is measuring candidates, not probing the source, and saying "probing"
  // sent people looking for a disk problem that was not there.
  function stageLabel(job: Job): string {
    if (isJobSuspended(job, queue)) return i18n.m.queue.now_paused
    if (job.finalizing) return i18n.m.queue.phase_finalizing
    const phase = verificationPhase(job)
    if (phase === 'waiting') return i18n.m.queue.status_awaitingverification
    if (phase === 'evidence') return i18n.m.queue.phase_evidence
    if (phase === 'media') return i18n.m.queue.phase_media
    if (job.workerName && job.remoteStage) {
      if (job.remoteStage === 'Measuring') return i18n.m.workers.stage_measuring
      const remote = i18n.m.dashboard.remote_stage as Record<string, string>
      return remote[job.remoteStage] ?? job.remoteStage
    }
    const local = i18n.m.dashboard.local_stage as Record<string, string>
    return local[job.status] ?? job.status
  }

  function locationLabel(job: Job): string {
    const location = jobLocation(job)
    return location === 'worker' ? job.workerName ?? i18n.m.queue.lane_workers
      : location === 'transfer' ? i18n.m.queue.location_transfer
      // Back from a worker and waiting here: say whose output it is, or it reads as local work.
      : job.workerName && !job.remoteStage && verificationPhase(job) === 'waiting' ? t(i18n.m.queue.now_returned, { worker: job.workerName })
      : i18n.m.dashboard.this_server
  }

  // Speed and time left are the server's own measurements. Nothing is estimated here, so a job
  // the encoder has not reported on shows neither.
  function pace(job: Job, lead: boolean): string {
    const live = telemetry[job.id]
    if (!live || !isEncoding(job) || isJobSuspended(job, queue)) return ''
    return [
      lead && live.speed != null ? speedLabel(live.speed) : null,
      live.finishing ? i18n.m.queue.finishing : live.etaSeconds != null ? remainingLabel(live.etaSeconds) : null,
    ].filter(Boolean).join(' · ')
  }

  function fileName(path: string | null): string {
    if (!path) return i18n.m.dashboard.unnamed_file
    const parts = path.split('/')
    return parts[parts.length - 1] || path
  }

  // The server sends either a library mode as its enum name or the encoder's own rate control.
  // Read the first out in words rather than PascalCase, and the second as the code it is.
  function qualityMode(mode: string | null): string | null {
    if (!mode) return null
    const modes = i18n.m.dashboard.quality_mode as Record<string, string>
    return modes[mode] ?? encoderQualityControl(mode) ?? mode
  }

  // What the bar's colour and its grey track stand for, with the job's own figures.
  function progressHint(pct: number | null, tone: keyof typeof STAGE_TONE, rate: string): string {
    const progress = pct !== null && pct > 0
      ? t(tone === 'paused' ? i18n.m.dashboard.bar_progress_paused : i18n.m.dashboard.bar_progress, { percent: pct, remaining: 100 - pct })
      : tone === 'live' ? i18n.m.dashboard.bar_progress_running
      : i18n.m.dashboard.bar_progress_waiting
    return [progress, rate].filter(Boolean).join(' · ')
  }

  // A quality chip that already reads "ICQ 24" or "CRF 24" has named its mode, so the mode is
  // only given a capsule of its own when it says something the chip does not.
  function unnamedMode(mode: string | null, chip: string | null): string | null {
    const label = qualityMode(mode)
    return label && !chip?.startsWith(`${label} `) ? label : null
  }

  const STAGE_TONE = { live: 'text-accent', paused: 'text-warn', failed: 'text-bad', waiting: 'text-ink-2' } as const

  // A dashboard answers a question at a glance, so the list is capped and says what it is
  // hiding. Real servers routinely carry a dozen or more outstanding jobs — thirteen the day
  // this was written — which would push everything below it off the screen.
  const MAX_ROWS = 6
  let shown = $derived(jobs.slice(0, MAX_ROWS))
  let hidden = $derived(Math.max(0, jobs.length - MAX_ROWS))
</script>

<!-- The layout follows the card's own width, not the window's. -->
<section class="@container card" aria-labelledby="in-flight-heading">
  <PanelHeader as="h2" id="in-flight-heading" title={i18n.m.dashboard.in_flight} info={i18n.m.dashboard.info_in_flight}>
    {#snippet trailing()}
      <span class="text-xs tabular-nums text-ink-3">
        {t(i18n.m.dashboard.in_flight_counts, {
          running: jobs.length.toLocaleString(),
          queued: (queueState?.queued ?? 0).toLocaleString(),
        })}
      </span>
    {/snippet}
  </PanelHeader>

  {#if jobs.length === 0}
    <!-- An empty list is not an error, and it is not the same as an idle server. The status bar
         has already said which; this repeats the consequence where a reader is looking for work,
         rather than leaving a blank panel. -->
    {@const holds = queueState?.kind === 'blocked' ? counts.queue?.playbackHolds ?? [] : []}
    {#if holds.length > 0}
      <!-- Playback is the reason nothing runs, so show what is playing rather than a sentence about it. -->
      <div class="px-4 pt-5" class:pb-5={!lastResult}>
        <p class="text-sm font-semibold text-ink">{i18n.m.queue.playback_waiting_title}</p>
        <p class="mt-0.5 text-xs text-ink-3">{i18n.m.queue.playback_waiting_hint}</p>
        <PlaybackHolds {holds} />
      </div>
    {:else if queueState?.kind !== 'idle' || !lastResult}
      <p class="px-4 pt-5 text-sm text-ink-3" class:pb-5={!lastResult}>
        {#if queueState?.kind === 'idle'}
          {i18n.m.dashboard.in_flight_idle}
        {:else if queueState?.detail}
          {queueState.detail}
        {:else}
          {i18n.m.dashboard.in_flight_none}
        {/if}
      </p>
    {/if}
    {#if lastResult && lastTitle}
      <!-- While nothing runs, the last finished title stands in for the work, so the panel
           answers "what has it been doing?" instead of sitting empty. -->
      <section class="flex items-center gap-3 p-4 @min-[26rem]:gap-4 @max-[26rem]:[&_[data-thumbnail]]:h-27 @max-[26rem]:[&_[data-thumbnail]]:w-18" aria-label={i18n.m.dashboard.last_finished}>
        <Thumbnail mediaFileId={lastResult.mediaFileId} size="lg" />
        <span class="flex min-w-0 flex-1 flex-col gap-1 wrap-anywhere">
          <span class="text-xs font-semibold text-accent">{i18n.m.dashboard.last_finished}</span>
          <strong class="truncate text-title font-semibold text-ink">{lastTitle.primary ?? i18n.m.dashboard.unnamed_file}</strong>
          {#if lastTitle.episode}<span class="text-sm text-ink-2">{[lastTitle.episode, lastTitle.secondary].filter(Boolean).join(' · ')}</span>{/if}
          <span class="mt-1.5 flex flex-wrap items-center justify-between gap-x-1 text-sm tabular-nums text-ink-2">{formatSize(lastResult.sourceSizeBytes)} → {formatSize(lastResult.outputSizeBytes)} <SizeChange sourceSizeBytes={lastResult.sourceSizeBytes} outputSizeBytes={lastResult.outputSizeBytes} class="font-semibold" /></span>
          <SizeMeter source={lastResult.sourceSizeBytes} output={lastResult.outputSizeBytes} />
          <span class="mt-1 text-xs text-balance text-ink-3">{[lastResult.libraryName, lastResult.workerName ?? i18n.m.dashboard.this_server, formatDateTime(lastResult.finishedAt, new Date(), i18n.locale)].filter(Boolean).join(' · ')}</span>
        </span>
      </section>
    {/if}
  {:else}
    <!-- The first job leads across the card and the rest sit in pairs beneath it. -->
    <ul class="flight-grid" class:flight-many={shown.length > 4}>
      {#each shown as job, index (job.id)}
        {@const lead = index === 0}
        {@const title = mediaTitle(job.relativePath)}
        {@const tone = jobStageTone(job, queue)}
        {@const pct = jobPercent(job)}
        {@const quality = job.effectiveVideoQuality != null ? qualityChipLabel(job.videoQualityMode, job.effectiveVideoQuality) : null}
        {@const modeLabel = unnamedMode(job.videoQualityMode, quality)}
        {@const place = jobLocation(job)}
        {@const rate = pace(job, lead)}
        <li class="flight-card" class:flight-lead={lead} class:flight-wide={!lead && shown.length % 2 === 0 && index === shown.length - 1}>
          <FilmBackdrop mediaFileId={job.mediaFileId} mediaKind={job.mediaKind} progress={job.progress} />
          <div class="flight-title">
            <!-- Music and photographs have no film still to be known by, so they keep their cover. -->
            {#if job.mediaKind !== 'Video'}<Thumbnail mediaFileId={job.mediaFileId} size={lead ? 'md' : 'sm'} />{/if}
            <h3 class="min-w-0 flex-1">
              <button
                type="button"
                class="touch-target block w-full rounded-sm text-left text-ink hover:underline focus-ring"
                onclick={() => router.go('/queue')}
                title={job.relativePath ?? undefined}
              ><span class="line-clamp-2 font-semibold {lead ? 'text-display' : 'text-body'}">{title.primary ?? fileName(job.relativePath)}</span>{#if title.episode}{' '}<span class="line-clamp-1 text-ink-2 {lead ? 'text-sm' : 'text-xs'}">{[title.episode, title.secondary].filter(Boolean).join(' · ')}</span>{/if}</button>
            </h3>
          </div>

          <div class="flex flex-wrap gap-1.5">
            <span class="flight-pill">
              {#if place === 'container'}<Icon name="server" class="h-3 w-3 flex-none text-ink-3" />
              {:else}<OsLogo system={workers.find((worker) => worker.name === job.workerName)?.operatingSystem} class="h-3 w-3 flex-none text-ink-3" />{/if}
              <span class="min-w-0 font-semibold [overflow-wrap:anywhere]">{locationLabel(job)}</span>
            </span>
            {#if job.videoEncoder && (lead || !quality)}
              <span class="flight-pill"><span class="font-mono">{job.videoEncoder}</span>{#if quality}<span class="tabular-nums">{quality}</span>{/if}</span>
            {:else if quality}
              <span class="flight-pill tabular-nums" title={job.videoEncoder ?? undefined}>{quality}</span>
            {/if}
            {#if modeLabel}
              <!-- A value is never left to explain itself: a bare "ICQ" reads as a stray word. -->
              <dl class="flight-pill m-0">
                <dt class="text-ink-3">{i18n.m.dashboard.in_flight_quality_mode}</dt>
                <dd class="m-0">{modeLabel}</dd>
              </dl>
            {/if}
            {#if job.qualityRetryCount > 0}
              <span class="flight-pill text-warn">{t(i18n.m.dashboard.retry_count, { count: job.qualityRetryCount.toLocaleString() })}</span>
            {/if}
          </div>

          <div class="flight-foot" {@attach barHint(() => progressHint(pct, tone, rate))}>
            <div class="mb-2 flex flex-wrap items-end gap-x-3 gap-y-1">
              {#if pct !== null && pct > 0}<span class="font-semibold tabular-nums text-ink {lead ? 'text-display' : 'text-title'}">{pct}%</span>{/if}
              <span class="flex min-w-0 items-center gap-1.5 pb-0.5 text-micro font-semibold {STAGE_TONE[tone]}" data-stage-tone={tone}>
                {#if tone === 'live'}<span class="h-1.5 w-1.5 flex-none live-marker animate-pulse rounded-full bg-accent" aria-hidden="true"></span>
                {:else if tone === 'paused'}<span class="h-1.5 w-1.5 flex-none rounded-full bg-warn" aria-hidden="true"></span>{/if}
                <span class="inline-block min-w-0 first-letter:uppercase">{stageLabel(job)}</span>
              </span>
              {#if rate}<span class="ml-auto pb-0.5 text-xs tabular-nums text-ink-2" data-flight-pace>{rate}</span>{/if}
            </div>
            <div
              class="progress-track"
              role="progressbar"
              aria-label={i18n.m.queue.col_progress}
              aria-valuemin="0"
              aria-valuemax="100"
              aria-valuenow={pct ?? undefined}
              aria-valuetext={tone === 'paused' ? i18n.m.queue.now_paused : pct === null ? stageLabel(job) : undefined}
            >
              {#if pct !== null && pct > 0}
                <div class="progress-fill"
                  class:progress-fill-paused={tone === 'paused'}
                  class:progress-fill-encoding={isEncoding(job) && tone === 'live' && !job.finalizing}
                  style:width={`${pct}%`}></div>
              {:else if tone === 'live'}
                <!-- A running stage with no percentage of its own gets the indeterminate sweep
                     rather than a bar frozen at zero, which reads as stalled. Waiting and paused
                     work stays still: motion is kept for what is actually moving. -->
                <div class="progress-indeterminate"></div>
              {/if}
            </div>
          </div>
        </li>
      {/each}
    </ul>
    {#if hidden > 0}
      <button
        type="button"
        class="touch-target hairline-t w-full px-4 py-2.5 text-left text-xs text-ink-3 transition-colors hover:text-accent focus-ring-inset"
        onclick={() => router.go('/queue')}
      >{t(i18n.m.dashboard.in_flight_more, { count: hidden.toLocaleString() })}</button>
    {/if}
  {/if}
</section>
