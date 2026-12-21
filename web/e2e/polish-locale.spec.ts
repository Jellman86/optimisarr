import { expect, test } from '@playwright/test'
import { mockApp } from './helpers/audit-app'
import { measure } from './helpers/layout-measure'

test('selecting Polski translates Dashboard, Navigation, and Settings without horizontal overflow at 1280px and 390px', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/')

  const languageTrigger = page.getByRole('button', { name: /^Language:/ })
  await expect(languageTrigger).toBeVisible()
  await languageTrigger.click()
  await page.getByRole('option', { name: 'Polski' }).click()

  await expect(page.locator('html')).toHaveAttribute('lang', 'pl')
  await expect.poll(() => page.evaluate(() => localStorage.getItem('optimisarr:locale'))).toBe('pl')

  // Desktop 1280px: Navigation & Dashboard
  const nav = page.locator('aside nav').first()
  await expect(nav.getByRole('button', { name: 'Pulpit' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Biblioteki' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Zasoby' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Kolejka' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Kwarantanna' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Harmonogram' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Ustawienia' })).toBeVisible()

  await expect(page.locator('main h1')).toHaveText('Pulpit')
  await expect(page.getByText('Łącznie zaoszczędzono')).toBeVisible()
  await expect(page.getByText('Ostatnie wyniki')).toBeVisible()

  const desktopDashboard = await measure(page)
  expect(desktopDashboard.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktopDashboard.mainOverflow).toBeLessThanOrEqual(2)

  // Desktop 1280px: Settings overview and Encoding room
  await nav.getByRole('button', { name: 'Ustawienia' }).click()
  await expect(page.locator('main h1')).toHaveText('Ustawienia')
  const encodingRoom = page.locator('main').getByRole('button', { name: /^Kodowanie / })
  await expect(encodingRoom).toBeVisible()
  await expect(page.locator('main').getByRole('button', { name: /^Pliki i bezpieczeństwo / })).toBeVisible()
  await expect(page.locator('main').getByRole('button', { name: /^Zdalne węzły robocze / })).toBeVisible()

  const desktopSettings = await measure(page)
  expect(desktopSettings.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktopSettings.mainOverflow).toBeLessThanOrEqual(2)

  await encodingRoom.click()
  await expect(page.locator('main h1')).toHaveText('Kodowanie')
  const desktopEncoding = await measure(page)
  expect(desktopEncoding.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktopEncoding.mainOverflow).toBeLessThanOrEqual(2)

  // Phone 390px: Dashboard, mobile navigation drawer, and Settings
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/#/')
  await expect(page.locator('main h1')).toHaveText('Pulpit')
  const phoneDashboard = await measure(page)
  expect(phoneDashboard.documentOverflow).toBeLessThanOrEqual(2)
  expect(phoneDashboard.mainOverflow).toBeLessThanOrEqual(2)

  await page.getByRole('button', { name: 'Otwórz menu' }).click()
  await expect(nav.getByRole('button', { name: 'Ustawienia' })).toBeVisible()
  await nav.getByRole('button', { name: 'Ustawienia' }).click()
  await expect(page.locator('main h1')).toHaveText('Ustawienia')

  const phoneSettings = await measure(page)
  expect(phoneSettings.documentOverflow).toBeLessThanOrEqual(2)
  expect(phoneSettings.mainOverflow).toBeLessThanOrEqual(2)

  expect([...unexpected]).toEqual([])
})

for (const browserLocale of ['pl', 'pl-PL']) {
  test(`browser locale ${browserLocale} activates Polish automatically`, async ({ browser }) => {
    const context = await browser.newContext({ locale: browserLocale, viewport: { width: 1280, height: 800 } })
    const page = await context.newPage()
    const unexpected = await mockApp(page)
    await page.goto('/#/')

    await expect(page.locator('html')).toHaveAttribute('lang', 'pl')
    await expect(page.locator('main h1')).toHaveText('Pulpit')
    await expect(page.getByRole('button', { name: 'Język: Polski' })).toBeVisible()
    expect([...unexpected]).toEqual([])
    await context.close()
  })
}
