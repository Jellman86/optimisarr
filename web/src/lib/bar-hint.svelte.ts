import type { Attachment } from 'svelte/attachments'

// A bar's figures in words, shown while a mouse rests on it. It says which part of the bar is
// which with the numbers it draws, so grey never has to be guessed at. It only repeats what the
// figures beside each bar and the card's own help already say, so it stays out of the
// accessibility tree and leaves touch and keyboard to those.

const viewportMargin = 8
const gap = 8
let shared: HTMLDivElement | null = null

function hintElement(): HTMLDivElement {
  if (!shared || !shared.isConnected) {
    shared = document.createElement('div')
    shared.className = 'tooltip bar-hint'
    shared.setAttribute('aria-hidden', 'true')
    document.body.append(shared)
  }
  return shared
}

// Fixed to the window and kept inside it: above the bar, or below it when there is no room above.
function place(anchor: HTMLElement, hint: HTMLElement) {
  const bar = anchor.getBoundingClientRect()
  const width = hint.offsetWidth
  const height = hint.offsetHeight
  const viewportWidth = document.documentElement.clientWidth
  const centre = bar.left + bar.width / 2
  const left = Math.max(viewportMargin, Math.min(centre - width / 2, viewportWidth - viewportMargin - width))
  const above = bar.top - gap - height
  const top = above >= viewportMargin ? above : Math.min(bar.bottom + gap, window.innerHeight - viewportMargin - height)
  hint.style.left = `${left}px`
  hint.style.top = `${top}px`
}

/** Shows `text()` beside the element while a mouse is over it, updating as the figures change. */
export function barHint(text: () => string): Attachment<HTMLElement> {
  return (node) => {
    let shown = false

    function show(event: PointerEvent) {
      if (event.pointerType !== 'mouse') return
      const words = text()
      if (!words) return
      const hint = hintElement()
      hint.textContent = words
      hint.dataset.open = ''
      place(node, hint)
      shown = true
    }

    function hide() {
      if (!shown) return
      shown = false
      if (shared) delete shared.dataset.open
    }

    // A live figure, such as an encode's percentage, keeps its words current while it is read.
    $effect(() => {
      const words = text()
      if (!shown || !shared) return
      if (!words) return hide()
      shared.textContent = words
      place(node, shared)
    })

    const options = { capture: true, passive: true }
    node.addEventListener('pointerenter', show)
    node.addEventListener('pointerleave', hide)
    window.addEventListener('scroll', hide, options)
    return () => {
      hide()
      node.removeEventListener('pointerenter', show)
      node.removeEventListener('pointerleave', hide)
      window.removeEventListener('scroll', hide, options)
    }
  }
}
