<script lang="ts">
  import SizeMeter from './SizeMeter.svelte'
  import type { DailySaving, Stats } from '../api'
  import { barHint } from '../bar-hint.svelte'
  import { formatSize, sizeBarShares } from '../format'
  import { i18n, t } from '../i18n/i18n.svelte'
  import { savingsTrend } from '../savings-chart'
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
  let pairedReadouts = $derived(avgPerFile !== null && (hasReclaimable || hasQueued))

  let trend = $derived(days ? savingsTrend(days) : null)

  // The unit is set smaller beside its figure, so the number itself is what carries.
  let total = $derived(stats ? formatSize(stats.bytesSaved).split(' ') : null)

  // Both bars share one scale: the larger of what the originals took and what the copies take.
  let originalsShare = $derived(stats ? sizeBarShares(stats.originalBytes, stats.optimisedBytes)?.source ?? 0 : 0)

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
  <!-- Taller than the bar's text, so it is drawn into the bar's padding to keep headers level. -->
  <div class="-my-1.5 flex items-center gap-1">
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
  </div>
{/snippet}

<!-- A figure that is also the way to where it can be acted on. -->
{#snippet shortcut(label: string, note: string | null, value: string, href: string, accent: boolean)}
  <button type="button" class="touch-target group min-w-0 rounded-xl px-3.5 py-2.5 text-left transition-colors hover:bg-raised focus-ring" onclick={() => router.go(href)}>
    <span class="flex items-center justify-between gap-1 text-xs text-ink-3">
      <span class="truncate">{label}{#if note}<span class="hidden @md:inline">{' · '}{note}</span>{/if}</span>
      <span class="text-ink-4 transition-colors group-hover:text-accent" aria-hidden="true">→</span>
    </span>
    <span class="mt-0.5 block truncate text-title font-semibold tabular-nums {accent ? 'text-accent' : 'text-ink'}">{value}</span>
  </button>
{/snippet}

{#snippet readout(label: string, value: string)}
  <div class="min-w-0 px-3.5 py-2.5">
    <div class="truncate text-xs text-ink-3">{label}</div>
    <div class="mt-0.5 truncate text-title font-semibold tabular-nums text-ink">{value}</div>
  </div>
{/snippet}

<section class="@container card savings-hero flex flex-col overflow-hidden" aria-labelledby="savings-heading">
  <PanelHeader as="h2" id="savings-heading" title={i18n.m.dashboard.total_saved} info={i18n.m.dashboard.info_savings} trailing={optimised ? resetControls : undefined} />

  <div class="flex flex-1 flex-col gap-4 p-4">
    <div class="flex flex-wrap items-end justify-between gap-x-4 gap-y-2">
      <div class="text-hero font-bold whitespace-nowrap proportional-nums" class:text-accent={stats && stats.bytesSaved > 0}>
        {#if total}{total[0]}{' '}<span class="savings-unit">{total[1]}</span>{:else}—{/if}
      </div>
      {#if optimised && stats}
        {@const one = stats.filesOptimised === 1}
        <p class="text-sm tabular-nums text-ink-2 @sm:text-right">
          <span class="block font-semibold text-ink">{t(one ? i18n.m.dashboard.savings_files_one : i18n.m.dashboard.savings_files_other, { count: stats.filesOptimised.toLocaleString() })}</span>
          {t(one ? i18n.m.dashboard.savings_smaller_one : i18n.m.dashboard.savings_smaller_other, { percent: Math.round(stats.averageSavingPercent) })}
        </p>
      {:else}
        <p class="text-sm text-ink-2">{i18n.m.dashboard.empty_short}</p>
      {/if}
    </div>

    {#if optimised && stats}
      <!-- What the originals took over what the copies take now, so the space freed is the part
           of the second bar that the first one needed. Grey is the same thing in both bars, space
           on disk, and the key under the bars says so rather than leaving it to be guessed. -->
      <div class="savings-gauges">
        <dl class="savings-compare" data-savings-compare>
          <div>
            <dt>{i18n.m.dashboard.savings_originals}</dt>
            <dd {@attach barHint(() => t(i18n.m.dashboard.bar_originals, { size: formatSize(stats?.originalBytes ?? 0) }))}><span class="size-meter size-meter-gauge flex" aria-hidden="true"><span class="bg-ink-4" style:width={originalsShare + '%'}></span></span></dd>
            <dd>{formatSize(stats.originalBytes)}</dd>
          </div>
          <div>
            <dt>{i18n.m.dashboard.savings_now}</dt>
            <dd><SizeMeter source={stats.originalBytes} output={stats.optimisedBytes} freed={t(i18n.m.dashboard.savings_freed, { size: formatSize(stats.bytesSaved) })} /></dd>
            <dd>{formatSize(stats.optimisedBytes)}</dd>
          </div>
        </dl>
        <!-- The bars carry no words of their own for a screen reader; the sizes beside them do. -->
        <div class="savings-legend" aria-hidden="true" data-savings-legend>
          <span><span class="savings-swatch bg-ink-4"></span>{i18n.m.dashboard.savings_legend_on_disk}</span>
          <span><span class="savings-swatch savings-swatch-freed"></span>{i18n.m.dashboard.savings_legend_freed}</span>
        </div>
      </div>
    {/if}

    {#if optimised && stats && (trend || avgPerFile !== null || hasReclaimable || hasQueued)}
      <div class="space-y-2">
        {#if trend}
          <div class="rounded-xl bg-sunken pb-3" data-savings-velocity>
            <div class="grid grid-cols-2 divide-x divide-line-soft">
              {@render readout(i18n.m.dashboard.savings_last_7d, formatSize(trend.recentBytes))}
              {@render readout(i18n.m.dashboard.savings_last_30d, formatSize(trend.totalBytes))}
            </div>
            <div class="savings-trend" aria-hidden="true">
              <svg viewBox="0 0 100 100" preserveAspectRatio="none">
                <path class="savings-spark-area" d={trend.recentArea} />
                <path class="savings-spark-line savings-spark-earlier" d={trend.earlier} />
                <path class="savings-spark-line" d={trend.recent} />
                {#if trend.recentStart > 0}<path class="savings-spark-rule" d={`M${trend.recentStart},0V100`} />{/if}
              </svg>
              <!-- Only today is marked. The busiest day is named under Saved per day, so it is not
                   repeated here as well. -->
              <span class="savings-spark-point" style:left={trend.latest.x + '%'} style:top={trend.latest.y + '%'}></span>
            </div>
          </div>
        {/if}

        {#if avgPerFile !== null || hasReclaimable || hasQueued}
          <div class="grid divide-x divide-line-soft rounded-xl bg-sunken {pairedReadouts ? 'grid-cols-2' : 'grid-cols-1'}">
            {#if avgPerFile !== null}{@render readout(i18n.m.dashboard.savings_avg_per_file, formatSize(avgPerFile))}{/if}
            {#if hasReclaimable}
              {@render shortcut(i18n.m.dashboard.savings_reclaimable, `${stats.inQuarantine.toLocaleString()} ${i18n.m.dashboard.in_quarantine}`, formatSize(stats.quarantineReclaimableBytes), '/quarantine', true)}
            {:else if hasQueued}
              {@render shortcut(i18n.m.nav.queue, null, t(i18n.m.dashboard.queued, { count: stats.queued.toLocaleString() }), '/queue', false)}
            {/if}
          </div>
        {/if}
      </div>
    {/if}

    {#if optimised && libraryRows.length > 0}
      <div data-savings-libraries>
        <!-- Names the percentage column, which otherwise reads as a stray figure. -->
        <div class="savings-library pb-1.5 text-micro font-semibold text-ink-3">
          <h3 class="col-span-3 m-0 text-micro font-semibold">{i18n.m.dashboard.savings_by_library}</h3>
          <span class="text-right" aria-hidden="true">{i18n.m.dashboard.savings_library_share}</span>
        </div>
        <ul class="m-0 list-none p-0">
          {#each libraryRows as row (row.key)}
            <li class="savings-library" {@attach barHint(() => t(i18n.m.dashboard.bar_library, { name: row.name, size: formatSize(row.bytesSaved), percent: row.sharePercent }))}>
              <span class="truncate" title={row.name}>{row.name}</span>
              <span class="progress-track" aria-hidden="true"><span class="savings-lib-fill" style:width={`${row.barPercent}%`}></span></span>
              <span class="text-right font-semibold text-ink">{formatSize(row.bytesSaved)}</span>
              <span class="text-right text-ink-3">{row.sharePercent}%</span>
            </li>
          {/each}
        </ul>
      </div>
    {/if}
  </div>

  <!-- Health earns attention only when it changes: a quiet line that turns amber and says what is
       missing, rather than a card of its own for a status that is true almost always. -->
  <dl class="hairline-t m-0 flex flex-wrap items-center justify-between gap-x-4 gap-y-1.5 px-4 py-2.5 text-xs text-ink-3">
    <div class="flex items-baseline gap-1.5">
      <dt class="font-semibold text-ink-2">{i18n.m.nav.libraries}</dt>
      <dd class="m-0">
        {t(i18n.m.dashboard.libraries_detail, {
          enabled: (stats?.enabledLibraries ?? 0).toLocaleString(),
          files: (stats?.discoveredFiles ?? 0).toLocaleString(),
        })}
      </dd>
    </div>
    <div class="flex items-center gap-1.5">
      <dt class="sr-only font-semibold text-ink-2 @md:not-sr-only">{i18n.m.dashboard.health}</dt>
      <dd class="m-0 flex items-center gap-1.5 {healthy ? 'text-ink-2' : 'text-warn'}">
        {#if healthy}<OkMark class="h-3.5 w-3.5 text-accent" />{:else}<Icon name="warning" class="h-3.5 w-3.5" />{/if}
        {healthy ? i18n.m.dashboard.health_ok : i18n.m.dashboard.needs_attention}
        <InfoTip label={t(i18n.m.common.about_information, { label: i18n.m.dashboard.health })} text={healthDetail} />
      </dd>
    </div>
  </dl>
</section>
