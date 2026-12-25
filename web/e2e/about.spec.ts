import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'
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
  await expect(radioGroup.getByRole('radio', { name: 'Tiếng Việt' })).toHaveAttribute('aria-checked', 'true')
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
  expect(copied).toContain('Optimisarr:')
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
  await expect(fallback.locator('pre')).toContainText('Optimisarr:')
  await expect(fallback.locator('pre')).toContainText('Health endpoint: healthy')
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
  expect([...unexpected]).toEqual([])
})
