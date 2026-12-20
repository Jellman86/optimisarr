<script lang="ts">
  import { sizeBarShares, sizeChangeStatus } from '../format'

  let { source, output, freed = null }: {
    source: number
    output: number
    /** Draws the tall gauge and names the freed part on it, where that part is wide enough. */
    freed?: string | null
  } = $props()
  const shares = $derived(sizeBarShares(source, output))
  const status = $derived(sizeChangeStatus(source, output))
</script>

<!-- Both sizes are printed beside this meter. Scale to the larger file so the coloured
     segment always measures the difference, including when the output grew. -->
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
