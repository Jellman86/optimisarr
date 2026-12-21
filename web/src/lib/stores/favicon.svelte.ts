import { brandAsset } from '../brand-style'
import { theme } from './ui.svelte'
import { activity } from './activity.svelte'

function createFavicon() {
  let started = false
  function start() {
    if (started || typeof document === 'undefined') return
    started = true
    // The tab reports activity with Pulse in the current theme. No animation or PNG serialization loop.
    $effect.root(() => {
      $effect(() => {
        for (const link of document.querySelectorAll<HTMLLinkElement>('link[rel~="icon"]')) {
          link.href = brandAsset(theme.isDark, activity.brandWorking, true, theme.scheme)
          link.sizes.value = '64x64'
        }
      })
    })
  }
  return { start }
}
export const favicon = createFavicon()
