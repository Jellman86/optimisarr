<script lang="ts">
  // Holds a page's place while its code or its first answers arrive, so what follows is drawn
  // once, where it will stay. Says "Loading…" only when the wait is long enough to notice.
  import { i18n } from '../i18n/i18n.svelte'
</script>

<div class="page-pending" role="status">
  <span class="page-pending-label text-body text-ink-3">{i18n.m.common.loading_short}</span>
</div>
