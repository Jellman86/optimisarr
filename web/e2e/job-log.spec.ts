import { expect, test, type Page } from '@playwright/test'
import * as fixtures from '../scripts/docs-fixtures.mjs'
import { json, mockApp } from './helpers/audit-app'

type Entry = (typeof fixtures.jobLog)['entries'][number]
type Reply = Record<string, unknown> & { entries?: Entry[] }

/** Serves a log that answers like the server: filters, pages and names the position it stopped at. */
async function openQueue(page: Page, options: { entries?: Entry[]; reply?: Reply } = {}) {
  await mockApp(page)
  const all = [...(options.entries ?? fixtures.jobLog.entries)]
  const requests: URL[] = []
  await page.route(/\/api\/jobs\/\d+\/log/, route => {
    const url = new URL(route.request().url())
    requests.push(url)
    if (options.reply) return json(route, { ...fixtures.jobLog, entries: [], problems: 0, ...options.reply })
    const ask = url.searchParams
    const from = Number(ask.get('after')?.split('@')[1] ?? 0)
    const to = Number(ask.get('before')?.split('@')[1] ?? all.length)
    const read = all.slice(from, to).map((entry, index) => ({ entry, at: from + index }))
    const matching = read.filter(({ entry }) => (ask.get('problems') !== 'true' || entry.level !== 'Info')
      && entry.text.toLowerCase().includes((ask.get('q') ?? '').toLowerCase()))
    if (!url.pathname.endsWith('/entries'))
      return route.fulfill({ contentType: 'text/plain', body: matching.map(({ entry }) => entry.text).join('\n') })
    const limit = Number(ask.get('limit') ?? 500)
    const shown = limit === 0 ? [] : matching.slice(-limit)
    return json(route, {
      ...fixtures.jobLog, entries: shown.map(({ entry }) => entry), start: shown.length ? `job@${shown[0].at}` : null, end: `job@${to}`,
      hasEarlier: matching.length > shown.length, problems: read.filter(({ entry }) => entry.level !== 'Info').length,
    })
  })
  await page.goto('/#/queue')
  return { all, requests }
}

const log = (page: Page) => page.locator('[data-log-dialog]')

async function openFromDetails(page: Page, job = 2) {
  await page.locator(`#queue-job-${job}`).click()
  await page.locator('[data-job-log]').getByRole('button', { name: 'Open log' }).click()
  await expect(log(page)).toBeVisible()
}

test('a job’s log opens from its details, grouped by attempt, and closes back to them', async ({ page }) => {
  await openQueue(page)
  await page.locator('#queue-job-2').click()
  await expect(page.locator('[data-job-log]')).toContainText('2 attempts · 3 problems')
  await page.locator('[data-job-log]').getByRole('button', { name: 'Open log' }).click()

  const second = log(page).locator('[data-log-attempt="2"]')
  await expect(second).toContainText('This server · libx265')
  await expect(second.getByText('Failed', { exact: true })).toBeVisible()
  await expect(log(page).locator('[data-log-attempt="1"]')).toContainText('Interrupted')
  // A problem is marked with a word, not only a colour.
  await expect(log(page).locator('[data-log-level="Error"]').first()).toContainText('Error')

  const command = second.locator('details', { hasText: 'ffmpeg finished' })
  await expect(command).not.toHaveAttribute('open', '')
  await command.locator('summary').click()
  await expect(command).toContainText('Stream #0:1 -> #0:1 (copy)')

  await page.keyboard.press('Escape')
  await expect(log(page)).toBeHidden()
  await expect(page.locator('[data-job-details]')).toBeVisible()
})

test('a row and a failed job open the same log', async ({ page }) => {
  await openQueue(page)
  await page.getByRole('button', { name: /^Open log for/ }).first().click()
  await expect(log(page).locator('[data-log-attempt]').first()).toBeVisible()
  await page.keyboard.press('Escape')

  await page.route('**/api/jobs/failures', route => json(route, [{ category: 'Verification', description: 'x', count: 1, samples: [
    { jobId: 6, mediaFileId: 6, relativePath: 'Northern Lights (2024).mkv', jobType: 'Normal', errorMessage: 'Too low', verificationChecks: [] }] }]))
  await page.goto('/#/queue/failures')
  await page.getByRole('button', { name: /^Open log for/ }).click()
  await expect(log(page).getByRole('heading', { level: 2 })).toContainText('Northern Lights')
})

test('filtering, searching and hiding names apply to the view, the copy and the download', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write'])
  const { requests } = await openQueue(page)
  await openFromDetails(page)

  await log(page).getByRole('button', { name: /^Problems/ }).click()
  await expect(log(page).locator('[data-log-level]')).toHaveCount(3)
  await log(page).getByLabel('Search this log').fill('vmaf')
  await expect(log(page).locator('[data-log-level]')).toHaveCount(1)
  await log(page).getByLabel('Hide file names').check()
  await expect(log(page)).toContainText('Read it through before you post it')

  await log(page).getByRole('button', { name: 'Copy' }).click()
  await expect(log(page).getByRole('button', { name: 'Copied' })).toBeVisible()
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe('Video quality failed: VMAF 91.2 is below 93')

  const download = page.waitForEvent('download')
  await log(page).getByRole('button', { name: 'Download' }).click()
  await page.getByRole('menuitem', { name: 'As JSON' }).click()
  expect((await download).suggestedFilename()).toBe('optimisarr-job-2.jsonl')

  const files = requests.filter(url => url.pathname.endsWith('/log')).map(url => Object.fromEntries(url.searchParams))
  expect(files).toEqual([{ problems: 'true', q: 'vmaf', hideNames: 'true' }, { problems: 'true', q: 'vmaf', hideNames: 'true', format: 'json' }])

  await log(page).getByLabel('Search this log').fill('nothing like this')
  await expect(log(page)).toContainText('No lines match.')
})

test('copying works where the browser offers no clipboard, as over plain HTTP', async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(navigator, 'clipboard', { value: undefined }))
  await openQueue(page)
  await openFromDetails(page)
  const copied = page.evaluate(() => new Promise<string>(resolve =>
    document.addEventListener('copy', () => resolve((document.activeElement as HTMLTextAreaElement).value), { once: true })))
  await log(page).getByRole('button', { name: 'Copy' }).click()
  expect(await copied).toContain('Queued: Eligible for optimisation')
  await expect(log(page).getByRole('button', { name: 'Copied' })).toBeVisible()
})

test('markup in a name or tool output stays text', async ({ page }) => {
  const entry = { ...fixtures.jobLog.entries[0], text: 'Reading <img src=x onerror="window.hacked=1"> & <b>bold</b>.mkv' }
  await openQueue(page, { entries: [entry] })
  await openFromDetails(page)
  await expect(log(page)).toContainText(entry.text)
  expect(await page.evaluate(() => 'hacked' in window)).toBe(false)
})

test('a running job’s log follows new lines, pauses while reading, and loads earlier ones in place', async ({ page }) => {
  const line = (index: number) => ({ ...fixtures.jobLog.entries[7], text: `Step ${index}` })
  const { all } = await openQueue(page, { entries: Array.from({ length: 900 }, (_, index) => line(index)) })
  const running = fixtures.jobs.find(job => job.status === 'Transcoding')!
  await page.getByRole('button', { name: new RegExp('^Open log for') }).first().waitFor()
  await page.locator(`#queue-job-${running.id}, #working-job-${running.id}`).first().click()
  await page.locator('[data-job-log]').getByRole('button', { name: 'Open log' }).click()
  await expect(log(page).getByText('Step 899', { exact: true })).toBeInViewport()

  all.push(line(900))
  await expect(log(page).getByText('Step 900', { exact: true })).toBeInViewport()
  await expect(log(page)).toContainText('Live')

  await log(page).getByRole('button', { name: 'Load earlier' }).scrollIntoViewIfNeeded()
  await log(page).getByRole('button', { name: 'Load earlier' }).click()
  await expect(log(page).getByText('Step 0', { exact: true })).toBeAttached()
  await expect(log(page).getByText('Step 400', { exact: true })).toBeInViewport()
  await expect(log(page)).toContainText('Paused while you read')

  all.push(line(901))
  await expect(log(page).getByText('Step 901', { exact: true })).toBeAttached()
  await expect(log(page).getByText('Step 901', { exact: true })).not.toBeInViewport()
  await log(page).getByRole('button', { name: 'Go to latest' }).click()
  await expect(log(page).getByText('Step 901', { exact: true })).toBeInViewport()
})

for (const [state, words] of [
  ['Empty', 'Nothing has been recorded yet'], ['BeforeLogs', 'ran before job logs were kept'],
  ['Removed', 'This log has been removed'], ['Unavailable', 'cannot be written to'],
] as const) {
  test(`a log that is not there says why: ${state}`, async ({ page }) => {
    await openQueue(page, { reply: { state } })
    await openFromDetails(page)
    await expect(log(page)).toContainText(words)
    await expect(log(page).getByRole('button', { name: 'Copy' })).toBeDisabled()
  })
}

test('an older job shows the output that was kept for it', async ({ page }) => {
  await openQueue(page, { reply: { state: 'Earlier', earlierText: 'x265 [error]: out of memory' } })
  await openFromDetails(page)
  await expect(log(page)).toContainText('This is the output that was saved for it')
  await expect(log(page)).toContainText('x265 [error]: out of memory')
})

test('the log fills a phone screen without sideways scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await openQueue(page)
  await openFromDetails(page)
  const box = (await log(page).boundingBox())!
  expect([box.x, box.y, box.width, box.height].map(Math.round)).toEqual([0, 0, 390, 844])
  expect(await log(page).locator('[role=region]').evaluate(body => body.scrollWidth <= body.clientWidth)).toBe(true)
})

test('turning on Hide file names clears unhidden lines if the reload fails', async ({ page }) => {
  await openQueue(page)
  await openFromDetails(page)
  await expect(log(page)).toContainText('Studio Mac took the job')
  await page.route('**/api/jobs/*/log/entries*', route => {
    if (new URL(route.request().url()).searchParams.get('hideNames') === 'true') {
      return route.fulfill({ status: 500, contentType: 'application/json', body: '{"message":"Disk busy"}' })
    }
    return route.fallback()
  })
  await log(page).getByRole('checkbox', { name: 'Hide file names' }).check()
  await expect(log(page)).not.toContainText('Studio Mac took the job')
  await expect(log(page)).toContainText('Request failed with status 500')
})
