<script lang="ts">
  import { sizeBarShares, sizeChangeStatus } from '../format'

  let { source, output, large = false }: { source: number; output: number; large?: boolean } = $props()
  const shares = $derived(sizeBarShares(source, output))
  const status = $derived(sizeChangeStatus(source, output))
</script>

<!-- Both sizes are printed beside this meter. Scale to the larger file so the coloured
     segment always measures the difference, including when the output grew. -->
<span class="size-meter flex overflow-hidden rounded-full bg-sunken {large ? 'h-2.5' : 'h-1.5'}" aria-hidden="true">
  {#if shares}
    <span class="bg-ink-4" style:width={Math.min(shares.source, shares.output) + '%'}></span>
    {#if status === 'saved'}
      <span class="size-meter-saved flex-1"></span>
    {:else if status === 'grew'}
      <span class="flex-1 bg-warn"></span>
    {/if}
  {/if}
</span>
