import { expect, test } from '@playwright/test'
import { json, mockApp } from './helpers/audit-app'
import * as fixtures from '../scripts/docs-fixtures.mjs'

// What a control does, and why one is unavailable, is on screen or a tap away: never only in a
// hover title, which a touch screen cannot show and a screen reader may not read.

test('the pause control explains itself a tap away, and only in the open strip on a phone', async ({ page }) => {
  await mockApp(page)
  await page.goto('/#/queue')
  const strip = page.getByRole('region', { name: 'State', exact: true })
  const pause = strip.getByRole('button', { name: 'Pause queue' })
  await expect(pause).toBeVisible()
  await expect(pause).not.toHaveAttribute('title')
  await expect(pause).toHaveAccessibleDescription(/Stop new jobs and automatic replacement/)
  const help = strip.getByRole('button', { name: 'More information' })
  await expect(help).toBeVisible()
  await help.click()
  await expect(strip.getByRole('tooltip')).toBeVisible()

  await page.setViewportSize({ width: 375, height: 812 })
  await expect(help).toBeHidden()
  // Still described for a screen reader while the strip is closed.
  await expect(pause).toHaveAccessibleDescription(/Stop new jobs and automatic replacement/)
  await strip.getByRole('button', { name: 'Status details' }).click()
  await expect(help).toBeVisible()
})

test('help opened by pointing at it closes with Escape, and opens again the next time', async ({ page }) => {
  await mockApp(page)
  await page.goto('/#/queue')
  const strip = page.getByRole('region', { name: 'State', exact: true })
  const help = strip.getByRole('button', { name: 'More information' })
  const tip = strip.getByRole('tooltip')
  await help.hover()
  await expect(tip).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(tip).toBeHidden()
  await page.mouse.move(0, 0)
  await help.hover()
  await expect(tip).toBeVisible()
})

test('Escape closes the help first, and only then reaches what is under it', async ({ page }) => {
  await mockApp(page)
  await page.goto('/#/queue')
  const search = page.getByRole('searchbox').first()
  await search.fill('lumen')
  const strip = page.getByRole('region', { name: 'State', exact: true })
  await strip.getByRole('button', { name: 'More information' }).hover()
  await expect(strip.getByRole('tooltip')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(strip.getByRole('tooltip')).toBeHidden()
  await expect(search).toHaveValue('lumen')
  await page.keyboard.press('Escape')
  await expect(search).toHaveValue('')
})

test('help stays closed when the pointer rests where the text overlapped its icon', async ({ page }) => {
  await mockApp(page)
  await page.goto('/#/queue')
  const strip = page.getByRole('region', { name: 'State', exact: true })
  const tip = strip.getByRole('tooltip')
  await strip.getByRole('button', { name: 'More information' }).hover()
  await expect(tip).toBeVisible()
  const button = (await strip.getByRole('button', { name: 'More information' }).boundingBox())!
  const text = (await tip.boundingBox())!
  const top = Math.max(button.y, text.y), bottom = Math.min(button.y + button.height, text.y + text.height)
  expect(bottom - top, 'the text overlaps the icon').toBeGreaterThan(2)
  const x = Math.max(button.x, text.x) + 10
  await page.mouse.move(x, (top + bottom) / 2, { steps: 4 })
  await expect(tip).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(tip).toBeHidden()
  await page.mouse.move(x + 1, (top + bottom) / 2)
  await page.waitForTimeout(300)
  await expect(tip).toBeHidden()
})

test('queue housekeeping explains each clear, and a disabled retry says why', async ({ page }) => {
  await mockApp(page)
  await page.goto('/#/queue')
  const clearErrored = page.getByRole('button', { name: /^Clear errored/ })
  await expect(clearErrored).not.toHaveAttribute('title')
  await expect(clearErrored).toHaveAccessibleDescription(/Originals are untouched/)
  await expect(page.getByRole('button', { name: /^About: Clear errored/ })).toBeVisible()
  await expect(page.getByRole('button', { name: /^About: Clear completed/ })).toBeVisible()

  const queued = fixtures.jobs.find(job => job.status === 'Queued')!
  await page.getByRole('checkbox', { name: `Select ${queued.relativePath}` }).check()
  const retry = page.locator('[data-queue-batch]').getByRole('button', { name: 'Retry' })
  await expect(retry).toBeDisabled()
  await expect(page.locator('[data-batch-retry-unavailable]')).toHaveText('Only failed or cancelled jobs can be retried.')
  await expect(retry).toHaveAccessibleDescription('Only failed or cancelled jobs can be retried.')
})

test('connection badges carry their meaning beside them', async ({ page }) => {
  await mockApp(page)
  await page.route('**/api/activity-watchers', route => json(route, [{
    id: 1, name: 'Living room media', type: 'Jellyfin', baseUrl: 'https://media.example.com',
    hasToken: false, enabled: true, refreshOnReplace: true, showViewerNames: false,
    createdAt: fixtures.when, updatedAt: fixtures.when,
  }]))
  await page.goto('/#/settings/media-servers')
  const row = page.getByRole('listitem').filter({ hasText: 'Living room media' })
  await expect(row.locator('[title]')).toHaveCount(0)
  for (const badge of ['refresh', 'viewers hidden', 'no token']) {
    await expect(row.getByRole('button', { name: `About: ${badge}` })).toBeVisible()
  }
  await expect(row.getByRole('button', { name: 'About: no token' })).toHaveAccessibleDescription(/Optimisarr cannot query this server/)
})
