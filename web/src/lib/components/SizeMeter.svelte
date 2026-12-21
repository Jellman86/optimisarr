<script lang="ts">
  import { barHint } from '../bar-hint.svelte'
  import { formatSize, sizeBarShares, sizeChangeStatus } from '../format'
  import { i18n, t } from '../i18n/i18n.svelte'

  let { source, output, freed = null }: {
    source: number
    output: number
    /** Draws the tall gauge and names the freed part on it, where that part is wide enough. */
    freed?: string | null
  } = $props()
  const shares = $derived(sizeBarShares(source, output))
  const status = $derived(sizeChangeStatus(source, output))

  // Which part is which, in the sizes the bar draws.
  const hint = $derived(
    status === 'saved' ? t(i18n.m.dashboard.bar_saved, { kept: formatSize(output), saved: formatSize(source - output), source: formatSize(source) })
    : status === 'grew' ? t(i18n.m.dashboard.bar_grew, { output: formatSize(output), grew: formatSize(output - source), source: formatSize(source) })
    : status === 'unchanged' ? t(i18n.m.dashboard.bar_same, { source: formatSize(source) })
    : '',
  )
</script>

<!-- Both sizes are printed beside this meter. Scale to the larger file so the coloured
     segment always measures the difference, including when the output grew. The padding gives a
     thin bar room to be pointed at without moving it. -->
<span class="-my-1 block py-1" {@attach barHint(() => hint)} data-size-meter>
  <span class="size-meter flex overflow-hidden bg-sunken {freed ? 'size-meter-gauge' : 'h-1.5 rounded-full'}" aria-hidden="true">
    {#if shares}
      <span class="bg-ink-4" style:width={Math.min(shares.source, shares.output) + '%'}></span>
      {#if status === 'saved'}
        <span class="size-meter-saved flex-1">{#if freed}<span class="size-meter-freed">{freed}</span>{/if}</span>
      {:else if status === 'grew'}
        <span class="flex-1 bg-warn"></span>
      {/if}
    {/if}
  </span>
</span>
