<script lang="ts">
  // A small information icon that reveals associated help on hover, keyboard focus, or tap, so
  // dense operational screens can keep their explanations without a wall of always-on text.
  // The real button supplies the accessible name, relationship, and touch target.
  import Icon from './Icon.svelte'
  import { i18n } from '../i18n/i18n.svelte'
  import { placeBeside } from '../place-beside'

  let {
    text,
    label,
    id,
    class: cls = '',
  }: {
    text: string
    label?: string
    /** Lets the control this explains point `aria-describedby` at the same words. */
    id?: string
    class?: string
  } = $props()

  const generatedId = $props.id()
  const tooltipId = $derived(id ?? generatedId)
  const accessibleLabel = $derived(label ?? i18n.m.common.more_information)

  let wrapper: HTMLSpanElement
  let tip: HTMLSpanElement
  // A blank line in the text starts a new paragraph, so a longer explanation reads in steps.
  const paragraphs = $derived(text.split(/\n\s*\n/))
  // Whether the help was already showing when this press began: a second tap on a touch screen
  // closes it again, where a mouse keeps hover to open and close it.
  let openAtPress = false

  // Closed with Escape while the pointer still rests on it, until it is pointed at or focused again.
  let dismissed = $state(false)

  const glyphRadius = 7

  function show() {
    dismissed = false
    place()
  }

  // Hung from the glyph, not from the larger press target around it.
  function place() {
    placeBeside(tip, () => {
      const button = wrapper.querySelector('button')!.getBoundingClientRect()
      const centreX = button.left + button.width / 2
      const centreY = button.top + button.height / 2
      return { left: centreX - glyphRadius * 2, top: centreY - glyphRadius, bottom: centreY + glyphRadius }
    })
  }

  function placeWhileOpen(event: Event) {
    // Scrolling a long tip's own text must not re-measure it: that drops its height cap and resets
    // the scroll to the top, so the rest of the text could never be read.
    if (event.target instanceof Node && tip.contains(event.target)) return
    if (wrapper.matches(':hover, :focus-within')) place()
  }

  // Listens on the window, because help opened by pointing at it does not have the focus. This press
  // is used up here, so it doesn't also close the dialog below or clear the search box in use.
  function dismissOnEscape(event: KeyboardEvent) {
    if (event.key !== 'Escape' || dismissed || !wrapper.matches(':hover')) return
    event.preventDefault()
    event.stopPropagation()
    dismissed = true
    if (document.activeElement instanceof HTMLElement && wrapper.contains(document.activeElement)) document.activeElement.blur()
  }

  $effect(() => {
    const options = { capture: true, passive: true }
    window.addEventListener('scroll', placeWhileOpen, options)
    window.addEventListener('resize', placeWhileOpen, options)
    window.addEventListener('keydown', dismissOnEscape, { capture: true })
    return () => {
      window.removeEventListener('scroll', placeWhileOpen, options)
      window.removeEventListener('resize', placeWhileOpen, options)
      window.removeEventListener('keydown', dismissOnEscape, { capture: true })
    }
  })
</script>

<!-- Negative margin preserves the compact visual rhythm while the real button supplies a
     44 × 44 px pointer target around the deliberately small information glyph. -->
<span bind:this={wrapper} role="presentation" onpointerenter={show} onpointerleave={() => (dismissed = false)} class="group relative -m-[15px] inline-flex align-middle {cls}">
  <button
    type="button"
    class="inline-flex h-11 w-11 items-center justify-center rounded-full text-ink-4 transition-colors hover:text-ink-2 focus-visible:text-accent focus-ring-inset"
    aria-label={accessibleLabel}
    aria-describedby={tooltipId}
    onfocus={show}
    onpointerdown={(e) => {
      openAtPress = e.pointerType !== 'mouse' && document.activeElement === e.currentTarget
    }}
    onclick={(e) => {
      // Never let the icon toggle a surrounding label/row or submit a form.
      e.preventDefault()
      e.stopPropagation()
      if (openAtPress) {
        openAtPress = false
        e.currentTarget.blur()
        return
      }
      // Mobile Safari does not consistently focus a button after a tap. Explicit focus keeps the
      // same focus-within disclosure contract reliable for touch without a second open-state path.
      e.currentTarget.focus()
    }}
    onkeydown={(e) => {
      if (e.key === 'Escape') e.currentTarget.blur()
    }}
  >
    <Icon name="info" class="h-3.5 w-3.5" />
  </button>
  <span
    bind:this={tip}
    id={tooltipId}
    role="tooltip"
    class="tooltip pointer-events-none fixed inset-x-4 bottom-safe-4 z-50 max-h-[calc(100dvh_-_2rem_-_env(safe-area-inset-bottom,0px))] w-auto max-w-none overflow-y-auto overscroll-contain break-words invisible opacity-0 transition-[opacity,visibility] group-hover:pointer-events-auto group-hover:visible group-hover:opacity-100 group-focus-within:pointer-events-auto group-focus-within:visible group-focus-within:opacity-100 sm:inset-x-auto sm:right-4 sm:w-max sm:max-w-80 {dismissed ? 'pointer-events-none! invisible! opacity-0!' : ''}"
  >
    {#each paragraphs as paragraph, index (index)}{#if index > 0}{' '}{/if}<span class="block {index > 0 ? 'mt-1.5' : ''}">{paragraph}</span>{/each}
  </span>
</span>
