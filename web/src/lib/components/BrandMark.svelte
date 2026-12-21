<script lang="ts">
  import { activity } from '../stores/activity.svelte'
  import { theme } from '../stores/ui.svelte'
  import BrandCanvas from './BrandCanvas.svelte'

  let { class: className = 'h-9 w-9' }: { class?: string } = $props()
</script>

<BrandCanvas working={activity.brandWorking} dark={theme.isDark} scheme={theme.scheme} class={className} />
