import { expect, test } from '@playwright/test'
import { mockApp, routes } from './helpers/audit-app'

// Content that moves after it is drawn puts a different control under a finger already on its way
// down. Every page is opened with its answers arriving at different times, as they do from a busy
// server, and must settle within the 0.1 cumulative layout shift that counts as good.
const good = 0.1

declare global {
  interface Window { layoutShifts: { score: number; moved: string[] }[] }
}

for (const viewport of [{ name: 'phone', width: 390, height: 844 }, { name: 'desktop', width: 1440, height: 900 }]) {
  test(`pages hold their place while their answers arrive: ${viewport.name}`, async ({ page }) => {
    test.setTimeout(180_000)
    await page.setViewportSize(viewport)
    const unexpected = await mockApp(page)
    let request = 0
    await page.route('**/api/**', async route => {
      const delay = 40 + (request++ % 4) * 40
      await new Promise(resolve => setTimeout(resolve, delay))
      await route.fallback()
    })
    await page.addInitScript(() => {
      window.layoutShifts = []
      new PerformanceObserver(list => {
        for (const entry of list.getEntries() as (PerformanceEntry & { value: number; hadRecentInput: boolean; sources: { node: Node | null }[] })[]) {
          if (entry.hadRecentInput) continue
          window.layoutShifts.push({
            score: entry.value,
            moved: entry.sources.map(({ node }) => node instanceof Element ? `${node.tagName}.${node.getAttribute('class') ?? ''}`.slice(0, 80) : 'text'),
          })
        }
      }).observe({ type: 'layout-shift', buffered: true })
    })

    const unstable: string[] = []
    for (const [name, route] of routes) {
      // A fresh document each time: shifts are measured from a cold page, not an in-app visit.
      await page.goto('about:blank')
      await page.goto(`/#${route}`)
      await expect(page.locator('main h1')).toBeVisible()
      await page.waitForLoadState('networkidle')
      const shifts = await page.evaluate(() => window.layoutShifts)
      const total = shifts.reduce((sum, shift) => sum + shift.score, 0)
      if (total >= good) unstable.push(`${name} ${total.toFixed(3)}: ${JSON.stringify(shifts)}`)
    }
    expect([...unexpected], 'unmocked API requests').toEqual([])
    expect(unstable, 'pages that moved while loading').toEqual([])
  })
}
