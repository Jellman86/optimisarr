// Settle the theme, colour scheme, favicon, and contrast before the first paint so a browser
// asking for dark mode never flashes light while the app boots. Kept in step with src/lib/theme.ts
// by src/lib/theme-boot.test.ts. Loaded as a classic synchronous head script so CSP can keep
// script-src 'self' without 'unsafe-inline'.
;(function () {
  var scheme = null
  try { scheme = localStorage.getItem('optimisarr.colourScheme') } catch { /* Use Pulse. */ }
  if (scheme !== 'green' && scheme !== 'blue') scheme = 'pulse'
  document.documentElement.dataset.scheme = scheme
  var stored = null
  var prefersDark = false
  try { stored = localStorage.getItem('optimisarr.theme') } catch { /* Preferences are optional. */ }
  try { prefersDark = window.matchMedia('(prefers-color-scheme: dark)').matches } catch { /* Use light without a system preference. */ }
  var mode = stored === 'light' || stored === 'dark' ? stored : 'system'
  var dark = mode === 'dark' || (mode === 'system' && prefersDark)
  document.documentElement.classList.toggle('dark', dark)
  var folder = scheme === 'pulse' ? '/brand/pulse/' : '/brand/pulse/' + scheme + '/'
  document.querySelectorAll('link[rel~="icon"]').forEach(function (link) {
    link.href = folder + 'favicon-' + (dark ? 'dark' : 'light') + '-steady.png'
    link.sizes.value = '64x64'
  })
  var contrast = null
  var more = false
  try { contrast = localStorage.getItem('optimisarr.contrast') } catch { /* No saved preference. */ }
  try { more = window.matchMedia('(prefers-contrast: more)').matches } catch { /* Keep standard contrast. */ }
  document.documentElement.classList.toggle('enhanced', contrast === 'on' || (contrast !== 'off' && more))
})()
