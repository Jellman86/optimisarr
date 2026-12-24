<script lang="ts">
  // The Linux sidecar's own page. It says what this worker is doing for the server, in the main
  // app's language: the same Pulse mark, the same status strip, the same
  // working-job card with artwork and a live frame. It can pair an unpaired worker and nothing
  // else; pausing, scheduling and revoking stay on the server.
  import { onMount } from 'svelte'
  import { formatSize } from './lib/format'
  import { colourSchemes } from './lib/theme'
  import { t } from './lib/i18n/interpolate'
  import { i18n } from './lib/i18n/i18n.svelte'
  import { theme } from './lib/stores/ui.svelte'
  import { brandAsset } from './lib/brand-style'
  import LoadMeter from './lib/components/LoadMeter.svelte'
  import BrandCanvas from './lib/components/BrandCanvas.svelte'
  import Toggle from './lib/components/Toggle.svelte'
  import Chip from './lib/components/Chip.svelte'
  import Icon from './lib/components/Icon.svelte'
  import OkMark from './lib/components/OkMark.svelte'
  import PanelHeader from './lib/components/PanelHeader.svelte'
  import {
    createSpeedTracker, encodedPercent, formatPairingCode, isCompletePairingCode,
    remainingSeconds, serverHost, sinceLabel, stageIndex, stageViews, timecode, workerState,
  } from './lib/sidecar-view'

  type SourceMedia = { videoCodec: string | null; width: number | null; height: number | null; durationSeconds: number | null;
    audioCodecs: string | null; pixelFormat: string | null }
  type Job = { jobId: number; title: string; encoder: string; stage: string; encodedSeconds: number | null;
    kind?: string; sourceBytes: number | null; outputExtension: string | null; hardwareDecoder: string | null; previewRevision: number;
    hasArtwork: boolean; startedAt: string | null; sourceMedia: SourceMedia | null }
  type Snapshot = {
    name: string; state: string; serverAddress: string | null; scratchPath: string;
    storage: { kind: string; freeBytes: number; totalBytes: number }; concurrency: number;
    capabilities: { videoEncoders: string[]; audioEncoders?: string[]; hardwareDecoders: string[]; vmaf: string } | null;
    jobs: Job[]; recent: { jobId: number; title: string; delivered: boolean; finishedAt: string }[];
    metrics: { cpuPercent: number | null; gpuPercent: number | null; gpuEngine: string | null; sampledAt: string } | null;
    version: string; brandStyle: string; colourScheme?: string | null;
    pairing: { required: boolean; configuredServer: string | null; inProgress: boolean; problem: string | null };
    update: { version: string; releaseUrl: string } | null;
  }

  let status = $state<Snapshot | null>(null)
  let error = $state(false)
  let loading = $state(true)
  let now = $state(Date.now())
  let speeds = $state<Record<number, number | null>>({})
  const tracker = createSpeedTracker()
  // The page's copy, in the reader's language; every label below comes from this.
  const copy = $derived(i18n.m.sidecar)
  const stages = $derived(stageViews(copy))
  let lastServerScheme: string | null = null
  let request: AbortController | null = null
  let timer: ReturnType<typeof setTimeout>
  let disposed = false
  // The theme control names the setting it holds, not the scheme it would switch to: the page
  // follows the system, or it is pinned to one scheme.
  const themeLabel = $derived(theme.mode === 'system' ? i18n.m.nav.theme_system : theme.isDark ? i18n.m.nav.theme_dark : i18n.m.nav.theme_light)

  let serverInput = $state('')
  let codeInput = $state('')
  let pairing = $state(false)
  let pairProblem = $state<string | null>(null)

  const working = $derived((status?.jobs.length ?? 0) > 0)
  const view = $derived(status ? workerState(status.state, status.jobs.length, copy) : null)
  const host = $derived(serverHost(status?.serverAddress))
  const server = $derived.by(() => {
    try {
      const url = new URL(status?.serverAddress ?? '')
      return ['https:', 'http:'].includes(url.protocol) && !url.username && !url.password ? url.href : null
    } catch { return null }
  })
  const workersPage = $derived(server ? `${server.replace(/\/$/, '')}/#/settings/workers` : null)
  const usedStorage = $derived(status ? Math.max(0, status.storage.totalBytes - status.storage.freeBytes) : 0)
  const storagePercent = $derived(status && status.storage.totalBytes > 0 ? Math.round((usedStorage / status.storage.totalBytes) * 100) : 0)
  const configuredServer = $derived(status?.pairing.configuredServer ?? null)
  const canPair = $derived(!pairing && isCompletePairingCode(codeInput) && (configuredServer != null || /^https?:\/\/\S+$/i.test(serverInput.trim())))

  const percent = (value: number | null | undefined) => value != null && Number.isFinite(value) ? Math.round(Math.max(0, Math.min(100, value))) : null
  // Snippets do not keep the template's narrowing of status, so the header's figure is derived here.
  const slotSummary = $derived(status
    ? t(status.concurrency === 1 ? copy.slots.one : copy.slots.other, { count: status.jobs.length, total: status.concurrency })
    : '')
  const cpu = $derived(percent(status?.metrics?.cpuPercent))
  const gpu = $derived(percent(status?.metrics?.gpuPercent))

  // The tab's icon follows the page: the server's mark, lit while work is running.
  $effect(() => {
    const href = brandAsset(theme.isDark, working, true, theme.scheme)
    for (const link of document.querySelectorAll<HTMLLinkElement>('link[rel~="icon"]')) link.href = href
  })

  async function refresh() {
    clearTimeout(timer)
    if (document.hidden) { timer = setTimeout(refresh, 2000); return }
    request?.abort()
    const controller = new AbortController()
    request = controller
    const timeout = setTimeout(() => controller.abort(), 10000)
    try {
      const response = await fetch('/api/sidecar/status', { signal: controller.signal, cache: 'no-store' })
      if (!response.ok) throw new Error('Status unavailable')
      const next: Snapshot = await response.json()
      if (disposed) return
      const at = Date.now()
      const nextSpeeds: Record<number, number | null> = {}
      for (const job of next.jobs ?? []) nextSpeeds[job.jobId] = job.stage === 'Encoding' ? tracker.observe(job.jobId, job.encodedSeconds, at) : null
      tracker.forget((next.jobs ?? []).map((job) => job.jobId))
      status = next
      if (next.colourScheme && next.colourScheme !== lastServerScheme) {
        lastServerScheme = next.colourScheme
        theme.applyServerScheme(next.colourScheme)
      }
      speeds = nextSpeeds
      now = at
      error = false
    } catch { if (!disposed && request === controller) error = true }
    finally {
      clearTimeout(timeout)
      // A newer read replaced this one; it owns the page and the next poll.
      if (request !== controller) return
      loading = false
      if (!disposed) timer = setTimeout(refresh, 2000)
    }
  }

  async function pair(event: SubmitEvent) {
    event.preventDefault()
    if (!canPair) return
    pairing = true
    pairProblem = null
    const controller = new AbortController()
    // The first pairing can wait for this machine's hardware check, which runs real encodes.
    const timeout = setTimeout(() => controller.abort(), 180000)
    try {
      const response = await fetch('/api/sidecar/pair', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, signal: controller.signal,
        body: JSON.stringify({ server: configuredServer ? null : serverInput.trim(), code: codeInput }),
      })
      if (!response.ok) {
        const body = await response.json().catch(() => null) as { error?: string } | null
        pairProblem = body?.error ?? i18n.m.sidecar.pair.failed
      } else {
        codeInput = ''
      }
    } catch {
      pairProblem = i18n.m.sidecar.pair.lost_contact
    } finally {
      clearTimeout(timeout)
      pairing = false
      void refresh()
    }
  }

  onMount(() => {
    void refresh()
    const clock = setInterval(() => { now = Date.now() }, 1000)
    return () => { disposed = true; clearTimeout(timer); clearInterval(clock); request?.abort() }
  })
</script>

<svelte:head><title>{status ? t(copy.title_named, { name: status.name }) : copy.title}</title></svelte:head>

<div class="mx-auto max-w-300 px-6 pb-8 max-sm:px-4 max-sm:pb-6">
  <header class="flex items-center justify-between gap-4 pb-4 pt-5">
    <div class="flex min-w-0 items-center gap-3">
      <BrandCanvas {working} dark={theme.isDark} scheme={theme.scheme} class="h-11 w-11 flex-none" />
      <div class="min-w-0">
        <p class="text-title font-semibold leading-tight tracking-tight text-ink">Optimisarr</p>
        <p class="label mb-0 mt-0.5 whitespace-nowrap">{copy.subtitle}</p>
      </div>
    </div>
    <div class="flex items-center gap-2">
      {#if server}
        <a class="btn btn-tinted whitespace-nowrap" href={server}><span><span class="hidden sm:inline">{copy.open}{' '}</span>Optimisarr</span><Icon name="arrow-up-right" class="h-3.5 w-3.5" /></a>
      {/if}
      <button class="btn btn-ghost btn-icon" onclick={() => theme.toggle()} aria-label={themeLabel} title={themeLabel}>
        <Icon name={theme.icon} class="h-4 w-4" />
      </button>
    </div>
  </header>

  <main class="flex flex-col gap-4">
    {#if error}
      <section class="card p-5" role="alert">
        <h1 class="flex items-center gap-2 text-base font-semibold text-bad"><Icon name="warning" class="h-4 w-4" />{copy.error.title}</h1>
        <p class="mt-1 text-sm text-ink-2">{copy.error.detail}</p>
        <button class="btn mt-4" onclick={refresh}><Icon name="retry" class="h-4 w-4" />{copy.retry}</button>
      </section>
    {:else if loading}
      <section class="card flex items-center gap-3 p-5 text-sm text-ink-2" role="status">
        <span class="h-2 w-2 live-marker animate-pulse rounded-full bg-accent" aria-hidden="true"></span>{copy.loading}
      </section>
    {:else if status && view}
      <!-- The main app's status strip: one state over why, and the few numbers that explain it. -->
      <section class="status-strip card" aria-label={copy.state.aria}>
        <div class="status-strip-state">
          {#if view.tone === 'ok' || view.tone === 'live'}
            <span class="fleet-dot fleet-online" class:live-marker={working} class:animate-pulse={working} aria-hidden="true"></span>
          {:else if status.state === 'Unreachable' || view.tone === 'idle'}
            <span class="fleet-dot" aria-hidden="true"></span>
          {:else}
            <span class="h-2 w-2 flex-none rounded-full {view.tone === 'warn' ? 'bg-warn' : 'bg-bad'}" aria-hidden="true"></span>
          {/if}
          <div class="status-strip-text">
            <span class="sr-only">{copy.state.prefix}</span>
            <span class="status-strip-label text-sm font-semibold {view.tone === 'live' || view.tone === 'ok' ? 'text-accent' : view.tone === 'warn' ? 'text-warn' : view.tone === 'bad' ? 'text-bad' : 'text-ink'}">{view.label}</span>
            <span class="status-strip-reason text-label">{view.detail}</span>
          </div>
        </div>
        <div class="status-strip-fact"><span class="label mb-0">{copy.slots.label}</span><span class="text-sm font-semibold tabular-nums text-ink">{status.jobs.length} / {status.concurrency}</span></div>
        {#each ['cpu', 'gpu'] as const as resource}
          {@const reading = resource === 'cpu' ? cpu : gpu}
          <div class="status-strip-fact tabular-nums">
            <span class="grid gap-1">
              <span class="flex items-baseline justify-between gap-2 text-sm font-semibold text-ink">
                <span class="label mb-0">{resource.toUpperCase()}</span>
                {reading != null ? reading + '%' : '—'}
              </span>
              {#if reading != null}<LoadMeter {resource} percent={reading} compact />{/if}
            </span>
            {#if resource === 'gpu' && status.metrics?.gpuEngine}
              <span class="text-xs text-ink-3" data-gpu-engine>{t(copy.gpu_engine, { engine: status.metrics.gpuEngine })}</span>
            {/if}
          </div>
        {/each}
        <div class="status-strip-fact status-strip-optional"><span class="label mb-0">{status.storage.kind === 'RAM' ? copy.free_in_ram : copy.free_in_disk}</span><span class="text-sm font-semibold tabular-nums text-ink">{formatSize(status.storage.freeBytes)}</span></div>
      </section>

      {#if status.update}
        <p class="callout tone-info flex flex-wrap items-center gap-x-3 gap-y-1">
          <Icon name="download" class="h-4 w-4" />
          <span>{t(copy.update.available, { version: status.update.version, current: status.version })}</span>
          <a class="focus-ring hit-target inline-flex items-center rounded-sm font-semibold underline" href={status.update.releaseUrl} rel="noreferrer">{copy.update.release_notes}</a>
        </p>
      {/if}

      {#if status.pairing.required}
        <div class="grid grid-cols-1 gap-4 md:grid-cols-[minmax(0,1.4fr)_minmax(0,1fr)]">
          <section class="card p-5 sm:p-6" aria-labelledby="pair-title">
            <p class="label">{copy.pair.label}</p>
            <h1 id="pair-title" class="text-2xl font-semibold tracking-tight text-ink">{t(copy.pair.title, { name: status.name })}</h1>
            <p class="mt-1 text-sm text-ink-2">{copy.pair.intro}</p>
            <!-- Each step's number is an ordinal on a quiet well, not a link, so it reads in ink. -->
            <ol class="mt-4 flex flex-col gap-2.5 text-sm text-ink-2">
              <li class="flex items-start gap-3"><span class="grid h-5.5 w-5.5 flex-none place-items-center rounded-full bg-sunken text-micro font-semibold tabular-nums text-ink-2 shadow-[var(--inset-1)]">1</span><span>{copy.pair.step1_prefix}{' '}<strong>{copy.pair.settings_workers}</strong>{' '}{copy.pair.step1_mid}{' '}<strong>{copy.pair.sidecar_button}</strong>{copy.pair.step1_suffix}</span></li>
              <li class="flex items-start gap-3"><span class="grid h-5.5 w-5.5 flex-none place-items-center rounded-full bg-sunken text-micro font-semibold tabular-nums text-ink-2 shadow-[var(--inset-1)]">2</span><span>{copy.pair.step2}</span></li>
            </ol>
            <form class="mt-5 flex flex-col gap-4" onsubmit={pair}>
              <div>
                <label class="label" for="pair-server">{copy.pair.server_address}</label>
                {#if configuredServer}
                  <input id="pair-server" class="input font-mono" value={configuredServer} readonly aria-describedby="pair-server-note" />
                  <p id="pair-server-note" class="mt-1 text-xs text-ink-3">{copy.pair.server_env_note}</p>
                {:else}
                  <input id="pair-server" class="input font-mono" type="url" inputmode="url" autocomplete="url" spellcheck="false"
                    placeholder="https://optimisarr.example.com" bind:value={serverInput} disabled={pairing} />
                {/if}
              </div>
              <div>
                <label class="label" for="pair-code">{copy.pair.code}</label>
                <input id="pair-code" class="input code-input font-mono" inputmode="numeric" autocomplete="one-time-code" spellcheck="false"
                  placeholder="0000 0000" maxlength="9" value={codeInput} disabled={pairing}
                  aria-invalid={pairProblem ? 'true' : undefined} aria-describedby={pairProblem || status.pairing.problem ? 'pair-problem' : undefined}
                  oninput={(event) => { codeInput = formatPairingCode(event.currentTarget.value); event.currentTarget.value = codeInput }} />
              </div>
              {#if pairProblem ?? status.pairing.problem}
                <p id="pair-problem" class="callout tone-bad" role="alert">{pairProblem ?? status.pairing.problem}</p>
              {/if}
              <div class="flex flex-wrap items-center gap-3">
                <button class="btn btn-primary" type="submit" disabled={!canPair} aria-busy={pairing}>
                  {#if pairing}<span class="h-2 w-2 animate-pulse rounded-full bg-white" aria-hidden="true"></span>{copy.pair.busy}{:else}{copy.pair.action}{/if}
                </button>
                {#if pairing && !status.capabilities}
                  <span class="text-xs text-ink-3" role="status">{copy.pair.hardware_check}</span>
                {/if}
              </div>
            </form>
          </section>

          <section class="card p-5 sm:p-6" aria-labelledby="pair-promise">
            <p class="label">{copy.pair.once_paired}</p>
            <h2 id="pair-promise" class="text-base font-semibold text-ink">{copy.pair.stays_in_charge}</h2>
            <!-- Promises, not states or links, so the glyphs stay quiet: only the verified one wears the ok mark. -->
            <ul class="mt-3.5 flex flex-col gap-3 text-sm text-ink-2">
              <li class="flex items-start gap-2.5"><Icon name="shield-check" class="mt-0.5 h-4 w-4 flex-none text-ink-3" /><span>{copy.pair.promise_copy}</span></li>
              <li class="flex items-start gap-2.5"><OkMark class="mt-0.5 h-4 w-4" /><span>{copy.pair.promise_verified}</span></li>
              <li class="flex items-start gap-2.5"><Icon name="server" class="mt-0.5 h-4 w-4 flex-none text-ink-3" /><span>{copy.pair.promise_revoke_prefix}{' '}<strong>{copy.pair.settings_workers}</strong>{copy.pair.promise_revoke_suffix}</span></li>
            </ul>
            <p class="label mt-5">{copy.pair.proved_here}</p>
            {#if status.capabilities}
              <div class="flex flex-wrap gap-1.5">{#each status.capabilities.videoEncoders as encoder}<Chip mono>{encoder}</Chip>{:else}<span class="text-sm text-ink-3">{copy.pair.no_video_encoder}</span>{/each}</div>
            {:else}
              <p class="flex items-center gap-2 text-sm text-ink-3"><span class="h-1.5 w-1.5 live-marker animate-pulse rounded-full bg-accent" aria-hidden="true"></span>{copy.pair.testing_encodes}</p>
            {/if}
          </section>
        </div>
      {:else}
        <section class="card" aria-labelledby="work-title">
          <PanelHeader title={copy.flight.title} id="work-title" as="h1">
            {#snippet trailing()}
              <span class="text-xs tabular-nums text-ink-3">{slotSummary}{#if host}{' · '}{copy.flight.for_host}{' '}<span class="break-all font-mono">{host}</span>{/if}</span>
            {/snippet}
          </PanelHeader>
          {#each status.jobs as job (job.jobId)}
            {@const step = stageIndex(job.stage)}
            {@const duration = job.sourceMedia?.durationSeconds ?? null}
            {@const progress = job.stage === 'Encoding' ? encodedPercent(job.encodedSeconds, duration) : null}
            {@const speed = speeds[job.jobId] ?? null}
            {@const left = job.stage === 'Encoding' ? remainingSeconds(job.encodedSeconds, duration, speed) : null}
            <article class="job" aria-label={job.title}>
              <div class="poster" data-thumbnail>
                {#if job.hasArtwork}<img src={`/api/sidecar/jobs/${job.jobId}/artwork`} alt="" loading="lazy" />{:else}<Icon name={job.kind === 'Audio' ? 'waveform' : 'film'} class="h-5 w-5 text-ink-5" />{/if}
              </div>
              <div class="min-w-0">
                <div class="flex flex-wrap items-center gap-2">
                  <span class="inline-flex items-center gap-1.5 text-micro font-medium text-accent"><span class="h-1.5 w-1.5 live-marker animate-pulse rounded-full bg-accent" aria-hidden="true"></span>{stages[step].active}</span>
                  <Chip mono>{job.encoder}</Chip>
                  {#if job.hardwareDecoder}<Chip tone="accent">{copy.flight.gpu_decode} <span class="font-mono">{job.hardwareDecoder}</span></Chip>{:else}<Chip tone="muted">{copy.flight.software_decode}</Chip>{/if}
                  {#if job.startedAt}<span class="ml-auto text-micro tabular-nums text-ink-3">{t(copy.flight.on_this_worker, { time: sinceLabel(job.startedAt, now) })}</span>{/if}
                </div>
                <h2 class="job-title">{job.title}</h2>
                <div class="progress-track" role="progressbar" aria-label={t(copy.flight.progress_for, { title: job.title })} aria-valuemin="0" aria-valuemax="100" aria-valuenow={progress != null ? Math.floor(progress) : undefined} aria-valuetext={progress == null ? stages[step].doing : undefined}>
                  {#if progress != null}<div class="progress-fill progress-fill-encoding" style:width={`${progress}%`}></div>{:else}<div class="progress-indeterminate"></div>{/if}
                </div>
                <div class="readout">
                  {#if progress != null}
                    <strong>{t(copy.flight.percent_encoded, { percent: Math.floor(progress) })}</strong>
                    <span>{timecode(job.encodedSeconds)} / {timecode(duration)}</span>
                    {#if speed != null}<span>{speed.toFixed(speed < 10 ? 2 : 1)}×</span>{/if}
                    {#if left != null}<span class="ml-auto">{left < 60 ? t(copy.flight.left_seconds, { seconds: Math.round(left) }) : t(copy.flight.left_minutes, { minutes: Math.round(left / 60) })}</span>{/if}
                  {:else if job.stage === 'Encoding' && job.encodedSeconds != null}
                    <strong>{t(copy.flight.encoded_time, { time: timecode(job.encodedSeconds) })}</strong>
                  {/if}
                </div>
                <p class="text-xs text-ink-3">{stages[step].doing}</p>
                <ol class="job-stages mt-4 max-sm:grid-cols-2" aria-label={copy.flight.stages_label}>
                  {#each stages as stage, index}
                    <li class:stage-done={index < step} class:stage-current={index === step} aria-current={index === step ? 'step' : undefined}>{#if index < step}<OkMark />{:else if index === step}<span class="stage-live" aria-hidden="true"></span>{:else}<span class="stage-pending" aria-hidden="true"></span>{/if}<span class="min-w-0">{stage.label}{#if index < step}<span class="sr-only"> {copy.flight.stage_done}</span>{/if}</span></li>
                  {/each}
                </ol>
                <div class="mt-4 flex flex-wrap gap-x-4 gap-y-1.5 text-caption tabular-nums text-ink-3">
                  {#if job.sourceMedia?.videoCodec}<span class="font-mono">{job.sourceMedia.videoCodec.toUpperCase()}</span>{/if}
                  {#if job.sourceMedia?.width && job.sourceMedia.height}<span>{job.sourceMedia.width} × {job.sourceMedia.height}</span>{/if}
                  {#if duration}<span>{timecode(duration)}</span>{/if}
                  {#if job.sourceBytes}<span>{formatSize(job.sourceBytes)}</span>{/if}
                  {#if job.sourceMedia?.pixelFormat}<span class="font-mono">{job.sourceMedia.pixelFormat}</span>{/if}
                  {#if job.sourceMedia?.audioCodecs}<span>{copy.flight.audio} <span class="font-mono">{job.sourceMedia.audioCodecs}</span></span>{/if}
                  {#if job.outputExtension}<span>→ <span class="font-mono">{job.outputExtension.toUpperCase()}</span></span>{/if}
                  <span>{t(copy.flight.job_number, { id: job.jobId })}</span>
                </div>
              </div>
              <figure class="frame" class:audio-spectrum={job.kind === 'Audio'} class:frame-empty={job.previewRevision === 0 && job.kind !== 'Audio'}>
                {#if job.previewRevision > 0}
                  <img src={`/api/sidecar/jobs/${job.jobId}/preview?v=${job.previewRevision}`} alt={job.kind === 'Audio' ? t(copy.flight.frame_alt_spectrogram, { title: job.title }) : t(copy.flight.frame_alt_latest, { title: job.title })} />
                  <figcaption class="scheme-dark"><span class="h-1.5 w-1.5 live-marker rounded-full bg-accent" aria-hidden="true"></span>{job.kind === 'Audio' ? copy.flight.source_spectrum : copy.flight.live_frame}</figcaption>
                {:else}
                  <span class="text-xs text-ink-3">{job.kind === 'Audio' ? copy.flight.waiting_spectrum : job.stage === 'FetchingSource' ? copy.flight.waiting_frames : copy.flight.waiting_frame}</span>
                {/if}
              </figure>
              {#if job.kind === 'Audio'}
                <p class="spectrum-caption text-xs text-ink-3">{copy.flight.spectrum_caption}</p>
              {/if}
            </article>
          {:else}
            <div class="px-5 py-8 text-center">
              <p class="text-base font-semibold" class:text-accent={status.state === 'Connected'}>{status.state === 'Connected' ? copy.flight.ready_for_work : view.label}</p>
              <p class="mx-auto mt-1 max-w-xl text-sm text-ink-3">
                {#if status.state === 'Connected'}{copy.flight.empty_connected}
                {:else if status.state === 'Draining'}{copy.flight.empty_draining}
                {:else if status.state === 'Starting'}{copy.flight.empty_starting}
                {:else}{copy.flight.empty_other}{/if}
              </p>
              {#if workersPage}<a class="btn mt-4" href={workersPage}>{t(copy.flight.workers_on, { host: host ?? '' })}<Icon name="arrow-up-right" class="h-3.5 w-3.5" /></a>{/if}
            </div>
          {/each}
        </section>
      {/if}

      <!-- How the work is split, so it is clear what happens here and what never does. -->
      <section class="card" aria-labelledby="flow-title">
        <PanelHeader title={copy.flow.title} id="flow-title" as="h2" />
        <ol class="flow">
          <li class="flow-server"><Icon name="server" class="h-4 w-4" /><span><strong>{copy.flow.server}</strong> {copy.flow.server_picks}</span></li>
          {#each stages as stage, index}
            {@const active = status.jobs.some((job) => stageIndex(job.stage) === index)}
            <li class:flow-active={active}><Icon name={index === 0 ? 'download' : index === 1 ? 'film' : index === 2 ? 'search' : 'upload'} class="h-4 w-4" /><span><strong>{stage.label}</strong> {index === 0 ? copy.flow.copy_here : index === 1 ? copy.flow.on_hardware : index === 2 ? copy.flow.quality_checks : copy.flow.candidate}</span></li>
          {/each}
          <li class="flow-server"><Icon name="shield-check" class="h-4 w-4" /><span><strong>{copy.flow.server}</strong> {copy.flow.server_validates}</span></li>
        </ol>
      </section>

      <div class="grid grid-cols-1 gap-4 md:grid-cols-2 lg:grid-cols-3">
        <section class="card p-5" aria-labelledby="storage-title">
          <p class="label">{copy.storage.label}</p>
          <h2 id="storage-title" class="text-base font-semibold text-ink">{status.storage.kind === 'RAM' ? copy.storage.in_memory : copy.storage.on_disk}</h2>
          <p class="mt-3 text-2xl font-semibold tabular-nums tracking-tight text-ink" data-storage-free>{formatSize(status.storage.freeBytes)} <span class="text-sm font-normal text-ink-3">{copy.storage.free}</span></p>
          <div class="progress-track mt-3" role="meter" aria-label={copy.storage.used_aria} aria-valuemin="0" aria-valuemax="100" aria-valuenow={storagePercent}><div class="progress-fill" style:width={`${storagePercent}%`}></div></div>
          <p class="mt-2 text-xs tabular-nums text-ink-3" data-storage-used>{t(copy.storage.used_of, { used: formatSize(usedStorage), total: formatSize(status.storage.totalBytes) })} · <span class="break-all font-mono">{status.scratchPath}</span></p>
          <p class="mt-3 text-xs leading-relaxed text-ink-3">{status.storage.kind === 'RAM' ? copy.storage.ram_hint : copy.storage.disk_hint}</p>
        </section>

        <section class="card p-5" aria-labelledby="hardware-title">
          <p class="label">{copy.hardware.label}</p>
          <h2 id="hardware-title" class="text-base font-semibold text-ink">{copy.hardware.proved}</h2>
          {#if status.capabilities}
            <p class="label mt-3">{copy.hardware.video_encoders}</p>
            <div class="flex flex-wrap gap-1.5">{#each status.capabilities.videoEncoders as encoder}<Chip mono>{encoder}</Chip>{:else}<span class="text-sm text-ink-3">{copy.hardware.none_available}</span>{/each}</div>
            <p class="label mt-3">{copy.hardware.audio_encoders}</p>
            <div class="flex flex-wrap gap-1.5">{#each status.capabilities.audioEncoders ?? [] as encoder}<Chip mono>{encoder}</Chip>{:else}<span class="text-sm text-ink-3">{copy.hardware.none_reported}</span>{/each}</div>
            <p class="label mt-3">{copy.hardware.hardware_decode}</p>
            <div class="flex flex-wrap gap-1.5">{#each status.capabilities.hardwareDecoders as decoder}<Chip tone="accent" mono>{decoder}</Chip>{:else}<span class="text-sm text-ink-3">{copy.hardware.software_only}</span>{/each}</div>
            <p class="label mt-3">{copy.hardware.quality_measurement}</p>
            <Chip>{status.capabilities.vmaf === 'Cuda' ? 'VMAF · CUDA' : status.capabilities.vmaf === 'Cpu' ? 'VMAF · CPU' : copy.hardware.unavailable}</Chip>
          {:else}
            <p class="mt-3 flex items-center gap-2 text-sm text-ink-3"><span class="h-1.5 w-1.5 live-marker animate-pulse rounded-full bg-accent" aria-hidden="true"></span>{copy.pair.testing_encodes}</p>
          {/if}
        </section>

        <section class="card p-5" aria-labelledby="recent-title">
          <p class="label">{copy.recent.label}</p>
          <h2 id="recent-title" class="text-base font-semibold text-ink">{copy.recent.since_started}</h2>
          {#if status.recent.length}
            <ul class="mt-3 flex flex-col gap-2.5">
              {#each status.recent as item (item.jobId + item.finishedAt)}
                <li class="flex items-start gap-2 text-sm">
                  {#if item.delivered}<OkMark class="mt-0.5 h-4 w-4" />{:else}<Icon name="warning" class="mt-0.5 h-4 w-4 flex-none text-warn" />{/if}
                  <span class="min-w-0 flex-1"><span class="line-clamp-2 break-words text-ink">{item.title}</span><span class="mt-0.5 block text-xs text-ink-3">{item.delivered ? copy.recent.returned : copy.recent.stopped_here}</span></span>
                  <span class="whitespace-nowrap text-micro tabular-nums text-ink-3">{t(copy.recent.ago, { time: sinceLabel(item.finishedAt, now) })}</span>
                </li>
              {/each}
            </ul>
          {:else}
            <p class="mt-3 text-sm text-ink-3">{copy.recent.empty}</p>
          {/if}
        </section>
      </div>

      <footer class="flex flex-wrap items-center justify-between gap-x-6 gap-y-2 px-1 pt-2 text-xs text-ink-3">
        <label class="flex flex-wrap items-center gap-2 text-sm font-medium text-ink-2">
          {i18n.m.settings.colour_scheme}
          <select class="input w-auto" bind:value={theme.scheme}>
            {#each colourSchemes as scheme (scheme)}
              <option value={scheme}>{i18n.m.settings[`scheme_${scheme}`]}</option>
            {/each}
          </select>
        </label>
        <Toggle bind:checked={theme.enhanced} label={i18n.m.settings.colour_blind_mode} />
        <span class="font-mono">{status.name} · v{status.version}</span>
        <span>{copy.footer_note}</span>
      </footer>
    {/if}
  </main>
</div>

<style>
  :global(body) { margin: 0; min-width: 320px; }
  .code-input { font-size: 1.35rem; letter-spacing: .18em; padding-block: .6rem; max-width: 16rem; }
  .job { display: grid; grid-template-columns: 7rem minmax(0, 1fr) minmax(0, 17rem); gap: 1.25rem 1.5rem; padding: 1.25rem 1.25rem 1.4rem; }
  .job + .job { box-shadow: inset 0 1px 0 var(--divide-soft); }
  .poster { width: 7rem; aspect-ratio: 2 / 3; border-radius: .5rem; overflow: hidden; display: grid; place-items: center; background: var(--raised); box-shadow: var(--lift-2); align-self: start; }
  .poster img { width: 100%; height: 100%; object-fit: cover; }
  .job-title { margin: .5rem 0 .9rem; font-size: 1.3rem; line-height: 1.3; letter-spacing: -.025em; font-weight: 600; color: var(--ink); overflow-wrap: anywhere; }
  .readout { display: flex; flex-wrap: wrap; align-items: baseline; gap: .4rem 1rem; margin: .6rem 0 .25rem; font-size: .75rem; color: var(--ink-3); font-variant-numeric: tabular-nums; }
  .readout strong { font-size: 1rem; color: var(--accent); font-weight: 600; }
  .frame { position: relative; margin: 0; aspect-ratio: 16 / 9; border-radius: .6rem; overflow: hidden; display: grid; place-items: center; background: var(--sunken); box-shadow: var(--inset-1); align-self: start; }
  .spectrum-caption { grid-column: 2 / -1; }
  .audio-spectrum { aspect-ratio: 10 / 3; }
  .frame img { width: 100%; height: 100%; object-fit: contain; background: #000; }
  .frame figcaption { position: absolute; left: .5rem; top: .5rem; display: flex; align-items: center; gap: .35rem; padding: .15rem .45rem; border-radius: 999px; background: rgba(0, 0, 0, .72); color: #fff; font: 600 .625rem/1 var(--font-sans); letter-spacing: .08em; text-transform: uppercase; }
  .flow { display: grid; grid-template-columns: repeat(6, minmax(0, 1fr)); gap: .5rem; padding: 1rem; }
  .flow li { display: flex; flex-direction: column; gap: .45rem; padding: .7rem .75rem; border-radius: .6rem; font-size: .75rem; line-height: 1.35; color: var(--ink-3); background: var(--sunken); box-shadow: var(--inset-1); }
  .flow li strong { display: block; font-size: .8125rem; color: var(--ink-2); }
  .flow li :global(svg) { color: var(--ink-4); }
  .flow .flow-server { background: none; box-shadow: inset 0 0 0 1px var(--divide-soft); }
  .flow .flow-server :global(svg) { color: var(--ink-3); }
  .flow .flow-active { background: var(--accent-soft); box-shadow: none; }
  .flow .flow-active strong { color: var(--ink); } .flow .flow-active :global(svg) { color: var(--accent); }
  @media (max-width: 1023px) {
    .job { grid-template-columns: 6rem minmax(0, 1fr); }
    .poster { width: 6rem; }
    .spectrum-caption { grid-column: 1 / -1; }
    .frame { grid-column: 1 / -1; max-width: 26rem; }
    .flow { grid-template-columns: repeat(3, minmax(0, 1fr)); }
  }
  @media (max-width: 639px) {
    .frame-empty { display: none; }
    .job { grid-template-columns: 3.75rem minmax(0, 1fr); padding: 1rem; gap: 1rem; }
    .poster { width: 3.75rem; }
    .job-title { font-size: 1.1rem; }
    .flow { grid-template-columns: repeat(2, minmax(0, 1fr)); }
  }
</style>
