<script lang="ts">
  // A longer explanation, in a raised panel beside its button. It opens over the page, so nothing
  // on it moves. The browser closes it on Escape, which puts focus back on the button, or on a
  // press outside, which leaves focus where the press was.
  import type { Snippet } from 'svelte'
  import Icon from './Icon.svelte'
  import { i18n } from '../i18n/i18n.svelte'
  import { placeBeside } from '../place-beside'

  let {
    title,
    label = i18n.m.settingRow.more,
    text = '',
    wide = false,
    children = undefined,
  }: {
    title: string
    /** What the button says. Two popovers with the same words are told apart by their titles. */
    label?: string
    text?: string
    /** Room for a table. */
    wide?: boolean
    children?: Snippet
  } = $props()

  const id = $props.id()
  // A blank line in the text starts a new paragraph, so a longer explanation reads in steps.
  const paragraphs = $derived(text ? text.split(/\n\s*\n/) : [])
  let button: HTMLButtonElement
  let panel: HTMLDivElement
  let open = $state(false)

  const place = () => placeBeside(panel, () => button.getBoundingClientRect(), { gap: 6, mayCover: true })

  $effect(() => {
    if (!open) return
    place()
    const follow = (event: Event) => {
      // Scrolling the panel's own text must not measure it again: that would jump back to the top.
      if (event.target instanceof Node && panel.contains(event.target)) return
      const { top, bottom } = button.getBoundingClientRect()
      if (bottom < 0 || top > window.innerHeight) panel.hidePopover()
      else place()
    }
    const options = { capture: true, passive: true }
    window.addEventListener('scroll', follow, options)
    window.addEventListener('resize', follow, options)
    return () => {
      window.removeEventListener('scroll', follow, options)
      window.removeEventListener('resize', follow, options)
    }
  })
</script>

<button
  bind:this={button}
  type="button"
  popovertarget={id}
  class="focus-ring hit-target inline-flex cursor-pointer items-center gap-1.5 rounded text-xs font-medium text-accent"
>
  <Icon name="info" class="h-3.5 w-3.5" />
  {label}
</button>
<div bind:this={panel} {id} popover="auto" role="dialog" aria-label={label === title ? title : `${title}: ${label}`} class={['more-popover', wide && 'more-popover-wide']} ontoggle={(event) => (open = event.newState === 'open')}>
  <div class="-my-1 flex items-center justify-between gap-3">
    <p class="text-sm font-semibold text-ink">{title}</p>
    <button type="button" class="btn btn-ghost btn-icon -mr-2" popovertarget={id} popovertargetaction="hide" title={i18n.m.common.close} aria-label={i18n.m.common.close}>
      <Icon name="x" class="h-4 w-4" />
    </button>
  </div>
  {#each paragraphs as paragraph, index (index)}<p class="mt-2.5 text-sm leading-relaxed text-ink-2">{paragraph}</p>{/each}
  {@render children?.()}
</div>
