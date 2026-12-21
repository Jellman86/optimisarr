<script lang="ts">
  // The top of a page about one title: its poster, its name as the page's heading, and the few
  // facts that place it. Used by a job, a file and a replacement, so each opens the same way.
  import type { Snippet } from 'svelte'
  import PosterGlow from './PosterGlow.svelte'
  import Thumbnail from './Thumbnail.svelte'

  let { title, mediaFileId, pending = false, shape = 'portrait', headingEl = $bindable(), meta }: {
    title: string
    /** Absent until the title is known, or when there is none to show. */
    mediaFileId?: number
    /** Keeps the poster's place while the title loads. */
    pending?: boolean
    shape?: 'portrait' | 'square'
    headingEl?: HTMLHeadingElement
    /** Badges and facts under the name. */
    meta?: Snippet
  } = $props()
</script>

<header class="card relative flex items-center gap-5 overflow-hidden p-5 sm:p-6">
  {#if mediaFileId !== undefined}<PosterGlow {mediaFileId} />{/if}
  {#if mediaFileId !== undefined || pending}<div class="relative"><Thumbnail {mediaFileId} size="lg" {shape} /></div>{/if}
  <div class="relative min-w-0 flex-1">
    <h1 class="page-title break-words outline-none" tabindex="-1" data-page-heading bind:this={headingEl}>{title}</h1>
    {#if meta}<div class="mt-3 flex flex-wrap items-center gap-x-3 gap-y-1.5 text-xs text-ink-3 wrap-anywhere">{@render meta()}</div>{/if}
  </div>
</header>
