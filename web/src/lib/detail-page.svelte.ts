import { tick } from 'svelte'

// A list and the page for one of its items share a component, so the list keeps its filters and its
// place. This moves focus and scrolling between the two: opening an item starts at its heading, and
// coming back returns to the row it was opened from.
export function followDetailPage(options: {
  /** The item whose page is open, or null while the list is showing. */
  openId: () => number | null
  heading: () => HTMLElement | undefined
  /** What opened an item, to give focus back to; null when it has left the list. */
  opener: (id: number) => HTMLElement | null
  /** The list's own scroll container, when it has one. */
  scroller?: () => HTMLElement | undefined
}) {
  let returnId: number | null = null
  let listTop = 0
  let mainTop = 0
  let wasOpen = false
  const main = () => document.querySelector('main')

  $effect(() => {
    const id = options.openId()
    const restore = wasOpen && id === null
    wasOpen = id !== null
    void tick().then(() => {
      if (id !== options.openId()) return
      if (id !== null) {
        options.heading()?.focus({ preventScroll: true })
        main()?.scrollTo({ top: 0 })
      } else if (restore) {
        const scroller = options.scroller?.()
        if (scroller) scroller.scrollTop = listTop
        main()?.scrollTo({ top: mainTop })
        const target = (returnId !== null ? options.opener(returnId) : null)
          ?? document.querySelector<HTMLElement>('main [data-page-heading]')
        target?.focus({ preventScroll: true })
      }
    })
  })

  return {
    /** Called as an item is opened, while the list is still on screen. */
    remember(id: number) {
      returnId = id
      listTop = options.scroller?.()?.scrollTop ?? 0
      mainTop = main()?.scrollTop ?? 0
    },
  }
}
