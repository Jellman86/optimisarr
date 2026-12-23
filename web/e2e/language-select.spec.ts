import AxeBuilder from '@axe-core/playwright'
import { expect, test } from '@playwright/test'
import { mockApp } from './helpers/audit-app'
import { measure } from './helpers/layout-measure'

test('language menu shows inline SVG flags, filters by endonym/English/code/diacritics, and supports empty state', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/')

  const trigger = page.getByRole('button', { name: 'Language: English' })
  await trigger.click()

  const search = page.getByRole('searchbox', { name: 'Search languages…' })
  const listbox = page.getByRole('listbox', { name: 'Language' })
  await expect(search).toBeFocused()
  await expect(listbox.getByRole('option')).toHaveCount(11)
  // Every option keeps an aria-hidden 20×14 SVG flag so its accessible name stays the exact endonym.
  await expect(listbox.locator('svg[viewBox="0 0 20 14"][aria-hidden="true"]')).toHaveCount(11)
  await expect(listbox.getByRole('option', { name: 'Tiếng Việt' })).toBeVisible()

  // Accessibility check on populated language menu (flags, search, listbox, live status sibling)
  const populatedAxe = await new AxeBuilder({ page })
    .include('[role="listbox"], [role="searchbox"], [role="status"]')
    .analyze()
  expect(populatedAxe.violations).toEqual([])

  // IME composition keys (Japanese/Chinese) must not commit a selection or close the menu.
  await search.dispatchEvent('keydown', { key: 'Enter', isComposing: true })
  await search.dispatchEvent('keydown', { key: 'Escape', isComposing: true })
  await expect(listbox).toBeVisible()
  await expect(page.locator('html')).toHaveAttribute('lang', 'en')

  // Diacritic-insensitive endonym match
  await search.fill('tieng')
  await expect(listbox.getByRole('option')).toHaveCount(1)
  await expect(listbox.getByRole('option', { name: 'Tiếng Việt' })).toBeVisible()

  // English name match
  await search.fill('german')
  await expect(listbox.getByRole('option')).toHaveCount(1)
  await expect(listbox.getByRole('option', { name: 'Deutsch' })).toBeVisible()

  // Locale code match + Enter selects the match
  await search.fill('fr')
  await expect(listbox.getByRole('option')).toHaveCount(1)
  await search.press('Enter')
  await expect(page.locator('html')).toHaveAttribute('lang', 'fr')
  await expect(page.getByRole('button', { name: 'Langue: Français' })).toBeFocused()

  // Reopen resets query, empty state shows, axe stays clean, Clear restores all 11 options
  await page.getByRole('button', { name: 'Langue: Français' }).click()
  const frSearch = page.getByRole('searchbox', { name: 'Rechercher une langue…' })
  const frListbox = page.getByRole('listbox', { name: 'Langue' })
  await expect(frSearch).toHaveValue('')
  await frSearch.fill('klingon')
  await expect(frListbox.getByRole('option')).toHaveCount(0)
  await expect(page.getByRole('status')).toHaveText('Aucune langue ne correspond à « klingon ».')
  const emptyAxe = await new AxeBuilder({ page })
    .include('[role="searchbox"], [role="status"]')
    .analyze()
  expect(emptyAxe.violations).toEqual([])
  await page.getByRole('button', { name: 'Effacer la recherche' }).click()
  await expect(frSearch).toBeFocused()
  await expect(frListbox.getByRole('option')).toHaveCount(11)

  // Keyboard navigation between search box and options
  await frSearch.press('ArrowDown')
  await expect(frListbox.getByRole('option').first()).toBeFocused()
  await page.keyboard.press('ArrowUp')
  await expect(frSearch).toBeFocused()
  await frSearch.press('Escape')
  await expect(page.getByRole('button', { name: 'Langue: Français' })).toBeFocused()

  // Focus leaving the control closes the popover
  await page.getByRole('button', { name: 'Langue: Français' }).click()
  await expect(frSearch).toBeFocused()
  await page.getByRole('button', { name: 'Raccourcis clavier' }).focus()
  await expect(frSearch).toBeHidden()

  const desktop = await measure(page)
  expect(desktop.documentOverflow).toBeLessThanOrEqual(2)
  expect(desktop.mainOverflow).toBeLessThanOrEqual(2)
  expect([...unexpected]).toEqual([])
})

test('language menu fits cleanly on a 390px phone viewport with search and flags', async ({ page }) => {
  const unexpected = await mockApp(page)
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto('/#/settings')

  await page.getByRole('button', { name: 'Open menu' }).click()
  await page.getByRole('button', { name: 'Language: English' }).click()

  const search = page.getByRole('searchbox', { name: 'Search languages…' })
  const listbox = page.getByRole('listbox', { name: 'Language' })
  await expect(search).toBeVisible()
  await expect(listbox.getByRole('option')).toHaveCount(11)

  const box = await listbox.boundingBox()
  expect(box!.x).toBeGreaterThanOrEqual(0)
  expect(box!.x + box!.width).toBeLessThanOrEqual(390)

  const mobile = await measure(page)
  expect(mobile.documentOverflow).toBeLessThanOrEqual(2)
  expect(mobile.mainOverflow).toBeLessThanOrEqual(2)
  expect([...unexpected]).toEqual([])
})
