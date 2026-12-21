<script lang="ts">
  // A popover with a heading, a body that scrolls on its own, and an optional note beneath it. It is
  // a native modal dialog, so focus stays inside it, Escape and a click on the backdrop close it,
  // and focus returns to whatever opened it. Popovers are for a quick look over the page; one job,
  // file or replacement has a page of its own.
  import type { Snippet } from 'svelte'
  import { modal } from '../modal'
  import Icon from './Icon.svelte'

  let { id = undefined, title, titleId, subtitle = '', closeLabel, onclose, footer, children }: {
    id?: string
    title: string
    /** The title's id; the dialog is named by it. */
    titleId: string
    subtitle?: string
    /** The close button's accessible name. */
    closeLabel: string
    onclose: () => void
    footer?: Snippet
    children: Snippet
  } = $props()
</script>

<dialog {id} class="app-modal w-3xl grid-rows-[auto_minmax(0,1fr)_auto]" use:modal={onclose} aria-labelledby={titleId}>
  <header class="hairline-b flex items-start justify-between gap-4 py-4 pr-3 pl-4 sm:pl-6">
    <div class="min-w-0 pt-1.5">
      <h2 id={titleId} class="text-lg leading-snug font-semibold text-ink wrap-anywhere">{title}</h2>
      {#if subtitle}<p class="mt-1 text-caption text-ink-2">{subtitle}</p>{/if}
    </div>
    <button type="button" class="btn btn-lg btn-ghost btn-icon flex-none" onclick={onclose} aria-label={closeLabel}><Icon name="x" /></button>
  </header>
  <div class="min-h-0 overflow-y-auto overscroll-contain p-4 sm:p-6">{@render children()}</div>
  {#if footer}<footer class="hairline-t bg-raised px-4 py-4 sm:px-6">{@render footer()}</footer>{/if}
</dialog>
