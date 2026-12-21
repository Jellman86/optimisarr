<script lang="ts">
  import SizeMeter from './SizeMeter.svelte'
  import type { OptimisationResult } from '../api'
  import { formatAbsoluteDateTime, formatDateTime, formatSize, mediaTitle } from '../format'
  import { i18n } from '../i18n/i18n.svelte'
  import { router } from '../stores/ui.svelte'
  import DataTable from './DataTable.svelte'
  import PanelHeader from './PanelHeader.svelte'
  import SizeChange from './SizeChange.svelte'
  import Thumbnail from './Thumbnail.svelte'

  let { results, unavailable = false }: { results: OptimisationResult[] | null; unavailable?: boolean } = $props()

  // The latest few, at a glance. The Queue keeps the whole history.
  const SHOWN = 5
  let shown = $derived((results ?? []).slice(0, SHOWN))

  let now = $state(new Date())
  $effect(() => {
    // Relative times ("5 minutes ago") must age while the page is open.
    const timer = setInterval(() => (now = new Date()), 60_000)
    return () => clearInterval(timer)
  })
</script>

<section class="card @container flex h-full flex-col overflow-clip" aria-labelledby="recent-results-heading">
  <PanelHeader as="h2" id="recent-results-heading" title={i18n.m.dashboard.recent_results} info={i18n.m.dashboard.info_recent_results}>
    {#snippet trailing()}
      <button class="touch-area rounded text-xs font-semibold text-accent hover:underline focus-ring" onclick={() => router.go('/queue')}>
        {i18n.m.dashboard.queue_history}
      </button>
    {/snippet}
  </PanelHeader>

  <DataTable bare density="compact" class="results-table" rowCount={shown.length} loading={results === null && !unavailable} labelledby="recent-results-heading">
    {#snippet head()}
      <tr>
        <th scope="col"><span class="sr-only">{i18n.m.dashboard.col_title}</span></th>
        <th scope="col" class="hidden w-1/5 @min-[40rem]:table-cell"><span class="sr-only">{i18n.m.dashboard.col_library}</span></th>
        <th scope="col" class="hidden w-28 @min-[32rem]:table-cell"><span class="sr-only">{i18n.m.dashboard.col_vmaf}</span></th>
        <th scope="col" class="w-28"><span class="sr-only">{i18n.m.dashboard.col_size_change}</span></th>
      </tr>
    {/snippet}
    {#each shown as result (result.jobId)}
      {@const title = mediaTitle(result.relativePath)}
      <tr>
        <td class="pr-0 max-sm:flex-1">
          <div class="flex min-w-0 items-center gap-3">
            <Thumbnail mediaFileId={result.mediaFileId} size="md" />
            <div class="min-w-0 flex-1">
              <span class="block truncate font-semibold text-ink">{title.primary ?? i18n.m.dashboard.unnamed_file}</span>
              {#if title.episode || title.secondary}
                <span class="block truncate text-xs text-ink-3">{#if title.episode}<span class="tabular-nums">{title.episode}</span>{' '}{/if}{title.secondary ?? ''}</span>
              {/if}
              <span class="mt-0.5 mb-1 block truncate text-xs tabular-nums">{formatSize(result.sourceSizeBytes)} → {formatSize(result.outputSizeBytes)}</span>
              <SizeMeter source={result.sourceSizeBytes} output={result.outputSizeBytes} />
            </div>
          </div>
        </td>
        <td class="hidden truncate @min-[40rem]:table-cell">{result.libraryName ?? '—'}</td>
        <td class="hidden whitespace-nowrap tabular-nums @min-[32rem]:table-cell"><span class="text-xs text-ink-3" aria-hidden="true">{i18n.m.dashboard.col_vmaf}</span> {result.vmafHarmonicMean != null ? result.vmafHarmonicMean.toFixed(1) : '—'}</td>
        <td class="pl-2 text-right font-semibold tabular-nums">
          <SizeChange sourceSizeBytes={result.sourceSizeBytes} outputSizeBytes={result.outputSizeBytes} />
          <time class="mt-1 block text-micro font-normal text-ink-3" datetime={result.finishedAt} title={formatAbsoluteDateTime(result.finishedAt, i18n.locale)}>{formatDateTime(result.finishedAt, now, i18n.locale)}</time>
        </td>
      </tr>
    {/each}
    {#snippet loadingState()}<div class="h-40 w-full animate-pulse rounded-lg bg-[var(--lit)]" aria-hidden="true"></div><span class="sr-only">{i18n.m.common.loading_short}</span>{/snippet}
    {#snippet empty()}{unavailable ? i18n.m.dashboard.history_unavailable : i18n.m.dashboard.recent_results_empty}{/snippet}
  </DataTable>
</section>
