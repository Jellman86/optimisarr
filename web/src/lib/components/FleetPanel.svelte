<script lang="ts">
  // Every machine that can take work, and what each is doing now. This server is a row like any
  // other. What went wrong on them sits behind one button, so a row stays a row.
  import type { Job, Worker } from '../api'
  import { barHint } from '../bar-hint.svelte'
  import { formatDateTime, formatSize, mediaTitle } from '../format'
  import { i18n, plural, t } from '../i18n/i18n.svelte'
  import { jobTitle } from '../job-details'
  import { isWorkingJob } from '../job-presentation'
  import { leadActivity, type LeadCandidate } from '../lead-job'
  import { phaseLabel } from '../lead-labels'
  import { activity } from '../stores/activity.svelte'
  import DetailDialog from './DetailDialog.svelte'
  import Icon from './Icon.svelte'
  import LoadMeter from './LoadMeter.svelte'
  import OsLogo from './OsLogo.svelte'
  import PanelHeader from './PanelHeader.svelte'

  let {
    workers = [],
    workersAvailable = false,
    jobs = [],
    localFreeBytes = null,
  }: {
    workers?: Worker[]
    workersAvailable?: boolean
    /** The jobs running now, here and on workers. */
    jobs?: Job[]
    /** Free space on this server's work disk, when the queue status knows it. */
    localFreeBytes?: number | null
  } = $props()

  type Task = LeadCandidate & { name: string; path?: string }
  type Machine = {
    key: string
    name: string
    worker: Worker | null
    online: boolean
    tasks: Task[]
    cpu: number | null
    gpu: number | null
    freeBytes: number | null
  }

  // A machine that cannot measure itself reports nothing, and is drawn as reporting nothing.
  // "Idle" and "no answer" are different answers to give someone deciding where work should go —
  // and a hardware encode can run on a media engine that reports no utilisation at all, so a low
  // number here never means an unused machine either.
  const percent = (fraction: number | null) => fraction == null ? null : Math.max(0, Math.min(100, Math.round(fraction * 100)))

  // The programme and its episode are enough to know a job by here; the whole path is in the tooltip.
  function taskName(id: number, relativePath: string | null): { name: string; path?: string } {
    const { primary, episode } = mediaTitle(relativePath)
    return { name: primary ? [primary, episode].filter(Boolean).join(' ') : jobTitle({ id, relativePath }), path: relativePath ?? undefined }
  }

  let active = $derived(workers.filter((worker) => !worker.revokedAt))
  let machines = $derived<Machine[]>([
    {
      key: 'server',
      name: i18n.m.dashboard.this_server,
      worker: null,
      online: true,
      // A job keeps its worker's name after coming back, so ask where it is now, not who it names.
      tasks: jobs.filter((job) => isWorkingJob(job) && leadActivity(job).place === 'server').map((job) => ({ ...job, ...taskName(job.id, job.relativePath) })),
      cpu: activity.metrics ? Math.round(activity.metrics.cpuPercent) : null,
      gpu: activity.metrics?.gpuSupported && activity.metrics.gpuPercent != null ? Math.round(activity.metrics.gpuPercent) : null,
      freeBytes: localFreeBytes,
    },
    ...active.map((worker) => ({
      key: `worker-${worker.id}`,
      name: worker.name,
      worker,
      online: worker.online,
      tasks: (worker.activeJobs ?? []).map((job) => ({
        status: 'Leased', remoteStage: job.stage, workerName: worker.name, progress: job.progress,
        ...taskName(job.jobId, job.relativePath),
      })),
      cpu: worker.online ? percent(worker.cpuBusyFraction) : null,
      gpu: worker.online ? percent(worker.gpuBusyFraction) : null,
      freeBytes: worker.online ? worker.freeScratchBytes : null,
    })),
  ])
  let online = $derived(machines.filter((machine) => machine.online).length)

  // The latest thing to go wrong on each worker. It is news for a day; after that it is history,
  // still worth reading but not a warning.
  const FRESH_MS = 24 * 60 * 60 * 1000
  const timeOf = (worker: Worker) => worker.lastProblemAt ? new Date(worker.lastProblemAt).getTime() : 0
  const isFresh = (worker: Worker) => Date.now() - timeOf(worker) < FRESH_MS
  let issues = $derived(active.filter((worker) => worker.lastProblem).sort((a, b) => timeOf(b) - timeOf(a)))
  let issuesOpen = $state(false)

  // Narrow, a machine is a short stack. Wider, its two loads sit over each other beside its name;
  // wider still, each load has a column of its own.
  const columns = 'gap-x-3 gap-y-2 grid-cols-1 @sm:grid-cols-[minmax(0,1fr)_8rem_4.25rem] @md:grid-cols-[minmax(0,1fr)_9rem_4.25rem] @xl:grid-cols-[minmax(0,1fr)_14rem_4.25rem] @3xl:gap-x-5 @3xl:grid-cols-[minmax(0,1.5fr)_minmax(0,1fr)_minmax(0,1fr)_5rem]'

  // An offline machine's dash is explained by its own row, so only a machine that answers and
  // leaves a figure out is said not to report it.
  function loadHint(resource: 'cpu' | 'gpu', value: number | null, online: boolean): string {
    const name = resource === 'cpu' ? i18n.m.workers.cpu_label : i18n.m.workers.gpu_label
    if (value != null) return t(i18n.m.dashboard.bar_load, { resource: name, percent: value, spare: 100 - value })
    return online ? t(i18n.m.dashboard.bar_load_unreported, { resource: name }) : ''
  }

  function standing({ worker, online }: Machine): string {
    if (worker && !online) {
      return worker.lastSeenAt
        ? t(i18n.m.dashboard.fleet_last_seen, { time: formatDateTime(worker.lastSeenAt, new Date(), i18n.locale) })
        : i18n.m.dashboard.fleet_offline
    }
    return worker?.drainRequestedAt ? i18n.m.workers.status_drained : i18n.m.dashboard.fleet_idle
  }
</script>

<!-- The header and every row share one set of columns. A narrow card drops the header, and free
     space carries its own label instead. -->
{#snippet column(icon: string, text: string)}
  <span class="flex min-w-0 items-center gap-1.5"><Icon name={icon} class="h-3.5 w-3.5 flex-none" /><span class="truncate">{text}</span></span>
{/snippet}

{#snippet unknown()}<span aria-hidden="true">—</span><span class="sr-only">{i18n.m.common.unknown}</span>{/snippet}

{#snippet load(resource: 'cpu' | 'gpu', value: number | null, online: boolean)}
  <div class="flex min-w-0 items-center gap-1.5 text-micro tabular-nums text-ink-3" {@attach barHint(() => loadHint(resource, value, online))}>
    <span class="w-7 flex-none @3xl:sr-only">{resource === 'cpu' ? i18n.m.workers.cpu_label : i18n.m.workers.gpu_label}</span>
    {#if value != null}<LoadMeter {resource} percent={value} />{:else}<span class="flex-1"></span>{/if}
    <span class="w-8 flex-none text-right font-medium text-ink-2">{#if value != null}{value}%{:else}{@render unknown()}{/if}</span>
  </div>
{/snippet}

{#snippet summary()}
  {#if issues.length > 0}
    <button type="button" class="btn btn-sm btn-ghost {issues.some(isFresh) ? 'text-warn' : ''}" onclick={() => issuesOpen = true} aria-haspopup="dialog" data-fleet-issues>
      <Icon name="warning" />{plural(issues.length, i18n.m.dashboard.fleet_issues_one, i18n.m.dashboard.fleet_issues_other, issues.length.toLocaleString())}
    </button>
  {/if}
  {#if workersAvailable}
    <span class="text-xs text-ink-3">{t(i18n.m.dashboard.fleet_online, { online: online.toLocaleString(), total: machines.length.toLocaleString() })}</span>
  {/if}
{/snippet}

<!-- It fills out a short rail, but only as far as its rows still read as one list. -->
<section class="@container card flex min-h-fit flex-1 flex-col" style:max-height={`${6 + machines.length * 7}rem`} aria-labelledby="fleet-heading">
  <PanelHeader as="h2" id="fleet-heading" title={i18n.m.dashboard.fleet} info={i18n.m.dashboard.info_fleet} trailing={summary} />

  <div class="{columns} hairline-b hidden px-4 py-2 text-micro font-semibold text-ink-3 @sm:grid" aria-hidden="true" data-fleet-columns>
    <span>{i18n.m.dashboard.fleet_col_machine}</span>
    <!-- Until each load has a column of its own, every row names its two meters, so a heading
         over the stacked pair would only say the same thing again. -->
    <div class="invisible flex min-w-0 items-center gap-4 @3xl:visible @3xl:contents">
      {@render column('cpu', i18n.m.workers.cpu_label)}
      {@render column('card', i18n.m.workers.gpu_label)}
    </div>
    <span class="min-w-0 text-right">{i18n.m.dashboard.fleet_col_free_space}</span>
  </div>

  <ul class="m-0 flex flex-1 list-none flex-col divide-y divide-line-soft p-0">
    {#each machines as machine (machine.key)}
      {@const task = machine.tasks[0]}
      <li class="grid flex-auto {columns} items-center px-4 py-2.5" data-fleet-machine>
        <div class="min-w-0">
          <div class="flex items-center gap-2 text-sm font-semibold {machine.online ? 'text-ink' : 'text-ink-3'}">
            <span class="fleet-dot" class:fleet-online={machine.online} aria-hidden="true"></span>
            {#if machine.worker}<OsLogo system={machine.worker.operatingSystem} class="h-3.5 w-3.5 flex-none text-ink-3" />
            {:else}<Icon name="server" class="h-3.5 w-3.5 flex-none text-ink-3" />{/if}
            <span class="truncate" title={machine.name}>{machine.name}</span>
          </div>
          <div class="mt-0.5 truncate pl-4 text-xs text-ink-3" title={task?.path} data-fleet-doing>
            {#if task}
              {@const { phase } = leadActivity(task)}
              <span class="inline-block font-semibold text-accent first-letter:uppercase">{phaseLabel(phase)}{phase === 'encoding' ? ` ${percent(task.progress)}%` : ''}</span>
              · {task.name}{#if machine.tasks.length > 1}<span class="whitespace-nowrap">{' '}+{(machine.tasks.length - 1).toLocaleString()}</span>{/if}
            {:else}{standing(machine)}{/if}
          </div>
        </div>
        <div class="grid min-w-0 gap-1.5 @3xl:contents">
          {@render load('cpu', machine.cpu, machine.online)}
          {@render load('gpu', machine.gpu, machine.online)}
        </div>
        <div class="flex items-baseline justify-between gap-2 text-xs tabular-nums text-ink-3 @sm:block @sm:text-right">
          <span class="text-micro @sm:sr-only">{i18n.m.dashboard.fleet_col_free_space}</span>
          {#if machine.freeBytes != null}<span class="whitespace-nowrap text-ink-2">{formatSize(machine.freeBytes)}</span>{:else}<span>{@render unknown()}</span>{/if}
        </div>
      </li>
    {/each}
  </ul>

  {#if workersAvailable && active.length === 0}
    <div class="hairline-t px-4 py-3 text-sm text-ink-3">
      {i18n.m.dashboard.fleet_no_workers}
      <a class="rounded-sm text-accent hover:underline focus-ring" href="#/settings/workers">{i18n.m.dashboard.fleet_pair}</a>
    </div>
  {/if}
</section>

{#if issuesOpen}
  <DetailDialog id="fleet-issues" title={i18n.m.dashboard.fleet_issues_title} titleId="fleet-issues-title" subtitle={i18n.m.dashboard.fleet_issues_subtitle} closeLabel={i18n.m.dashboard.fleet_issues_close} onclose={() => issuesOpen = false}>
    <ul class="m-0 list-none divide-y divide-line-soft p-0">
      {#each issues as worker (worker.id)}
        <li class="py-4 first:pt-0 last:pb-0">
          <div class="flex flex-wrap items-center gap-x-2 gap-y-1">
            <OsLogo system={worker.operatingSystem} class="h-4 w-4 flex-none text-ink-3" />
            <h3 class="text-label font-semibold text-ink wrap-anywhere">{worker.name}</h3>
            {#if worker.lastProblemAt}
              <time class="ml-auto text-caption {isFresh(worker) ? 'text-warn' : 'text-ink-3'}" datetime={worker.lastProblemAt}>{formatDateTime(worker.lastProblemAt, new Date(), i18n.locale)}</time>
            {/if}
          </div>
          <p class="mt-1.5 text-label leading-relaxed text-ink-2 wrap-anywhere select-text">{worker.lastProblem}</p>
        </li>
      {/each}
    </ul>
    {#snippet footer()}<div class="flex justify-end"><a class="btn" href="#/settings/workers">{i18n.m.dashboard.fleet_open_workers}<Icon name="arrow-right" /></a></div>{/snippet}
  </DetailDialog>
{/if}
