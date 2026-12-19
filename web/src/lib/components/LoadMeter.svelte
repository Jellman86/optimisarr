<script lang="ts">
  let { resource, percent, compact = false }: {
    resource: 'cpu' | 'gpu'
    percent: number
    compact?: boolean
  } = $props()
</script>

<!-- The resource name and percentage are also visible in the row. -->
<span class="load-meter h-1.5 overflow-hidden rounded-full bg-sunken {compact ? 'w-16' : 'flex-1'}" aria-hidden="true">
  <span class="block h-full rounded-full {resource === 'gpu' ? 'load-gpu' : 'bg-accent'}"
    style:width={Math.max(0, Math.min(100, percent)) + '%'}></span>
</span>
