<script lang="ts">
  import SizeMeter from './SizeMeter.svelte'
  import type { DailySaving, Stats } from '../api'
  import { formatSize } from '../format'
  import { i18n, t } from '../i18n/i18n.svelte'
  import { router } from '../stores/ui.svelte'
  import Icon from './Icon.svelte'
  import InfoTip from './InfoTip.svelte'
  import OkMark from './OkMark.svelte'
  import PanelHeader from './PanelHeader.svelte'

  let {
    stats,
    days = null,
    healthy,
    healthDetail,
    confirmingReset = $bindable(false),
    resetting = false,
    onreset,
  }: {
    stats: Stats | null
    days?: DailySaving[] | null
    healthy: boolean
    healthDetail: string
    confirmingReset?: boolean
    resetting?: boolean
    onreset: () => void
  } = $props()

  // Every figure here is a field the server sent. Nothing is derived by subtracting one field from
  // another: filesOptimised is a lifetime tally and discoveredFiles is the inventory as it stands,
  // so their difference is not "work left to do" — most of it is simply not eligible.
  let optimised = $derived(stats != null && stats.filesOptimised > 0)

  let avgPerFile = $derived(
    optimised && stats && stats.bytesSaved > 0
      ? Math.round(stats.bytesSaved / stats.filesOptimised)
      : null,
  )
  let hasReclaimable = $derived(stats != null && stats.inQuarantine > 0 && stats.quarantineReclaimableBytes > 0)
  let hasQueued = $derived(!hasReclaimable && (stats?.queued ?? 0) > 0)
  let hasSecondMetric = $derived(hasReclaimable || hasQueued)

  let velocity = $derived.by(() => {
    if (!days || days.length === 0) return null
    const total30 = days.reduce((sum, d) => sum + Math.max(0, d.bytesSaved), 0)
    if (total30 <= 0) return null
    const last7 = days.slice(-7).reduce((sum, d) => sum + Math.max(0, d.bytesSaved), 0)
    const peak = Math.max(...days.map((d) => Math.max(0, d.bytesSaved)), 1)
    const w = 112
    const h = 32
    const padY = 3
    const usableH = h - padY * 2
    const points = days.map((d, i) => {
      const x = days.length === 1 ? w : (i / (days.length - 1)) * w
      const y = h - padY - (Math.max(0, d.bytesSaved) / peak) * usableH
      return { x: Number(x.toFixed(1)), y: Number(y.toFixed(1)) }
    })
    const line = points.map((p, i) => `${i === 0 ? 'M' : 'L'}${p.x},${p.y}`).join(' ')
    const area = `${line} L${w},${h} L0,${h} Z`
    return { last7, total30, line, area, w, h }
  })

  type LibraryRow = {
    key: string
    name: string
    bytesSaved: number
    sharePercent: number
    barPercent: number
  }

  let libraryRows = $derived.by((): LibraryRow[] => {
    const raw = stats?.byLibrary?.filter((entry) => entry.bytesSaved > 0) ?? []
    if (raw.length === 0) return []
    const total = raw.reduce((sum, entry) => sum + entry.bytesSaved, 0)
    if (total <= 0) return []
    const top = raw.slice(0, 4)
    const rest = raw.slice(4)
    const rows: { key: string; name: string; bytesSaved: number }[] = top.map((entry) => ({
      key: `lib-${entry.libraryId}`,
      name: entry.libraryName,
      bytesSaved: entry.bytesSaved,
    }))
    if (rest.length > 0) {
      rows.push({
        key: 'lib-other',
        name: i18n.m.dashboard.savings_other_libraries,
        bytesSaved: rest.reduce((sum, entry) => sum + entry.bytesSaved, 0),
      })
    }
    const maxBytes = Math.max(...rows.map((r) => r.bytesSaved), 1)
    return rows.map((row) => ({
      ...row,
      sharePercent: Math.max(1, Math.round((row.bytesSaved / total) * 100)),
      barPercent: Math.max(4, Math.round((row.bytesSaved / maxBytes) * 100)),
    }))
  })
</script>

{#snippet resetControls()}
  {#if confirmingReset}
    <button class="btn btn-sm btn-danger" onclick={onreset} disabled={resetting}>{resetting ? i18n.m.dashboard.resetting : i18n.m.dashboard.reset}</button>
    <button class="btn btn-sm" onclick={() => (confirmingReset = false)} disabled={resetting}>{i18n.m.common.cancel}</button>
  {:else}
    <button
      class="btn btn-sm btn-ghost btn-icon text-ink-4"
      title={i18n.m.dashboard.reset_title}
      aria-label={i18n.m.dashboard.reset_title}
      onclick={() => (confirmingReset = true)}
    ><Icon name="trash" class="h-3.5 w-3.5" /></button>
  {/if}
{/snippet}

<section class="card savings-hero flex h-full flex-col overflow-hidden" aria-labelledby="savings-heading">
  <PanelHeader as="h2" id="savings-heading" title={i18n.m.dashboard.total_saved} trailing={optimised ? resetControls : undefined} />

  <div class="flex flex-1 flex-col gap-4 p-4">
    <div>
      <div class="text-display font-bold tracking-[-0.03em] tabular-nums" class:text-accent={stats && stats.bytesSaved > 0}>
        {stats ? formatSize(stats.bytesSaved) : '—'}
      </div>
      <p class="mt-1.5 text-sm text-ink-2">
        {optimised && stats
          ? t(stats.filesOptimised === 1 ? i18n.m.dashboard.saved_detail_one : i18n.m.dashboard.saved_detail_other, { count: stats.filesOptimised.toLocaleString(), percent: Math.round(stats.averageSavingPercent) })
          : i18n.m.dashboard.empty_short}
      </p>
    </div>

    {#if optimised && velocity}
      <div class="flex items-center justify-between gap-3 rounded-xl bg-sunken px-3.5 py-2.5" data-savings-velocity>
        <div class="flex min-w-0 flex-wrap items-center gap-x-5 gap-y-1.5">
          <div class="min-w-0">
            <div class="label">{i18n.m.dashboard.savings_last_7d}</div>
            <div class="mt-0.5 text-sm font-semibold tabular-nums text-ink">{formatSize(velocity.last7)}</div>
          </div>
          <div class="min-w-0">
            <div class="label">{i18n.m.dashboard.savings_last_30d}</div>
            <div class="mt-0.5 text-sm font-semibold tabular-nums text-ink-2">{formatSize(velocity.total30)}</div>
          </div>
        </div>
        <svg
          class="h-8 w-24 flex-none overflow-visible"
          viewBox={`0 0 ${velocity.w} ${velocity.h}`}
          preserveAspectRatio="none"
          aria-hidden="true"
        >
          <path class="savings-spark-area" d={velocity.area} />
          <path class="savings-spark-line" d={velocity.line} />
        </svg>
      </div>
    {/if}

    {#if optimised && stats && (avgPerFile !== null || hasSecondMetric)}
      <div class="grid gap-2.5 {avgPerFile !== null && hasSecondMetric ? 'grid-cols-2' : 'grid-cols-1'}">
        {#if avgPerFile !== null}
          <div class="min-w-0 rounded-xl bg-sunken px-3.5 py-2.5">
            <div class="label truncate">{i18n.m.dashboard.savings_avg_per_file}</div>
            <div class="mt-0.5 truncate text-sm font-semibold tabular-nums text-ink">{formatSize(avgPerFile)}</div>
          </div>
        {/if}
        {#if hasReclaimable}
          <button
            type="button"
            class="touch-target group min-w-0 rounded-xl bg-sunken px-3.5 py-2.5 text-left transition-colors hover:bg-raised focus-ring"
            onclick={() => router.go('/quarantine')}
          >
            <div class="label flex items-center justify-between gap-1">
              <span class="truncate">{i18n.m.dashboard.savings_reclaimable}</span>
              <span class="text-ink-4 transition-colors group-hover:text-accent" aria-hidden="true">→</span>
            </div>
            <div class="mt-0.5 truncate text-sm font-semibold tabular-nums text-accent">{formatSize(stats.quarantineReclaimableBytes)}</div>
          </button>
        {:else if hasQueued}
          <button
            type="button"
            class="touch-target group min-w-0 rounded-xl bg-sunken px-3.5 py-2.5 text-left transition-colors hover:bg-raised focus-ring"
            onclick={() => router.go('/queue')}
          >
            <div class="label flex items-center justify-between gap-1">
              <span class="truncate">{i18n.m.nav.queue}</span>
              <span class="text-ink-4 transition-colors group-hover:text-accent" aria-hidden="true">→</span>
            </div>
            <div class="mt-0.5 truncate text-sm font-semibold tabular-nums text-ink">{t(i18n.m.dashboard.queued, { count: stats.queued.toLocaleString() })}</div>
          </button>
        {/if}
      </div>
    {/if}

    {#if optimised && libraryRows.length > 0}
      <div class="space-y-2" data-savings-libraries>
        <div class="label">{i18n.m.dashboard.savings_by_library}</div>
        <ul class="m-0 list-none space-y-2 p-0">
          {#each libraryRows as row (row.key)}
            <li class="min-w-0">
              <div class="mb-1 flex items-baseline justify-between gap-2 text-xs">
                <span class="min-w-0 truncate font-medium text-ink-2">{row.name}</span>
                <span class="flex-none tabular-nums text-ink-3">{formatSize(row.bytesSaved)} · {row.sharePercent}%</span>
              </div>
              <div class="h-1.5 w-full overflow-hidden rounded-full bg-[var(--lit)]" aria-hidden="true">
                <div class="savings-lib-fill h-full rounded-full" style:width={`${row.barPercent}%`}></div>
              </div>
            </li>
          {/each}
        </ul>
      </div>
    {/if}

    {#if optimised && stats}
      <!-- What the originals took against what the copies take now: the saving as a share. -->
      <div class="mt-auto pt-1">
        <SizeMeter source={stats.originalBytes} output={stats.optimisedBytes} large />
        <p class="mt-2 text-xs tabular-nums text-ink-3">
          {t(i18n.m.dashboard.originals_now, { original: formatSize(stats.originalBytes), optimised: formatSize(stats.optimisedBytes) })}
        </p>
      </div>
    {/if}
  </div>

  <!-- Health earns attention only when it changes: a quiet line that turns amber and says what is
       missing, rather than a card of its own for a status that is true almost always. -->
  <dl class="hairline-t m-0 grid grid-cols-2 text-xs">
    <div class="px-4 py-3">
      <dt class="label mb-0.5">{i18n.m.nav.libraries}</dt>
      <dd class="m-0 text-ink-2">
        {t(i18n.m.dashboard.libraries_detail, {
          enabled: (stats?.enabledLibraries ?? 0).toLocaleString(),
          files: (stats?.discoveredFiles ?? 0).toLocaleString(),
        })}
      </dd>
    </div>
    <div class="border-l border-line-soft px-4 py-3">
      <dt class="label mb-0.5">{i18n.m.dashboard.health}</dt>
      <dd class="m-0 flex items-center gap-1.5 {healthy ? 'text-ink-2' : 'text-warn'}">
        {#if healthy}<OkMark class="text-accent" />{:else}<Icon name="warning" class="h-3.5 w-3.5" />{/if}
        {healthy ? i18n.m.dashboard.health_ok : i18n.m.dashboard.needs_attention}
        <InfoTip label={t(i18n.m.common.about_information, { label: i18n.m.dashboard.health })} text={healthDetail} />
      </dd>
    </div>
  </dl>
</section>
