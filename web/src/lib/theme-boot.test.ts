import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import vm from 'node:vm'
import { brandAsset } from './brand-style.ts'
import { COLOUR_SCHEME_STORAGE_KEY, parseColourScheme, parseThemeMode, resolveDark, THEME_STORAGE_KEY } from './theme.ts'

// The page must be in the right scheme before it is painted, so each entry point loads a small
// classic render-blocking script (/theme-boot.js) in <head>. Keeping it external lets CSP enforce
// script-src 'self' without 'unsafe-inline', while avoiding a module script that would defer past
// first paint. This test runs the file that ships and holds it to the rule in theme.ts, so the
// two cannot drift apart.

const web = join(import.meta.dirname, '..', '..')
const entries = ['index.html', 'sidecar.html']

function html(entry: string): string {
  return readFileSync(join(web, entry), 'utf8')
}

function scriptElements(source: string): Array<{ attrs: string; body: string }> {
  const lower = source.toLowerCase()
  const elements: Array<{ attrs: string; body: string }> = []
  let cursor = 0
  while (cursor < lower.length) {
    const start = lower.indexOf('<script', cursor)
    if (start < 0) break
    const afterName = lower[start + 7]
    if (afterName && !/[\s/>]/.test(afterName)) {
      cursor = start + 7
      continue
    }
    const openEnd = source.indexOf('>', start + 7)
    assert.ok(openEnd >= 0, 'unterminated <script> opening tag')
    const attrs = source.slice(start + 7, openEnd)
    const closeStart = lower.indexOf('</script', openEnd + 1)
    assert.ok(closeStart >= 0, 'unterminated <script> element')
    const closeEnd = source.indexOf('>', closeStart + 8)
    assert.ok(closeEnd >= 0, 'unterminated </script> closing tag')
    elements.push({ attrs, body: source.slice(openEnd + 1, closeStart) })
    cursor = closeEnd + 1
  }
  return elements
}

function bootScript(entry: string): string {
  const match = scriptElements(html(entry)).find(({ attrs }) => /\bid="theme-boot"/.test(attrs))
  assert.ok(match, `${entry} must carry the theme boot script`)
  const { attrs, body: inlineBody } = match
  assert.equal(inlineBody.trim(), '', `${entry} theme boot script must be external, not inline`)
  assert.doesNotMatch(attrs, /\b(async|defer|type="module")\b/i, `${entry} theme boot script must stay synchronous and render-blocking`)
  const srcMatch = attrs.match(/\bsrc="(\/[^"]+)"/)
  assert.ok(srcMatch, `${entry} theme boot script must reference a root-relative public asset`)
  return readFileSync(join(web, 'public', srcMatch[1].slice(1)), 'utf8')
}

function boot(entry: string, stored: Record<string, string | null>, dark = false, enhanced = false, denied = false) {
  const dataset: Record<string, string> = {}
  const classes = new Map<string, boolean>()
  const icon = { href: '', sizes: { value: '' } }
  vm.runInNewContext(bootScript(entry), {
    localStorage: { getItem(key: string) {
      if (denied) throw new Error('storage refused')
      return stored[key] ?? null
    } },
    window: { matchMedia(query: string) {
      if (denied) throw new Error('media queries refused')
      return { matches: query === '(prefers-contrast: more)' ? enhanced : query === '(prefers-color-scheme: dark)' && dark }
    } },
    document: {
      documentElement: { dataset, classList: { toggle: (name: string, on: boolean) => classes.set(name, on) } },
      querySelectorAll: () => [icon],
    },
  })
  return { scheme: dataset.scheme, dark: classes.get('dark'), enhanced: classes.get('enhanced'), icon: icon.href }
}

test('the boot script settles the scheme the same way the app does', () => {
  for (const entry of entries) {
    for (const stored of [null, 'system', 'light', 'dark', 'solarized', '']) {
      for (const prefersDark of [true, false]) {
        const expected = resolveDark(parseThemeMode(stored), prefersDark)
        assert.equal(
          boot(entry, { [THEME_STORAGE_KEY]: stored }, prefersDark).dark,
          expected,
          `${entry}: stored=${stored} prefersDark=${prefersDark}`,
        )
      }
    }
  }
})

test('the boot script runs synchronously in the head, before the app starts, with no inline scripts', () => {
  for (const entry of entries) {
    const source = html(entry)
    const bootIndex = source.indexOf('id="theme-boot"')
    const appIndex = source.indexOf('<script type="module"')
    assert.ok(bootIndex >= 0 && appIndex >= 0, `${entry} must carry both the boot script and the app`)
    assert.ok(bootIndex < appIndex, `${entry} must settle the theme before the app runs`)
    assert.ok(bootIndex < source.indexOf('</head>'), `${entry} must settle the theme in the head`)
    const scripts = scriptElements(source)
    assert.ok(scripts.length >= 2, `${entry} must include boot and module scripts`)
    for (const { attrs, body } of scripts) {
      assert.equal(body.trim(), '', `${entry} must not contain inline <script> blocks`)
      assert.match(attrs, /\bsrc="/i, `${entry} script tags must load external assets`)
    }
  }
})

test('a browser that refuses storage or media queries keeps the light scheme', () => {
  for (const entry of entries) {
    const result = boot(entry, {}, false, false, true)
    assert.equal(result.dark, false)
    assert.equal(result.scheme, 'pulse')
    assert.equal(result.enhanced, false)
  }
})

test('both entry points respect system contrast unless explicitly overridden', () => {
  for (const entry of entries) for (const stored of [null, 'on', 'off', 'invalid']) for (const more of [true, false]) {
    const result = boot(entry, { 'optimisarr.contrast': stored }, false, more)
    assert.equal(result.enhanced, stored === 'on' || (stored !== 'off' && more))
  }
})

test('the browser bar starts in the page ground the app then keeps', () => {
  const ground = readFileSync(join(web, 'src', 'app.css'), 'utf8').match(/--ground:\s*(#[0-9a-f]{6})/)?.[1]
  assert.ok(ground, 'app.css must define the light page ground')
  for (const entry of entries) {
    assert.equal(html(entry).match(/<meta name="theme-color" content="([^"]+)"/)?.[1], ground, entry)
  }
})

test('both pages restore the colour scheme before startup independently of contrast and brightness', () => {
  for (const entry of entries) for (const scheme of [null, 'pulse', 'green', 'blue', 'invalid']) {
    for (const dark of [true, false]) for (const enhanced of [true, false]) {
      const result = boot(entry, { [COLOUR_SCHEME_STORAGE_KEY]: scheme }, dark, enhanced)
      assert.equal(result.scheme, parseColourScheme(scheme), entry)
      assert.equal(result.icon, brandAsset(dark, false, true, parseColourScheme(scheme)), entry)
      assert.equal(result.dark, dark)
      assert.equal(result.enhanced, enhanced)
    }
  }
})
