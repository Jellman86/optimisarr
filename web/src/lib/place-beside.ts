// Where help hangs: fixed beside the thing that opened it, so no scrolling panel or dialog can clip
// it. On a narrow screen it is a sheet along the bottom instead, which the stylesheet draws.
const BESIDE = '(min-width: 640px)'
const MARGIN = 16

export type Anchor = { left: number; top: number; bottom: number }

/**
 * Hangs `panel` under `anchor`, or over it when there is more room there, and inside the window.
 * A panel too tall for either side scrolls, or with `mayCover` takes the window's height and covers
 * its anchor: right for one that stays open by itself, wrong for one that a hover holds open.
 */
export function placeBeside(panel: HTMLElement, anchor: () => Anchor, { gap = 8, mayCover = false } = {}) {
  const style = panel.style
  for (const property of ['top', 'left', 'right', 'bottom', 'max-height']) style.removeProperty(property)
  if (!window.matchMedia(BESIDE).matches) return

  const { left: start, top, bottom } = anchor()
  const viewportWidth = document.documentElement.clientWidth
  const viewportHeight = window.innerHeight
  const width = panel.offsetWidth
  const height = panel.scrollHeight + panel.offsetHeight - panel.clientHeight
  const below = bottom + gap
  const above = top - gap
  const roomBelow = viewportHeight - MARGIN - below
  const roomAbove = above - MARGIN
  const fitsBelow = height <= roomBelow || roomBelow >= roomAbove
  const beside = Math.max(0, fitsBelow ? roomBelow : roomAbove)
  const covers = mayCover && height > beside
  const room = covers ? viewportHeight - 2 * MARGIN : beside
  // Start with the anchor; near the right edge, move back only as far as the panel needs.
  const left = Math.max(MARGIN, Math.min(start, viewportWidth - MARGIN - width))
  const sideTop = fitsBelow ? below : above - Math.min(height, room)
  const drawnTop = covers ? viewportHeight - MARGIN - Math.min(height, room) : sideTop

  style.right = 'auto'
  style.bottom = 'auto'
  style.maxHeight = `${room}px`
  style.left = `${left}px`
  style.top = `${drawnTop}px`
  // A transformed or filtered ancestor moves where "fixed" starts counting from; correct for it.
  const drawn = panel.getBoundingClientRect()
  style.left = `${left - (drawn.left - left)}px`
  style.top = `${drawnTop - (drawn.top - drawnTop)}px`
}
