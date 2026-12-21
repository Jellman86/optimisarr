<script lang="ts">
  // Placeholder rows while a list's first rows are fetched. A page whose alerts or summaries sit
  // above its table shows this on its own, then draws everything together where it will stay.
  import { i18n } from '../i18n/i18n.svelte'

  let { bare = false, density = 'default' }: { bare?: boolean; density?: 'default' | 'compact' } = $props()
</script>

<div class={['data-table-skeleton', density === 'compact' && 'data-table-compact', !bare && 'card']} role="status">
  <span class="sr-only">{i18n.m.common.loading_short}</span>
  <div aria-hidden="true">
    {#each [1, 2, 3, 4, 5, 6] as row (row)}
      <div class="data-table-skeleton-row">
        <span class="h-3 w-1/2 rounded bg-line"></span>
        <span class="h-3 w-1/5 rounded bg-line"></span>
      </div>
    {/each}
  </div>
</div>
