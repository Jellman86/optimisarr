import { test } from 'node:test'
import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import vm from 'node:vm'
import { brandAsset } from './brand-style.ts'
import { COLOUR_SCHEME_STORAGE_KEY, parseColourScheme, parseThemeMode, resolveDark, THEME_STORAGE_KEY } from './theme.ts'

// The page must be in the right scheme before it is painted, so each entry point carries a
// small boot script that settles it from the stored choice and the browser's own answer.
// The script cannot import the module that owns the decision — a module script runs after
// the document is parsed, which is too late — so it repeats the rule. This test runs the
// copy that ships and holds it to the rule in theme.ts, so the two cannot drift apart.

const web = join(import.meta.dirname, '..', '..')
const entries = ['index.html', 'sidecar.html']

function html(entry: string): string {
  return readFileSync(join(web, entry), 'utf8')
}

function bootScript(entry: string): string {
  const match = html(entry).match(/<script id="theme-boot">([\s\S]*?)<\/script>/)
  assert.ok(match, `${entry} must carry the theme boot script`)
  return match[1]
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

test('the boot script runs in the head, before the app starts', () => {
  for (const entry of entries) {
    const source = html(entry)
    const boot = source.indexOf('id="theme-boot"')
    const app = source.indexOf('<script type="module"')
    assert.ok(boot >= 0 && app >= 0, `${entry} must carry both the boot script and the app`)
    assert.ok(boot < app, `${entry} must settle the theme before the app runs`)
    assert.ok(boot < source.indexOf('</head>'), `${entry} must settle the theme in the head`)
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
