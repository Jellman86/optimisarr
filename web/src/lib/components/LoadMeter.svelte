<script lang="ts">
  let { resource, percent, compact = false }: {
    resource: 'cpu' | 'gpu'
    percent: number
    compact?: boolean
  } = $props()
</script>

<!-- The resource name and percentage are also visible in the row. The fill is one bar; the
     stylesheet cuts it into segments and lights every segment the reading reaches. -->
<span class="load-meter {compact ? 'load-meter-compact' : 'flex-1'}" aria-hidden="true">
  <span class="block h-full {resource === 'gpu' ? 'load-gpu' : 'bg-accent'}"
    style:--load={Math.max(0, Math.min(100, percent)) + '%'}></span>
</span>
