import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'
import * as fixtures from '../scripts/docs-fixtures.mjs'
import { json, mockApp } from './helpers/audit-app'
import { measure } from './helpers/layout-measure'

test('About page opens from Settings and sidebar version pill, shows live pipeline and tool versions, switches language via radiogroup, and passes a11y', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/settings')

  // Non-numeric mock version stays unprefixed ("audit", never "vaudit").
  const aboutRow = page.locator('#settings-room-about')
  await expect(aboutRow).toBeVisible()
  await expect(aboutRow).toContainText('audit ·')
  await expect(aboutRow).not.toContainText('vaudit')
  await aboutRow.click()

  await expect(page).toHaveTitle('About · Settings · Optimisarr')
  await expect(page.getByRole('heading', { level: 1, name: 'About' })).toBeFocused()
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' })).toBeVisible()
  await expect(page.getByText('GNU GPL v3.0', { exact: true })).toBeVisible()
  await expect(page.getByText('Exact version', { exact: true })).toBeVisible()
  await expect(page.getByText('Reachable', { exact: true })).toBeVisible()
  await expect(page.locator('#about-pipeline')).toBeVisible()
  await expect(page.locator('#about-pipeline')).toContainText('Tracked:')
  await expect(page.locator('#about-pipeline')).toContainText('Quarantine:')
  await expect(page.locator('#about-credits')).toBeVisible()
  await expect(page.locator('#about-links')).toContainText('7.1.4-Jellyfin')
  await expect(page.getByTestId('about-missing-tools')).toHaveCount(0)

  // Brand mark is decorative, not a misleading button.
  await expect(page.getByRole('button', { name: 'Optimisarr' })).toHaveCount(0)

  // Accessibility check on the full About page
  const axe = await new AxeBuilder({ page }).include('main').analyze()
  expect(axe.violations).toEqual([])

  // Open System settings jumps straight to Settings -> System
  await page.getByRole('button', { name: 'Open System settings' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'System' })).toBeVisible()

  // Sidebar version pill navigates straight back to About
  await page.locator('aside button').filter({ hasText: /v\d+\.\d+\.\d+ · |audit · |build / }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'About' })).toBeVisible()

  // Language grid acts as a radiogroup and updates locale immediately
  const radioGroup = page.locator('#about-languages').getByRole('radiogroup')
  await expect(radioGroup).toBeVisible()
  await radioGroup.getByRole('radio', { name: 'Tiếng Việt' }).click()
  await expect(page.locator('html')).toHaveAttribute('lang', 'vi')
  await expect(radioGroup.getByRole('radio', { name: 'Tiếng Việt' })).toBeChecked()
  await expect(page.getByRole('heading', { level: 1, name: 'Giới thiệu' })).toBeVisible()

  const desktop = await measure(page)
  expect(desktop.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktop.mainOverflow).toBeLessThanOrEqual(2)

  // German layout at the sm breakpoint (640px) has no horizontal overflow
  await radioGroup.getByRole('radio', { name: 'Deutsch' }).click()
  await expect(page.locator('html')).toHaveAttribute('lang', 'de')
  await page.setViewportSize({ width: 640, height: 800 })
  await expect(page.getByRole('heading', { level: 1, name: 'Info' })).toBeVisible()
  const tablet = await measure(page)
  expect(tablet.documentOverflow).toBeLessThanOrEqual(2)
  expect(tablet.mainOverflow).toBeLessThanOrEqual(2)

  // Phone 390px layout check
  await page.setViewportSize({ width: 390, height: 844 })
  await expect(page.getByRole('heading', { level: 1, name: 'Info' })).toBeVisible()
  const mobile = await measure(page)
  expect(mobile.documentOverflow).toBeLessThanOrEqual(2)
  expect(mobile.mainOverflow).toBeLessThanOrEqual(2)

  expect([...unexpected]).toEqual([])
})

test('the icons at the foot of the sidebar include About, in one row', async ({ page }) => {
  const unexpected = await mockApp(page)
  const sidebar = page.locator('aside')
  const info = sidebar.getByRole('button', { name: 'About', exact: true })
  const themeButton = sidebar.getByRole('button', { name: 'Toggle theme' })
  const middle = async (button: typeof info) => {
    const box = (await button.boundingBox())!
    return { x: box.x + box.width / 2, y: box.y + box.height / 2 }
  }
  const opensAbout = async () => {
    await expect(info).toBeInViewport({ ratio: 1 })
    await info.click()
    await expect(page.getByRole('heading', { level: 1, name: 'About' })).toBeVisible()
  }
  await page.setViewportSize({ width: 1280, height: 700 })
  await page.goto('/#/queue')
  await expect(info).toHaveAttribute('title', 'About')
  expect((await middle(info)).y).toBeCloseTo((await middle(themeButton)).y, 0)
  await opensAbout()

  await page.goto('/#/queue')
  await page.getByRole('button', { name: 'Collapse sidebar' }).click()
  await expect.poll(async () => Math.abs((await middle(info)).x - (await middle(themeButton)).x)).toBeLessThan(1)
  await opensAbout()

  await page.setViewportSize({ width: 375, height: 667 })
  await page.goto('/#/queue')
  await page.getByRole('button', { name: 'Open menu' }).click()
  await expect(info).toBeInViewport({ ratio: 1 })
  expect((await middle(info)).y).toBeCloseTo((await middle(themeButton)).y, 0)
  expect((await info.boundingBox())!.height).toBeGreaterThanOrEqual(44)
  await opensAbout()
  await expect(info).not.toBeInViewport()
  expect([...unexpected]).toEqual([])
})

test('Copy diagnostics uses Clipboard API, falls back over plain HTTP, and reveals manual copy on failure', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.addInitScript(() => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        writeText: async (text: string) => {
          ;(window as unknown as { __copiedDiagnostics?: string }).__copiedDiagnostics = text
        },
      },
    })
  })
  await page.goto('/#/settings/about')
  await page.getByRole('button', { name: 'Copy diagnostics' }).click()
  await expect(page.getByRole('button', { name: 'Copied' })).toBeVisible()
  await expect(page.getByRole('status')).toHaveText('Copied')
  const copied = await page.evaluate(() => (window as unknown as { __copiedDiagnostics?: string }).__copiedDiagnostics ?? '')
  // A version that is already shown in full is not repeated in brackets.
  expect(copied.split('\n')[0]).toBe('Optimisarr: audit')
  expect(copied).toContain('Build:')
  expect(copied).toContain('Health endpoint: healthy')
  expect(copied).toContain('Checked:')
  expect(copied).toContain('Browser:')
  expect(copied).toContain('Locale: en')
  expect(copied).toContain('FFmpeg=ok (ffmpeg version 7.1.4-Jellyfin')
  expect([...unexpected]).toEqual([])
})

test('Copy diagnostics falls back to selection copy when navigator.clipboard is unavailable', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.addInitScript(() => {
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: undefined })
    document.execCommand = (command: string) => {
      if (command !== 'copy') return false
      ;(window as unknown as { __execCopied?: string }).__execCopied = window.getSelection()?.toString() ?? ''
      return true
    }
  })
  await page.goto('/#/settings/about')
  await page.getByRole('button', { name: 'Copy diagnostics' }).click()
  await expect(page.getByRole('button', { name: 'Copied' })).toBeVisible()
  const execCopied = await page.evaluate(() => (window as unknown as { __execCopied?: string }).__execCopied ?? '')
  expect(execCopied).toContain('Optimisarr:')
  expect(execCopied).toContain('Health endpoint: healthy')
  await expect(page.getByTestId('about-diagnostics-fallback')).toHaveCount(0)
  expect([...unexpected]).toEqual([])
})

test('Copy diagnostics reveals selectable fallback text when copying is blocked', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.setViewportSize({ width: 390, height: 844 })
  await page.addInitScript(() => {
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: undefined })
    document.execCommand = () => false
  })
  await page.goto('/#/settings/about')
  await page.getByRole('button', { name: 'Copy diagnostics' }).click()
  await expect(page.getByRole('button', { name: 'Copy failed' })).toBeVisible()
  await expect(page.getByRole('status')).toHaveText('Copy failed')
  const fallback = page.getByTestId('about-diagnostics-fallback')
  await expect(fallback).toBeVisible()
  // The text is focused and selected, so the copy shortcut works at once.
  const manual = fallback.getByRole('textbox', { name: 'Automatic copy was blocked. Select and copy the diagnostics below:' })
  await expect(manual).toBeFocused()
  await expect(manual).toHaveAttribute('readonly', '')
  await expect(manual).toHaveValue(/^Optimisarr: audit\n[\s\S]*Health endpoint: healthy/)
  const selected = await manual.evaluate((area: HTMLTextAreaElement) => area.value.slice(area.selectionStart, area.selectionEnd))
  expect(selected).toBe(await manual.inputValue())
  // Selecting must not scroll the version, the first thing anyone needs, out of sight.
  expect(await manual.evaluate((area) => area.scrollHeight > area.clientHeight)).toBe(true)
  expect(await manual.evaluate((area) => area.scrollTop)).toBe(0)
  const axe = await new AxeBuilder({ page }).include('main').analyze()
  expect(axe.violations).toEqual([])

  await fallback.getByRole('button', { name: 'Close', exact: true }).click()
  await expect(fallback).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Copy diagnostics' })).toBeFocused()
  expect([...unexpected]).toEqual([])
})

test('The language grid is one tab stop and the arrow keys move through it', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.goto('/#/settings/about')
  const languages = page.locator('#about-languages').getByRole('radiogroup')
  const english = languages.getByRole('radio', { name: 'English' })
  await expect(english).toBeChecked()

  await english.focus()
  await page.keyboard.press('ArrowRight')
  await expect(page.locator('html')).not.toHaveAttribute('lang', 'en')
  const next = languages.getByRole('radio').nth(1)
  await expect(next).toBeChecked()
  await expect(next).toBeFocused()

  // Tab leaves the group instead of stopping on every language.
  await page.keyboard.press('Tab')
  await expect(languages.locator(':focus')).toHaveCount(0)
  expect([...unexpected]).toEqual([])
})

for (const [locale, freed] of [['en', /^[\d.,]+ \w+ freed$/], ['pl', /^Zwolniono [\d.,]+ \w+$/], ['ru', /^Освобождено [\d.,]+ \S+$/]] as const) {
  test(`The space freed reads as one phrase in ${locale}`, async ({ page }) => {
    const unexpected = await mockApp(page)
    await page.addInitScript((code) => localStorage.setItem('optimisarr:locale', code), locale)
    await page.goto('/#/settings/about')
    await expect(page.getByTestId('about-space-freed')).toHaveText(freed)
    expect([...unexpected]).toEqual([])
  })
}

test('The sidebar version says where it leads', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/settings')
  const version = page.locator('aside').getByRole('button', { name: /^audit · \S+ · About$/ })
  await expect(version).toBeVisible()
  await expect(version).toHaveAttribute('title', /^Optimisarr audit · build \S+ · About$/)
  await version.click()
  await expect(page.getByRole('heading', { level: 1, name: 'About' })).toBeVisible()
  expect([...unexpected]).toEqual([])
})

test('Missing required tools banner uses singular and plural copy and does not duplicate System button', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.route('**/api/system/tools', route => json(route, {
    tools: [
      { name: 'FFmpeg', command: 'ffmpeg', available: false, required: true, version: null, error: 'not found' },
      { name: 'ffprobe', command: 'ffprobe', available: true, required: true, version: '7.1.4', error: null },
    ],
  }))
  await page.goto('/#/settings/about')
  const alert = page.getByTestId('about-missing-tools')
  await expect(alert).toBeVisible()
  await expect(alert).toContainText('1 required tool missing.')
  await expect(page.getByRole('button', { name: 'Open System settings' })).toHaveCount(1)

  await page.route('**/api/system/tools', route => json(route, {
    tools: [
      { name: 'FFmpeg', command: 'ffmpeg', available: false, required: true, version: null, error: 'not found' },
      { name: 'ffprobe', command: 'ffprobe', available: false, required: true, version: null, error: 'not found' },
    ],
  }))
  await page.reload()
  await expect(page.getByTestId('about-missing-tools')).toContainText('2 required tools missing.')
  expect([...unexpected]).toEqual([])
})

test('About page degrades honestly when health and stats fail', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.route('**/api/health', route => route.fulfill({ status: 500, body: 'error' }))
  await page.route('**/api/stats', route => route.fulfill({ status: 500, body: 'error' }))
  await page.goto('/#/settings/about')
  await expect(page.getByText('Unreachable', { exact: true })).toBeVisible()
  await expect(page.locator('#about-identity-heading + span')).toHaveCount(0)
  await expect(page.locator('#about-pipeline')).not.toContainText('Tracked:')
  await expect(page.locator('#about-pipeline')).not.toContainText('Quarantine:')
  await expect(page.locator('aside').getByRole('button', { name: /^build \S+ · About$/ })).toBeVisible()
  expect([...unexpected]).toEqual([])
})

test('Copy diagnostics falls back when the browser refuses clipboard access', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.addInitScript(() => {
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: { writeText: () => Promise.reject(new DOMException('denied', 'NotAllowedError')) },
    })
    document.execCommand = (command: string) => command === 'copy'
  })
  await page.goto('/#/settings/about')
  await page.getByRole('button', { name: 'Copy diagnostics' }).click()
  await expect(page.getByRole('button', { name: 'Copied' })).toBeVisible()
  await expect(page.getByTestId('about-diagnostics-fallback')).toHaveCount(0)
  expect([...unexpected]).toEqual([])
})

test('A released version links to its own release notes, and an empty server shows no savings', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.route('**/api/health', route => json(route, { status: 'healthy', service: 'optimisarr', version: '0.2.31.0' }))
  await page.route('**/api/stats', route => json(route, { ...fixtures.stats, filesOptimised: 0, discoveredFiles: 0, bytesSaved: 0 }))
  await page.goto('/#/settings/about')
  await expect(page.locator('#about-links').getByRole('link', { name: /Release notes/ })).toHaveAttribute('href', 'https://github.com/Jellman86/optimisarr/releases/tag/v0.2.31')
  await expect(page.locator('#about-pipeline')).toContainText('Tracked: 0')
  await expect(page.getByTestId('about-space-freed')).toHaveCount(0)
  // A shortened version is followed by the exact one.
  await page.evaluate(() => {
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText: async (text: string) => { document.body.dataset.copied = text } } })
  })
  await page.getByRole('button', { name: 'Copy diagnostics' }).click()
  await expect(page.locator('body')).toHaveAttribute('data-copied', /^Optimisarr: v0\.2\.31 \(0\.2\.31\.0\)\n/)
  expect([...unexpected]).toEqual([])
})

for (const locale of ['de', 'pl', 'ru'] as const) {
  test(`About fits a phone and has no accessibility violations in the dark in ${locale}`, async ({ page }) => {
    const unexpected = await mockApp(page)
    await page.addInitScript((code) => localStorage.setItem('optimisarr:locale', code), locale)
    await page.emulateMedia({ colorScheme: 'dark', reducedMotion: 'reduce' })
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto('/#/settings/about')
    await expect(page.locator('html')).toHaveAttribute('lang', locale)
    await expect(page.getByTestId('about-space-freed')).toBeVisible()
    const phone = await measure(page)
    expect(phone.documentOverflow).toBeLessThanOrEqual(2)
    expect(phone.mainOverflow).toBeLessThanOrEqual(2)
    const languageHeights = await page.locator('#about-languages label').evaluateAll((labels) => labels.map((label) => label.getBoundingClientRect().height))
    expect(languageHeights).toHaveLength(11)
    expect(Math.min(...languageHeights)).toBeGreaterThanOrEqual(44)
    const axe = await new AxeBuilder({ page }).include('main').analyze()
    expect(axe.violations).toEqual([])
    expect([...unexpected]).toEqual([])
  })
}

test('A language that cannot load leaves the current one selected and says so', async ({ page }) => {
  const unexpected = await mockApp(page)
  const errors: string[] = []
  page.on('pageerror', (error) => errors.push(error.message))
  await page.route('**/i18n/fr.ts*', (route) => route.abort())
  await page.goto('/#/settings/about')
  const languages = page.locator('#about-languages')
  await languages.getByRole('radio', { name: 'Français' }).click()

  await expect(languages.getByRole('alert')).toHaveText('That language couldn’t load. Reload the page and try again.')
  await expect(languages.getByRole('radio', { name: 'English' })).toBeChecked()
  await expect(languages.locator('.choice-selected')).toHaveText('English')
  await expect(page.locator('html')).toHaveAttribute('lang', 'en')

  // Another language still works, and clears the message.
  await languages.getByRole('radio', { name: 'Deutsch' }).click()
  await expect(page.locator('html')).toHaveAttribute('lang', 'de')
  await expect(languages.getByRole('alert')).toHaveCount(0)
  expect(errors).toEqual([])
  expect([...unexpected]).toEqual([])
})

test('A language that is slow to load is shown as the one chosen, once', async ({ page }) => {
  const unexpected = await mockApp(page)
  let release = () => {}
  const held = new Promise<void>((resolve) => { release = resolve })
  await page.route('**/i18n/de.ts*', async (route) => { await held; await route.continue() })
  await page.goto('/#/settings/about')
  const languages = page.locator('#about-languages')
  await languages.getByRole('radio', { name: 'Deutsch' }).click()
  await expect(languages.getByRole('radio', { name: 'Deutsch' })).toBeChecked()
  await expect(languages.locator('.choice-selected')).toHaveText('Deutsch')
  release()
  await expect(page.locator('html')).toHaveAttribute('lang', 'de')
  await expect(languages.locator('.choice-selected')).toHaveText('Deutsch')
  expect([...unexpected]).toEqual([])
})

test('The sidebar version is easy to tap in the phone menu', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/#/settings')
  await page.getByRole('button', { name: 'Open menu' }).click()
  const version = page.locator('aside').getByRole('button', { name: /^audit · \S+ · About$/ })
  await expect(version).toBeInViewport()
  const tapHeight = await version.evaluate((button) => parseFloat(getComputedStyle(button, '::after').height) || button.getBoundingClientRect().height)
  expect(tapHeight).toBeGreaterThanOrEqual(44)
  expect([...unexpected]).toEqual([])
})
