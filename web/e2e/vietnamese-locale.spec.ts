import { expect, test } from '@playwright/test'
import { mockApp } from './helpers/audit-app'
import { measure } from './helpers/layout-measure'

test('selecting Tiếng Việt translates Dashboard, Navigation, and Settings without horizontal overflow at 1280px and 390px', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/')

  const languageTrigger = page.getByRole('button', { name: /^Language:/ })
  await expect(languageTrigger).toBeVisible()
  await languageTrigger.click()
  await page.getByRole('option', { name: 'Tiếng Việt' }).click()

  await expect(page.locator('html')).toHaveAttribute('lang', 'vi')
  await expect.poll(() => page.evaluate(() => localStorage.getItem('optimisarr:locale'))).toBe('vi')

  // Desktop 1280px: Navigation & Dashboard
  const nav = page.locator('aside nav').first()
  await expect(nav.getByRole('button', { name: 'Tổng quan' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Thư viện' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Kho tệp' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Hàng đợi' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Khu cách ly' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Lịch chạy' })).toBeVisible()
  await expect(nav.getByRole('button', { name: 'Cài đặt' })).toBeVisible()

  await expect(page.locator('main h1')).toHaveText('Tổng quan')
  await expect(page.getByText('Tổng dung lượng đã tiết kiệm')).toBeVisible()
  await expect(page.getByText('Kết quả gần đây')).toBeVisible()

  const desktopDashboard = await measure(page)
  expect(desktopDashboard.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktopDashboard.mainOverflow).toBeLessThanOrEqual(2)

  // Desktop 1280px: Settings overview and Encoding room
  await nav.getByRole('button', { name: 'Cài đặt' }).click()
  await expect(page.locator('main h1')).toHaveText('Cài đặt')
  const encodingRoom = page.locator('main').getByRole('button', { name: /^Mã hoá / })
  await expect(encodingRoom).toBeVisible()
  await expect(page.locator('main').getByRole('button', { name: /^Tệp & an toàn / })).toBeVisible()
  await expect(page.locator('main').getByRole('button', { name: /^Worker từ xa / })).toBeVisible()

  const desktopSettings = await measure(page)
  expect(desktopSettings.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktopSettings.mainOverflow).toBeLessThanOrEqual(2)

  await encodingRoom.click()
  await expect(page.locator('main h1')).toHaveText('Mã hoá')
  const desktopEncoding = await measure(page)
  expect(desktopEncoding.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktopEncoding.mainOverflow).toBeLessThanOrEqual(2)

  // Phone 390px: Dashboard, mobile navigation drawer, and Settings
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/#/')
  await expect(page.locator('main h1')).toHaveText('Tổng quan')
  const phoneDashboard = await measure(page)
  expect(phoneDashboard.documentOverflow).toBeLessThanOrEqual(2)
  expect(phoneDashboard.mainOverflow).toBeLessThanOrEqual(2)

  await page.getByRole('button', { name: 'Mở menu' }).click()
  await expect(nav.getByRole('button', { name: 'Cài đặt' })).toBeVisible()
  await nav.getByRole('button', { name: 'Cài đặt' }).click()
  await expect(page.locator('main h1')).toHaveText('Cài đặt')

  const phoneSettings = await measure(page)
  expect(phoneSettings.documentOverflow).toBeLessThanOrEqual(2)
  expect(phoneSettings.mainOverflow).toBeLessThanOrEqual(2)

  expect([...unexpected]).toEqual([])
})

for (const browserLocale of ['vi', 'vi-VN']) {
  test(`browser locale ${browserLocale} activates Vietnamese automatically`, async ({ browser }) => {
    const context = await browser.newContext({ locale: browserLocale, viewport: { width: 1280, height: 800 } })
    const page = await context.newPage()
    const unexpected = await mockApp(page)
    await page.goto('/#/')

    await expect(page.locator('html')).toHaveAttribute('lang', 'vi')
    await expect(page.locator('main h1')).toHaveText('Tổng quan')
    await expect(page.getByRole('button', { name: 'Ngôn ngữ: Tiếng Việt' })).toBeVisible()
    expect([...unexpected]).toEqual([])
    await context.close()
  })
}
