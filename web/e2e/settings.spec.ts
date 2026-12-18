import { expect, test, type Page, type Route } from '@playwright/test'

const settings = {
  maxConcurrentJobs: 1,
  minFreeDiskBytes: 10_737_418_240,
  cpuThreadLimit: 0,
  libraryScanIntervalHours: 1,
  encoderMode: 'Auto',
  hardwareDecode: true,
  hdrToneMapMode: 'Software',
  replacementAllowCrossFilesystem: false,
  dryRunMode: true,
  replacementQuarantineRetentionDays: 14,
  remoteWorkersEnabled: false,
  superResolution: {
    enabled: false, preset: 'mixed', scale: 2, noiseLevel: 1, device: 'auto',
    binaryPath: '', modelsPath: '',
  },
}

const tools = [
  {
    name: 'FFmpeg',
    command: '/usr/lib/jellyfin-ffmpeg/ffmpeg',
    available: true,
    required: true,
    version: 'ffmpeg version 7.1.4-Jellyfin Copyright (c) 2000-2026 the FFmpeg developers',
    error: null,
  },
  {
    name: 'FFmpeg (VMAF)',
    command: '/usr/local/lib/optimisarr/ffmpeg-vmaf',
    available: true,
    required: false,
    version: 'libvmaf filter available',
    error: null,
  },
  {
    name: 'ffprobe',
    command: '/usr/lib/jellyfin-ffmpeg/ffprobe',
    available: true,
    required: true,
    version: 'ffprobe version 7.1.4-Jellyfin Copyright (c) 2007-2026 the FFmpeg developers',
    error: null,
  },
]

const hardware = {
  hardwareAccelerators: ['cuda', 'vaapi', 'qsv', 'drm', 'opencl', 'vulkan'],
  encoders: [
    { name: 'h264_qsv', codec: 'h264', mode: 'Intel QSV', available: true },
    { name: 'hevc_qsv', codec: 'hevc', mode: 'Intel QSV', available: true },
    { name: 'av1_qsv', codec: 'av1', mode: 'Intel QSV', available: false },
  ],
  nvidiaRuntimeAvailable: false,
  driDeviceAvailable: true,
  error: null,
}

const locales = ['en', 'de', 'es', 'fr', 'it', 'ja', 'pt', 'ru', 'zh']

function json(route: Route, body: unknown, status = 200) {
  return route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })
}


const realCugan = {
  engine: 'realcugan',
  readiness: 'Ready',
  binaryFound: true,
  binaryPath: '/opt/realcugan/realcugan-ncnn-vulkan',
  modelsFound: true,
  modelsRoot: '/opt/realcugan/models',
  modelDirectory: 'models-se',
  missingModelFile: null,
  vulkanLoaderAvailable: true,
  enabled: false,
  preset: 'mixed',
  scale: 2,
  noiseLevel: 1,
  device: 'auto',
  problems: [],
}

async function mockSettings(page: Page) {
  await page.route('**/api/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/auth/status') return json(route, { required: false })
    if (path === '/api/setup') return json(route, {
      version: 1, completedStep: 5, currentStep: 5, stepCount: 5, completed: true,
    })
    if (path === '/api/health') return json(route, { status: 'healthy', service: 'optimisarr', version: 'test' })
    if (path === '/api/jobs' || path === '/api/workers') return json(route, [])
    if (path === '/api/queue/status') return json(route, { runningJobs: 0, suspendedEncodeCount: 0 })
    if (path === '/api/settings') return json(route, settings)
    if (path === '/api/diagnostics/capture') return json(route, null)
    if (path === '/api/diagnostics/captures') return json(route, [])
    if (path === '/api/settings/cleanup') return json(route, {
      retentionDays: 14, dryRunMode: true, failedOutputCount: 2, failedOutputBytes: 2_147_483_648,
      quarantinedOriginalCount: 1, quarantinedOriginalBytes: 4_294_967_296,
      planToken: 'test', totalCount: 3, totalBytes: 6_442_450_944,
    })
    if (path === '/api/activity-watchers' || path === '/api/arr-connections' || path === '/api/notification-targets') {
      return json(route, [])
    }
    if (path === '/api/system/tools') return json(route, { tools })
    if (path === '/api/system/super-resolution/realcugan') return json(route, realCugan)
    if (path === '/api/system/super-resolution/realcugan/probe') return json(route, { success: true, exitCode: 0, error: null, outputTail: '', deviceUsed: 'auto' })
    if (path === '/api/system/hardware') return json(route, { hardware })
    return json(route, {})
  })
}

test('global settings use the same logical section flow as library configuration', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings')

  // Each room owns its own sections, and opening one is a URL rather than tab state.
  const expectedRooms = new Map([
    ['Encoding', ['Queue']],
    ['Files & safety', ['Replacement and cleanup']],
    ['Media servers', ['Media servers']],
    ['Download managers', ['Download managers']],
    ['Notifications', ['Notifications']],
    ['System', ['Appearance', 'Diagnostic capture', 'Tools', 'Hardware acceleration', 'Encoders', 'Backup & restore', 'First-run setup']],
  ])

  for (const [room, headings] of expectedRooms) {
    await page.getByRole('button', { name: new RegExp(`^${room}`) }).click()
    const sections = page.locator('[data-config-section]')
    await expect(sections.getByRole('heading', { level: 2 })).toHaveText(headings)
    await page.getByRole('button', { name: 'All settings' }).click()
  }

  await page.getByRole('button', { name: /^System/ }).click()
  await expect(page.getByRole('button', { name: 'Run setup again' })).toBeVisible()
})

test('advanced workload controls preview and save independent local capacity', async ({ page }) => {
  await mockSettings(page)
  let saved: Record<string, unknown> | null = null
  await page.route('**/api/settings', async route => {
    if (route.request().method() === 'PUT') {
      saved = route.request().postDataJSON()
      return json(route, saved)
    }
    return json(route, { ...settings, workloadConcurrencyMode: 'Automatic', nonVideoSlots: 0,
      evidenceValidationSlots: 1, automaticNonVideoSlots: 1, automaticEvidenceValidationSlots: 2 })
  })
  await page.goto('/#/settings/encoding')
  await page.getByText('Advanced workload lanes').click()
  await expect(page.getByText('1 video · 1 extra audio/image · 2 evidence')).toBeVisible()
  await page.getByLabel('Lane allocation').selectOption('Manual')
  await page.getByLabel('Extra audio & image slots').fill('2')
  await page.getByLabel('Evidence validation slots').fill('3')
  await expect(page.getByText('1 video · 2 extra audio/image · 3 evidence')).toBeVisible()
  await page.getByRole('button', { name: 'Save settings' }).click()
  expect(saved).toMatchObject({ workloadConcurrencyMode: 'Manual', nonVideoSlots: 2, evidenceValidationSlots: 3 })
  await page.setViewportSize({ width: 375, height: 667 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
})

test('diagnostic capture is opt-in, can be stopped, and exports the selected job', async ({ page }) => {
  await mockSettings(page)
  const sessionId = '00000000-0000-4000-8000-000000000042'
  let capture: Record<string, unknown> | null = null
  let started: Record<string, unknown> | null = null
  await page.route('**/api/diagnostics/capture**', async route => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/diagnostics/captures') return json(route, capture ? [capture] : [])
    if (path.endsWith('/bundle')) {
      expect(path).toContain(`/capture/${sessionId}/jobs/42/bundle`)
      return route.fulfill({ status: 200, contentType: 'application/json', body: '{"manifest":{}}' })
    }
    if (path.endsWith('/stop')) {
      capture = { ...capture, status: 'Stopped', stoppedAt: '2026-09-23T11:00:00Z' }
      return json(route, capture)
    }
    if (route.request().method() === 'POST') {
      started = route.request().postDataJSON()
      capture = {
        id: sessionId, status: 'Recording', startedAt: '2026-09-23T10:00:00Z',
        expiresAt: '2026-09-23T11:00:00Z', stoppedAt: null,
        scopedJobId: 42, includePaths: false, eventsStored: 0,
        maximumEvents: 10000, eventLimitReached: false,
      }
      return json(route, capture, 201)
    }
    return json(route, capture)
  })

  await page.goto('/#/settings/system')
  await expect(page.getByText('Enhanced diagnostics off')).toBeVisible()
  await page.getByLabel('Capture duration').selectOption('1')
  await page.getByLabel('Job ID (optional)').fill('42')
  await page.getByRole('button', { name: 'Start capture' }).click()
  await expect(page.getByText('Recording diagnostics', { exact: true })).toBeVisible()
  expect(started).toEqual({ durationHours: 1, scopedJobId: 42, includePaths: false, persistAcrossRestart: false, retentionDays: 7, failureRetentionDays: 30, maximumBytes: 4194304 })

  await page.getByRole('button', { name: 'Stop capture' }).click()
  await expect(page.getByText('Enhanced diagnostics off')).toBeVisible()
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Download diagnostics' }).click()
  expect((await download).suggestedFilename()).toContain(`optimisarr-diagnostics-42-${sessionId}`)
})

test('strict sidecar verification defaults on and an explicit opt-out is saved', async ({ page }) => {
  await mockSettings(page)
  let current = { ...settings, remoteWorkersAvailable: true, workerVerificationRequired: true }
  await page.route('**/api/settings', async route => {
    if (route.request().method() === 'PUT') current = route.request().postDataJSON()
    return json(route, current)
  })
  await page.goto('/#/settings/files')
  const strict = page.getByRole('checkbox', { name: 'Verify entirely on the sidecar', exact: true })
  await expect(strict).toHaveCount(0)
  await page.getByRole('checkbox', { name: 'Remote workers', exact: true }).check()
  await expect(strict).toBeChecked()
  await strict.uncheck()
  const saved = page.waitForResponse(response => response.url().endsWith('/api/settings')
    && response.request().method() === 'PUT')
  await page.getByRole('button', { name: /^Save/ }).click()
  await saved
  expect(current.workerVerificationRequired).toBe(false)
  expect(current.remoteWorkersEnabled).toBe(true)
  await page.reload()
  await expect(strict).not.toBeChecked()
})

test('an edit survives walking to another room and back', async ({ page }) => {
  // The whole risk of splitting settings into rooms: if navigating between them quietly
  // drops a draft, rooms are worse than the single page they replaced.
  await mockSettings(page)
  await page.goto('/#/settings')

  await page.getByRole('button', { name: /^Encoding/ }).click()
  const jobs = page.locator('#max-jobs')
  await jobs.fill('3')

  await page.getByRole('button', { name: 'All settings' }).click()
  await page.getByRole('button', { name: /^Files & safety/ }).click()
  await page.getByRole('button', { name: 'All settings' }).click()
  await page.getByRole('button', { name: /^Encoding/ }).click()

  await expect(jobs).toHaveValue('3')
  // And the page is still offering to write it, from wherever you are.
  await expect(page.getByText('1 unsaved change')).toBeVisible()
})

test('leaving settings with an unsaved edit asks first, but moving between rooms does not', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings')

  await page.getByRole('button', { name: /^Encoding/ }).click()
  await page.locator('#max-jobs').fill('7')

  // Walking to another room must never prompt — the draft is meant to survive it.
  let prompts = 0
  page.on('dialog', (dialog) => {
    prompts += 1
    void dialog.dismiss()
  })
  await page.getByRole('button', { name: 'All settings' }).click()
  await page.getByRole('button', { name: /^Files & safety/ }).click()
  expect(prompts).toBe(0)

  // Leaving Settings altogether must prompt, and dismissing it keeps you where you are.
  await page.locator('nav').getByRole('button', { name: 'Dashboard' }).click()
  await expect.poll(() => prompts).toBe(1)
  await expect(page).toHaveURL(/#\/settings/)
})

test('a changed value says what it was and can be put back', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings')

  await page.getByRole('button', { name: /^Encoding/ }).click()
  const jobs = page.locator('#max-jobs')
  const before = await jobs.inputValue()
  await jobs.fill('4')

  await expect(page.getByText(`was ${before}`)).toBeVisible()
  await page.getByRole('button', { name: 'put back' }).click()
  await expect(jobs).toHaveValue(before)
  await expect(page.getByText('unsaved change')).toHaveCount(0)
})

test('settings and tool capability cards stay within a small mobile viewport', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 })
  await page.emulateMedia({ reducedMotion: 'reduce', colorScheme: 'dark' })
  await mockSettings(page)
  await page.goto('/#/settings')
  await page.locator('html').evaluate((element) => {
    element.style.fontSize = '125%'
  })
  // Seven rows can be taller than a phone at 125% text, so the last one may be reached by
  // scrolling — what matters is that it is reachable and inside the column, not that it starts on screen.
  const systemCard = page.getByRole('button', { name: /^System/ })
  await systemCard.scrollIntoViewIfNeeded()
  await expect(systemCard).toBeInViewport()
  await systemCard.click()

  const fit = await page.locator('main').evaluate((main) => ({
    scrollWidth: main.scrollWidth,
    clientWidth: main.clientWidth,
  }))
  expect(fit.scrollWidth).toBeLessThanOrEqual(fit.clientWidth)

  const cards = page.locator('[data-tool-card]')
  await expect(cards).toHaveCount(3)
  for (const card of await cards.all()) {
    const cardFit = await card.evaluate((element) => {
      const cardRect = element.getBoundingClientRect()
      const mainRect = element.closest('main')!.getBoundingClientRect()
      return {
        scrollWidth: element.scrollWidth,
        clientWidth: element.clientWidth,
        left: cardRect.left,
        right: cardRect.right,
        mainLeft: mainRect.left,
        mainRight: mainRect.right,
      }
    })
    expect(cardFit.scrollWidth).toBeLessThanOrEqual(cardFit.clientWidth)
    expect(cardFit.left).toBeGreaterThanOrEqual(cardFit.mainLeft)
    expect(cardFit.right).toBeLessThanOrEqual(cardFit.mainRight)
  }

  const refreshBox = await page.locator('#global-tools').getByRole('button', { name: 'Refresh' }).boundingBox()
  expect(refreshBox?.height).toBeGreaterThanOrEqual(44)
})

test('every settings room reflows without horizontal page overflow', async ({ page }) => {
  await page.setViewportSize({ width: 812, height: 375 })
  await mockSettings(page)
  await page.goto('/#/settings')

  const rooms = ['Encoding', 'AI super-resolution', 'Files & safety', 'Media servers', 'Download managers', 'Notifications', 'System']

  // The landing list itself has to fit before any room does.
  const gridFit = await page.locator('main').evaluate((main) => ({
    scrollWidth: main.scrollWidth,
    clientWidth: main.clientWidth,
  }))
  expect(gridFit.scrollWidth).toBeLessThanOrEqual(gridFit.clientWidth)

  for (const room of rooms) {
    await page.getByRole('button', { name: new RegExp(`^${room}`) }).click()
    const fit = await page.locator('main').evaluate((main) => ({
      scrollWidth: main.scrollWidth,
      clientWidth: main.clientWidth,
    }))
    expect(fit.scrollWidth).toBeLessThanOrEqual(fit.clientWidth)
    await page.getByRole('button', { name: 'All settings' }).click()
  }
})

test('information tooltips are translated, populated, and readable in every locale', async ({ page }) => {
  // This traverses every tooltip in two rooms across all nine locales.
  test.slow()
  await page.setViewportSize({ width: 812, height: 375 })
  await page.emulateMedia({ reducedMotion: 'reduce', colorScheme: 'dark' })
  await mockSettings(page)
  await page.goto('/#/settings')
  await page.locator('html').evaluate((element) => {
    element.style.fontSize = '125%'
  })

  for (const locale of locales) {
    await page.evaluate((code) => localStorage.setItem('optimisarr:locale', code), locale)
    await page.reload()
    await expect(page.locator('html')).toHaveAttribute('lang', locale)

    // The two rooms that carry the bulk of the tipped fields. Addressed by URL rather than
    // by card position, because the card labels are translated and the order is not the point.
    for (const room of ['encoding', 'files']) {
      await page.goto(`/#/settings/${room}`)
      await expect(page.locator('main h1')).toBeVisible()
      if (room === 'encoding') await page.locator('.workload-details summary').click()
      const tooltips = page.locator('main [role="tooltip"]')
      // Files & safety shows each explanation as its row's sentence, so only Encoding still
      // has to carry tips; every tip that is there must work.
      if (room === 'encoding') expect(await tooltips.count()).toBeGreaterThan(0)

      for (const tooltip of await tooltips.all()) {
        const id = await tooltip.getAttribute('id')
        expect(id).toBeTruthy()
        expect((await tooltip.textContent())?.trim().length).toBeGreaterThan(0)

        const button = tooltip.locator('xpath=preceding-sibling::button[1]')
        await expect(button).toHaveAttribute('aria-describedby', id!)
        const accessibleLabel = await button.getAttribute('aria-label')
        expect(accessibleLabel?.trim().length).toBeGreaterThan(0)
        if (locale !== 'en') expect(accessibleLabel).not.toMatch(/^About:/)

        await button.focus()
        await expect(tooltip).toBeVisible()
        const bounds = await tooltip.boundingBox()
        expect(bounds).not.toBeNull()
        expect(bounds!.x).toBeGreaterThanOrEqual(0)
        expect(bounds!.y).toBeGreaterThanOrEqual(0)
        expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(812)
        expect(bounds!.y + bounds!.height).toBeLessThanOrEqual(375)
      }
    }
  }
})

test('control rooms separate processing from connections and keep complete state summaries', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings')
  const processing = page.getByRole('region', { name: 'Processing & protection', exact: true })
  const connections = page.getByRole('region', { name: 'Connections & system', exact: true })
  await expect(processing.getByRole('button', { name: /^Encoding/ })).toBeVisible()
  await expect(processing.getByRole('button', { name: /^Files & safety/ })).toBeVisible()
  await expect(connections.getByRole('button', { name: /^Media servers/ })).toBeVisible()
  await expect(connections.getByRole('button', { name: /^System/ })).toBeVisible()
  await processing.getByRole('button', { name: /^Encoding/ }).click()
  await page.locator('#max-jobs').fill('3')
  await page.getByRole('button', { name: 'All settings' }).click()
  const encoding = processing.getByRole('button', { name: /^Encoding/ })
  await expect(encoding).toContainText('3 at a time')
  await expect(encoding.locator('[data-room-changes]')).toHaveText('1')
  await encoding.click()
  await expect(page.locator('#max-jobs')).toHaveValue('3')
})

test('returning from a room restores keyboard focus to its row', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings')
  await page.getByRole('button', { name: /^Files & safety/ }).click()
  await page.getByRole('button', { name: 'All settings' }).click()
  await expect(page.getByRole('button', { name: /^Files & safety/ })).toBeFocused()
})

test('the overview is two grouped lists with body-sized state and quiet icons', async ({ page }) => {
  await mockSettings(page)
  await page.setViewportSize({ width: 1440, height: 900 })
  await page.goto('/#/settings')

  const groups = page.locator('[data-settings-group]')
  await expect(groups).toHaveCount(2)
  for (const group of await groups.all()) {
    await expect(group).toHaveClass(/\bcard\b/)
    expect(await group.locator(':scope > ul > li > button[data-settings-room]').count()).toBeGreaterThan(0)
  }
  await expect(page.locator('[data-settings-room]')).toHaveCount(7)

  // State is read at body size, never as micro-text, and nothing on a row wears the accent
  // fill: that is kept for the one action that advances the work.
  const rows = await page.locator('[data-settings-room]').evaluateAll(buttons => {
    const probe = document.createElement('span')
    probe.style.background = 'var(--accent-fill)'
    document.body.append(probe)
    const accentFill = getComputedStyle(probe).backgroundColor
    probe.remove()
    return buttons.map(button => ({
      height: button.getBoundingClientRect().height,
      stateSize: parseFloat(getComputedStyle(button.querySelector('[data-room-state]')!).fontSize),
      accentFilled: [button, ...button.querySelectorAll('*')].some(el => getComputedStyle(el).backgroundColor === accentFill),
    }))
  })
  for (const row of rows) {
    expect(row.height).toBeGreaterThanOrEqual(44)
    expect(row.stateSize).toBeGreaterThanOrEqual(14)
    expect(row.accentFilled).toBe(false)
  }

  // Opening a row gives the room the page under one heading, with the way back above it.
  await page.getByRole('button', { name: /^Encoding/ }).click()
  const headings = page.getByRole('heading', { level: 1 })
  await expect(headings).toHaveCount(1)
  await expect(headings).toHaveText('Encoding')
  await expect(page.locator('#room-heading')).toBeFocused()
  const trail = page.getByRole('navigation', { name: 'Breadcrumb' })
  await expect(trail.getByRole('button', { name: 'All settings' })).toBeVisible()
  await expect(trail.locator('[aria-current="page"]')).toHaveText('Encoding')
})

test('Encoding and Files & safety are setting rows that light up when changed and can be put back', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/encoding')
  for (const label of ['Hardware decoding', 'HDR tone-map engine']) {
    await expect(page.locator(`[data-setting-row="${label}"]`)).toBeVisible()
  }
  const toneMap = page.locator('[data-setting-row="HDR tone-map engine"]')
  await page.locator('#hdr-tone-map-mode').selectOption('Hardware')
  await expect(toneMap).toHaveAttribute('data-setting-changed', '')
  await expect(toneMap.getByText('was Software (compatible)')).toBeVisible()
  await toneMap.getByRole('button', { name: 'put back' }).click()
  await expect(page.locator('#hdr-tone-map-mode')).toHaveValue('Software')
  await expect(toneMap).not.toHaveAttribute('data-setting-changed', '')

  await page.goto('/#/settings/files')
  for (const label of ['Dry-run mode', 'Allow cross-filesystem replacement', 'Minimum free work disk', 'Cleanup retention']) {
    await expect(page.locator(`[data-setting-row="${label}"]`)).toBeVisible()
  }
  await expect(page.locator('.settings-detail .card .card')).toHaveCount(0)

  const crossFs = page.locator('[data-setting-row="Allow cross-filesystem replacement"]')
  await page.getByRole('checkbox', { name: 'Allow cross-filesystem replacement', exact: true }).check()
  await expect(crossFs).toHaveAttribute('data-setting-changed', '')
  await expect(crossFs.getByText('was Off')).toBeVisible()
  await crossFs.getByRole('button', { name: 'put back' }).click()
  await expect(page.getByRole('checkbox', { name: 'Allow cross-filesystem replacement', exact: true })).not.toBeChecked()

  const freeDisk = page.locator('[data-setting-row="Minimum free work disk"]')
  await page.locator('#free-disk').fill('20')
  await expect(freeDisk).toHaveAttribute('data-setting-changed', '')
  const actions = page.locator('[data-settings-actions]')
  await expect(actions).toHaveClass(/\bsticky-actions\b/)
  await expect(actions).toContainText('1 unsaved change')
  await actions.getByRole('button', { name: 'Discard' }).click()
  await expect(page.locator('#free-disk')).toHaveValue('10')
  await expect(actions).toHaveCount(0)
})

test('the settings save bar stays in reach, but scrolls with the page on a short viewport', async ({ page }) => {
  await mockSettings(page)
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/settings/encoding')
  await page.locator('#max-jobs').fill('2')
  const actions = page.locator('[data-settings-actions]')
  await expect(actions).toBeVisible()
  expect(await actions.evaluate(el => getComputedStyle(el).position)).toBe('sticky')
  await page.setViewportSize({ width: 812, height: 375 })
  expect(await actions.evaluate(el => getComputedStyle(el).position)).toBe('static')
})

for (const width of [320, 375, 2560]) {
  test(`settings rows stay clean and finger-sized at ${width}px`, async ({ page }) => {
    await mockSettings(page)
    await page.setViewportSize({ width, height: 900 })
    await page.goto('/#/settings')
    await expect(page.locator('[data-settings-room]')).toHaveCount(7)
    expect(await page.locator('main').evaluate(main => main.scrollWidth <= main.clientWidth)).toBe(true)
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)

    const rows = await page.locator('[data-settings-room]').evaluateAll(buttons => buttons.map(button => {
      const box = button.getBoundingClientRect()
      const group = button.closest('[data-settings-group]')!.getBoundingClientRect()
      const title = button.querySelector('.font-semibold')!.getBoundingClientRect()
      const state = button.querySelector('[data-room-state]')!.getBoundingClientRect()
      return {
        height: box.height, inside: box.left >= group.left - 1 && box.right <= group.right + 1,
        overflow: button.scrollWidth > button.clientWidth, titleRight: title.right, titleTop: title.top,
        stateLeft: state.left, stateTop: state.top, description: button.querySelector('.text-caption')!.getBoundingClientRect().width,
      }
    }))
    for (const row of rows) {
      expect(row.height).toBeGreaterThanOrEqual(44)
      expect(row.inside).toBe(true)
      expect(row.overflow).toBe(false)
      if (width >= 2560) {
        // On an ultrawide screen the state sits beside the words, which keep a readable measure.
        expect(row.stateLeft).toBeGreaterThan(row.titleRight)
        expect(row.description).toBeLessThanOrEqual(720)
      } else {
        expect(row.stateTop).toBeGreaterThan(row.titleTop)
      }
    }
  })
}

test('sidebar language menu fits its labels in expanded and collapsed rails', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/system')
  for (const collapsed of [false, true]) {
    if (collapsed) await page.getByRole('button', { name: 'Collapse sidebar' }).click()
    await page.getByRole('button', { name: 'Language: English' }).click()
    const menu = page.getByRole('listbox', { name: 'Language' })
    await expect(menu).toBeVisible()
    const bounds = await menu.boundingBox()
    expect(bounds!.width).toBeGreaterThanOrEqual(170)
    expect(bounds!.x).toBeGreaterThanOrEqual(0)
    expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(page.viewportSize()!.width)
    expect(await menu.evaluate(el => el.scrollWidth <= el.clientWidth)).toBe(true)
    expect(await menu.getByRole('option').first().evaluate(el => {
      const rect = el.getBoundingClientRect()
      return el.contains(document.elementFromPoint(rect.right - 12, rect.top + rect.height / 2))
    })).toBe(true)
    await page.keyboard.press('End')
    await expect(menu.getByRole('option').last()).toBeFocused()
    await page.keyboard.press('Escape')
    await expect(page.getByRole('button', { name: 'Language: English' })).toBeFocused()
  }
})

test('the language menu stays on screen when opened while the sidebar is still collapsing', async ({ page }) => {
  // Regression: the menu measured its place once, on open, relative to the rail. Opened while the
  // rail was still narrowing, it rode the rail's left edge off the screen. Slow CI runners caught
  // it; a long transition makes the race certain here.
  await mockSettings(page)
  await page.goto('/#/settings/system')
  await page.addStyleTag({ content: '.app-rail { transition-duration: 1500ms !important; }' })
  await page.getByRole('button', { name: 'Collapse sidebar' }).click()
  await page.getByRole('button', { name: 'Language: English' }).click()
  const menu = page.getByRole('listbox', { name: 'Language' })
  await expect(menu).toBeVisible()
  await page.waitForTimeout(1700)
  const bounds = await menu.boundingBox()
  expect(bounds!.x).toBeGreaterThanOrEqual(0)
  expect(bounds!.x + bounds!.width).toBeLessThanOrEqual(page.viewportSize()!.width)
})

test('system panels keep a consistent gap before backup and first-run setup', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/system')
  await expect(page.locator('#global-encoders')).toBeVisible()
  const gaps = await page.locator('[data-config-section]').evaluateAll(sections =>
    sections.slice(1).map((section, i) => section.getBoundingClientRect().top - sections[i].getBoundingClientRect().bottom),
  )
  for (const gap of gaps) expect(gap).toBeGreaterThanOrEqual(20)
})

test('system cards and encoder tiles remain separated and contained at every width', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/system')
  await expect(page.locator('#global-encoders')).toBeVisible()
  for (const width of [1920, 1280, 768, 375]) {
    await page.setViewportSize({ width, height: 980 })
    const issues = await page.locator('.settings-detail .grid').evaluateAll(grids => grids.flatMap(grid => {
      const parent = grid.getBoundingClientRect()
      const children = [...grid.children].map(child => child.getBoundingClientRect())
      return children.flatMap((rect, i) => {
        const outside = rect.left < parent.left - 1 || rect.right > parent.right + 1
        const overlap = children.slice(i + 1).some(other =>
          Math.min(rect.right, other.right) - Math.max(rect.left, other.left) > 1 &&
          Math.min(rect.bottom, other.bottom) - Math.max(rect.top, other.top) > 1)
        return outside || overlap ? [{ outside, overlap }] : []
      })
    }))
    expect(issues, `Card layout at ${width}px`).toEqual([])
  }
})

test('settings child pages use the same content width as their overview', async ({ page }) => {
  await mockSettings(page)
  await page.setViewportSize({ width: 1920, height: 1080 })
  await page.goto('/#/settings')
  await expect(page.locator('#settings-room-encoding')).toBeVisible()
  const main = await page.locator('.settings-layout').evaluate(el => el.parentElement!.clientWidth)
  for (const room of ['encoding', 'files', 'media-servers', 'download-managers', 'notifications', 'system']) {
    await page.goto(`/#/settings/${room}`)
    await expect(page.locator('.settings-detail-open')).toBeVisible()
    const body = await page.locator('.settings-detail-open').boundingBox()
    const heading = await page.locator('.page-header').boundingBox()
    expect(body!.width, room).toBeGreaterThanOrEqual(main - 2)
    expect(Math.abs(body!.x - heading!.x), room).toBeLessThan(1)
    expect(Math.abs(body!.width - heading!.width), room).toBeLessThan(1)
  }
})

test('the application icon is the server’s choice, so sidecars can show it too', async ({ page }) => {
  await mockSettings(page)
  let stored = 'stellar'
  const saved: string[] = []
  await page.route('**/api/settings/appearance', async (route) => {
    if (route.request().method() === 'PUT') {
      stored = route.request().postDataJSON().brandStyle
      saved.push(stored)
    }
    await route.fulfill({ json: { brandStyle: stored } })
  })
  await page.goto('/#/settings/system')
  const select = page.getByLabel('Application icon')
  await expect(select).toHaveValue('stellar')
  const preview = page.locator('#appearance canvas')
  for (const style of ['pulse', 'frame-stack']) {
    await select.selectOption(style)
    await expect.poll(() => saved.at(-1)).toBe(style)
    await expect(preview).toHaveAttribute('data-brand-style', style)
    await expect(preview).toHaveAttribute('data-light-motion', 'playing')
    // A second browser must learn the choice even without a cached preference.
    await page.evaluate(() => localStorage.removeItem('optimisarr.brand'))
    await page.reload()
    await expect(select).toHaveValue(style)
    await expect(page.locator('aside canvas').first()).toHaveAttribute('data-brand-style', style)
    await expect(page.locator('link[rel~="icon"]').first()).toHaveAttribute('href', new RegExp('/brand/' + style + '/favicon-'))
  }
  await select.selectOption('precession')
  await expect.poll(() => saved).toEqual(['pulse', 'frame-stack', 'precession'])
  await expect(page.getByText('Could not save the icon on the server')).toHaveCount(0)

  await page.unroute('**/api/settings/appearance')
  await page.route('**/api/settings/appearance', route => route.fulfill({ status: 500, json: { error: 'down' } }))
  await select.selectOption('stellar')
  await expect(page.getByRole('alert')).toContainText('Could not save the icon on the server')
})


test('hiding viewers refreshes playback immediately and persists the saved choice', async ({ page }) => {
  await mockSettings(page)
  let watcher = { id: 1, name: 'Plex', type: 'Plex', baseUrl: 'http://plex:32400', hasToken: true,
    enabled: true, refreshOnReplace: true, showViewerNames: true }
  await page.route('**/api/activity-watchers', r => json(r, [watcher]))
  await page.route('**/api/activity-watchers/1', r => {
    const saved = r.request().postDataJSON()
    watcher = { ...watcher, showViewerNames: saved.showViewerNames }
    return json(r, watcher)
  })
  await page.route('**/api/stats', r => json(r, { queued: 1 }))
  await page.route('**/api/queue/status', r => json(r, {
    canStart: false, manuallyPaused: false, runningJobs: 0,
    blockedReason: 'Paused while Plex is active (1 stream).',
    playbackHolds: [{watcher:'Plex',kind:'Movie',title:'Example Film',year:1999,
      user:watcher.showViewerNames ? 'Alex' : null, device:watcher.showViewerNames ? 'Living Room' : null,paused:false}],
  }))
  await page.goto('/#/settings/media-servers')
  const strip = page.locator('.status-strip-reason')
  await expect(strip).toContainText('Alex')
  await page.getByRole('button', {name:'Edit', exact:true}).click()
  const choice = page.getByRole('checkbox', {name:/Show who is watching/})
  await expect(choice).toBeChecked()
  await choice.uncheck()
  await page.getByRole('button', {name:'Save changes',exact:true}).click()
  await expect(strip).not.toContainText('Alex', {timeout:2000})
  await expect(strip).toContainText('Example Film')
  await expect(page.getByText('viewers hidden',{exact:true})).toBeVisible()
  await page.getByRole('button', {name:'Edit',exact:true}).click()
  await expect(choice).not.toBeChecked()
  expect(watcher.showViewerNames).toBe(false)
})

for (const refreshFails of [false, true]) {
  test(`hiding viewers discards an older poll when refresh ${refreshFails ? 'fails' : 'succeeds'}`, async ({ page }) => {
    await mockSettings(page)
    let hidden = false
    let pending: Route | undefined
    let holdNextPoll = false
    const watcher = { id: 1, name: 'Plex', type: 'Plex', baseUrl: 'http://plex:32400', hasToken: true,
      enabled: true, refreshOnReplace: true, showViewerNames: true }
    const status = (user: string | null) => ({ canStart: false, manuallyPaused: false, runningJobs: 0,
      blockedReason: 'Paused while Plex is active (1 stream).',
      playbackHolds: [{ watcher: 'Plex', kind: 'Movie', title: 'Example Film', user, paused: false }] })
    await page.route('**/api/activity-watchers', r => json(r, [{ ...watcher, showViewerNames: !hidden }]))
    await page.route('**/api/activity-watchers/1', r => {
      hidden = true
      return json(r, { ...watcher, showViewerNames: false })
    })
    await page.route('**/api/stats', r => json(r, { queued: 1 }))
    await page.route('**/api/queue/status', r => {
      if (holdNextPoll) { holdNextPoll = false; pending = r; return }
      if (hidden && refreshFails) return json(r, { error: 'unavailable' }, 503)
      return json(r, status(hidden ? null : 'Alex'))
    })
    await page.goto('/#/settings/media-servers')
    const strip = page.locator('.status-strip-reason')
    await expect(strip).toContainText('Alex')
    holdNextPoll = true
    await page.evaluate(async () => {
      const modulePath = '/src/lib/stores/counts.svelte.ts'
      const { counts } = await import(modulePath)
      void counts.refresh()
    })
    await expect.poll(() => pending !== undefined).toBe(true)
    await page.getByRole('button', { name: 'Edit', exact: true }).click()
    await page.getByRole('checkbox', { name: /Show who is watching/ }).uncheck()
    await page.getByRole('button', { name: 'Save changes', exact: true }).click()
    await expect(strip).not.toContainText('Alex')
    const lateResponse = page.waitForResponse('**/api/queue/status')
    await json(pending!, status('Alex'))
    await (await lateResponse).finished()
    await page.evaluate(() => new Promise(requestAnimationFrame))
    await expect(strip).not.toContainText('Alex')
    await expect(strip).not.toHaveAttribute('title', /Alex/)
    await expect(strip).toContainText(refreshFails ? 'Paused while Plex' : 'Example Film')
  })
}

for (const width of [390, 1440]) {
  test(`retained diagnostics can be pinned and collected with visible progress at ${width}px`, async ({ page }) => {
    await mockSettings(page)
    await page.setViewportSize({ width, height: 1000 })
    const id = '00000000-0000-4000-8000-000000000043'
    let capture = { id, status: 'Recording', startedAt: '2026-10-09T10:00:00Z', expiresAt: null, stoppedAt: null as string | null,
      scopedJobId: null, includePaths: false, eventsStored: 7, maximumEvents: 10000, eventLimitReached: false,
      pinned: false, bytesStored: 2048, maximumBytes: 4194304 }
    let receiptQueries = 0
    await page.route('**/api/diagnostics/capture**', async route => {
      const path = new URL(route.request().url()).pathname
      if (path.endsWith('/participants')) {
        receiptQueries++
        return json(route, [{ state: receiptQueries === 1 ? 'MirroredLocalEvidenceMayBePending' : 'Collected' }])
      }
      if (path.endsWith('/stop')) { capture = { ...capture, status: 'Stopped', stoppedAt: '2026-10-09T10:01:00Z' }; return json(route, capture) }
      if (path.endsWith('/pin')) { capture = { ...capture, pinned: route.request().postDataJSON().pinned }; return json(route, capture) }
      if (path.endsWith('/bundle')) {
        expect(path).toBe(`/api/diagnostics/capture/${id}/bundle`)
        expect(new URL(route.request().url()).searchParams.has('fromUtc')).toBe(false)
        expect(new URL(route.request().url()).searchParams.has('toUtc')).toBe(false)
        return json(route, { manifest: { participants: [{ state: 'Collected' }] } })
      }
      return json(route, path === '/api/diagnostics/captures' ? [capture] : capture)
    })
    await page.goto('/#/settings/system')
    const panel = page.locator('#diagnostic-capture')
    await panel.getByRole('button', { name: 'Pin evidence', exact: true }).click()
    await expect(panel.getByRole('button', { name: 'Unpin evidence', exact: true })).toBeVisible()
    await panel.getByLabel('From (optional)', { exact: true }).fill('2026-10-08T00:00')
    await panel.getByLabel('To (optional)', { exact: true }).fill('2026-10-08T01:00')
    const download = page.waitForEvent('download')
    await panel.getByRole('button', { name: 'Stop and collect', exact: true }).click()
    await expect(panel.getByText(/Collecting final uploads/)).toBeVisible()
    expect((await download).suggestedFilename()).toContain(`session-${id}`)
    await expect(panel.getByText('Enhanced diagnostics off', { exact: true })).toBeVisible()
    await expect(panel.getByRole('button', { name: 'Delete this capture', exact: true })).toHaveCount(0)
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  })
}

for (const width of [390, 1440]) {
  test(`clearing optional diagnostic job inputs restores session scope at ${width}px`, async ({ page }) => {
    await mockSettings(page)
    await page.setViewportSize({ width, height: 1000 })
    const id = '00000000-0000-4000-8000-000000000044'
    let capture: Record<string, unknown> | null = null
    await page.route('**/api/diagnostics/capture**', async route => {
      const path = new URL(route.request().url()).pathname
      if (path.endsWith('/bundle')) {
        expect(path).toBe(`/api/diagnostics/capture/${id}/bundle`)
        return json(route, { manifest: {} })
      }
      if (path.endsWith('/stop')) {
        capture = { ...capture, status: 'Stopped', stoppedAt: '2026-10-09T10:01:00Z' }
        return json(route, capture)
      }
      if (route.request().method() === 'POST') {
        expect(route.request().postDataJSON().scopedJobId).toBeNull()
        capture = { id, status: 'Recording', startedAt: '2026-10-09T10:00:00Z', expiresAt: null,
          scopedJobId: null, includePaths: false, eventsStored: 0, maximumEvents: 10000, eventLimitReached: false }
        return json(route, capture, 201)
      }
      return json(route, path === '/api/diagnostics/captures' ? capture ? [capture] : [] : capture)
    })
    await page.goto('/#/settings/system')
    const panel = page.locator('#diagnostic-capture')
    await panel.getByLabel('Job ID (optional)', { exact: true }).fill('0')
    await panel.getByRole('button', { name: 'Start capture', exact: true }).click()
    await expect(panel.getByRole('alert')).toContainText('valid positive job ID')
    await panel.getByLabel('Job ID (optional)', { exact: true }).fill('')
    await panel.getByRole('button', { name: 'Start capture', exact: true }).click()
    await expect(panel.getByText('Recording diagnostics', { exact: true })).toBeVisible()
    await panel.getByRole('button', { name: 'Stop capture', exact: true }).click()
    await expect(panel.getByText('Enhanced diagnostics off', { exact: true })).toBeVisible()
    await panel.getByLabel('Job ID to export (optional)', { exact: true }).fill('42')
    await expect(panel.getByLabel('From (optional)', { exact: true })).toBeDisabled()
    await panel.getByLabel('Job ID to export (optional)', { exact: true }).fill('')
    await expect(panel.getByLabel('From (optional)', { exact: true })).toBeEnabled()
    const download = page.waitForEvent('download')
    await panel.getByRole('button', { name: 'Download diagnostics', exact: true }).click()
    expect((await download).suggestedFilename()).toContain(`session-${id}`)
  })
}

function captureFixture(id: string, status = 'Stopped', scopedJobId: number | null = null) {
  return { id, status, scopedJobId, startedAt: '2026-10-09T10:00:00Z', expiresAt: null,
    stoppedAt: status === 'Recording' ? null : '2026-10-09T10:01:00Z', includePaths: false,
    eventsStored: 7, maximumEvents: 10000, eventLimitReached: false, pinned: false,
    retentionDays: 7, failureRetentionDays: 30, maximumBytes: 4194304, bytesStored: 2048 }
}

async function diagnosticSettings(page: Page, initial = [captureFixture('active', 'Recording')]) {
  await mockSettings(page)
  const state = { captures: initial, stopped: '', deleted: 0, starts: 0, failPoll: false }
  await page.route('**/api/diagnostics/capture**', async route => {
    const path = new URL(route.request().url()).pathname
    if (path.endsWith('/participants')) return json(route, state.failPoll ? { message: 'Unavailable' } : [{ state: 'Collected' }], state.failPoll ? 503 : 200)
    if (path.endsWith('/stop')) {
      state.stopped = path.split('/').at(-2)!
      const capture = state.captures.find(item => item.id === state.stopped)!
      capture.status = 'Stopped'; capture.stoppedAt = '2026-10-09T10:02:00Z'
      return json(route, capture)
    }
    if (path.endsWith('/bundle')) return json(route, { manifest: { omissions: state.failPoll ? ['Pending worker'] : [] } })
    if (route.request().method() === 'DELETE') {
      state.deleted++; state.captures = state.captures.filter(item => !path.endsWith('/' + item.id))
      return route.fulfill({ status: 204 })
    }
    if (route.request().method() === 'POST') { state.starts++; return json(route, captureFixture('new', 'Recording'), 201) }
    return json(route, path === '/api/diagnostics/captures' ? state.captures : state.captures[0] ?? null)
  })
  await page.goto('/#/settings/system')
  await expect(page.locator('#diagnostic-capture').getByLabel('Retained captures')).toBeVisible()
  return state
}

for (const width of [390, 1440]) {
  test(`diagnostic recording stays visible while exporting an older capture at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1000 })
    const state = await diagnosticSettings(page, [captureFixture('active', 'Recording'), captureFixture('older')])
    const panel = page.locator('#diagnostic-capture')
    await panel.getByLabel('Retained captures').selectOption('older')
    await expect(panel.getByText('Recording diagnostics', { exact: true })).toBeVisible()
    const download = page.waitForEvent('download', { timeout: 3000 })
    await panel.getByRole('button', { name: 'Stop and collect', exact: true }).click()
    expect((await download).suggestedFilename()).toContain('session-active')
    expect(state.stopped).toBe('active')
  })
}

test('diagnostic collection downloads available evidence when participant polling fails', async ({ page }) => {
  const state = await diagnosticSettings(page)
  state.failPoll = true
  const download = page.waitForEvent('download', { timeout: 3000 })
  await page.locator('#diagnostic-capture').getByRole('button', { name: 'Stop and collect', exact: true }).click()
  expect((await download).suggestedFilename()).toContain('session-active')
})

test('diagnostic settings follow capture changes from the persistent banner', async ({ page }) => {
  await diagnosticSettings(page)
  const download = page.waitForEvent('download')
  await page.getByRole('button', { name: 'Stop and collect', exact: true }).first().click()
  await download
  await expect(page.locator('#diagnostic-capture').getByText('Enhanced diagnostics off', { exact: true })).toBeVisible()
})

test('deleting a diagnostic capture asks first and clears unrelated export filters', async ({ page }) => {
  const state = await diagnosticSettings(page, [captureFixture('scoped', 'Stopped', 42), captureFixture('other')])
  const panel = page.locator('#diagnostic-capture')
  await expect(panel.getByLabel('Job ID to export (optional)', { exact: true })).toHaveValue('42')
  page.once('dialog', dialog => dialog.dismiss())
  await panel.getByRole('button', { name: 'Delete this capture', exact: true }).click()
  expect(state.deleted).toBe(0)
  page.once('dialog', dialog => dialog.accept())
  await panel.getByRole('button', { name: 'Delete this capture', exact: true }).click()
  await expect(panel.getByLabel('Retained captures')).toHaveValue('other')
  await expect(panel.getByLabel('Job ID to export (optional)', { exact: true })).toHaveValue('')
  await expect(panel.getByLabel('From (optional)', { exact: true })).toBeEnabled()
})

test('switching diagnostic captures clears a previous time range', async ({ page }) => {
  await diagnosticSettings(page, [captureFixture('first'), captureFixture('second')])
  const panel = page.locator('#diagnostic-capture')
  await panel.getByLabel('From (optional)', { exact: true }).fill('2026-10-08T00:00')
  await panel.getByLabel('Retained captures').selectOption('second')
  await expect(panel.getByLabel('From (optional)', { exact: true })).toHaveValue('')
})

for (const value of ['', '1.5']) {
  test(`diagnostic retention rejects invalid whole-day input ${JSON.stringify(value)}`, async ({ page }) => {
    const state = await diagnosticSettings(page, [captureFixture('old')])
    const panel = page.locator('#diagnostic-capture')
    await panel.getByLabel('Routine retention (days)', { exact: true }).fill(value)
    await panel.getByRole('button', { name: 'Start capture', exact: true }).click()
    await expect(panel.getByRole('alert')).toContainText('whole')
    expect(state.starts).toBe(0)
  })
}

test('AI super-resolution settings stay hidden behind the experimental switch until it is saved on', async ({ page }) => {
  await mockSettings(page)
  let current: Record<string, unknown> = settings
  let saved: Record<string, unknown> | null = null
  let detections = 0
  await page.route('**/api/settings', async route => {
    if (route.request().method() === 'PUT') {
      saved = route.request().postDataJSON() as Record<string, unknown>
      current = saved
      return json(route, saved)
    }
    return json(route, current)
  })
  await page.route('**/api/system/super-resolution/realcugan', route => { detections++; return json(route, realCugan) })
  await page.goto('/#/settings')

  await expect(page.getByText('Off — video jobs keep the normal pipeline')).toBeVisible()
  await page.getByRole('button', { name: /^AI super-resolution/ }).click()

  // Off: only the switch is offered, and nothing about the engine runs.
  const toggle = page.getByLabel('Enable AI super-resolution (experimental)')
  await expect(toggle).toBeVisible()
  await expect(page.locator('#sr-preset')).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Test with a real sample run' })).toHaveCount(0)
  expect(detections).toBe(0)

  // Switching it on reveals the engine settings; testing waits until the switch is saved.
  await toggle.check()
  await expect(page.getByText('Save to turn AI super-resolution on, then check and test the engine here.')).toBeVisible()
  await page.getByLabel('Content preset').selectOption('pro')
  // The preset's tooltip also says "denoise level", so target the control itself.
  await page.locator('#sr-noise').selectOption('3')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  const section = (saved as { superResolution?: Record<string, unknown> } | null)?.superResolution
  expect(section).toMatchObject({ enabled: true, preset: 'pro', noiseLevel: 3 })

  // Saved on, the room checks the machine's real, mocked readiness.
  await expect(page.getByText('Installed and configured — run the probe to prove the runtime.')).toBeVisible()

  // Restoring defaults resets the engine configuration but leaves the switch as it was.
  await page.getByRole('button', { name: 'Restore defaults' }).click()
  await page.getByRole('button', { name: 'Save settings' }).click()
  const restored = (saved as { superResolution?: Record<string, unknown> } | null)?.superResolution
  expect(restored).toMatchObject({ enabled: true, preset: 'mixed', noiseLevel: 1 })
})

test('the super-resolution probe reports a real sample run and a failed save stays explicit', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  await page.route('**/api/system/super-resolution/realcugan/probe', route =>
    json(route, { success: true, exitCode: 0, error: null, outputTail: '', deviceUsed: 'auto' }))
  await page.goto("/#/settings/super-resolution")

  await page.getByRole('button', { name: 'Test with a real sample run' }).click()
  await expect(page.getByText('The engine produced an upscaled sample on device auto.')).toBeVisible()

  // A rejected save surfaces the server's specific error instead of pretending it worked.
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, enabled)
    // The wire error shape is flat: { code, error } with a human fallback string.
    return json(route, { code: 'superResolution.modelUnavailable', error: 'The models-pro model set ships no model for scale 2x at noise level 1.' }, 400)
  })
  await page.getByLabel('Content preset').selectOption('pro')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('no model for scale 2x')).toBeVisible()
})

test('super-resolution offers specific GPUs, keeps a saved device visible, and describes the chosen scale', async ({ page }) => {
  await mockSettings(page)
  const saved = { ...settings, superResolution: { ...settings.superResolution, enabled: true, scale: 3, device: 'gpu:5' } }
  await page.route('**/api/settings', route => json(route, saved))
  await page.goto('/#/settings/super-resolution')

  const device = page.locator('#sr-device')
  await expect(device).toHaveValue('gpu:5')
  await expect(device.locator('option')).toHaveText(['Automatic (Vulkan)', 'CPU', 'Vulkan GPU 0', 'Vulkan GPU 1', 'Vulkan GPU 2', 'Vulkan GPU 3', 'Vulkan GPU 5'])
  await device.selectOption('gpu:1')
  await expect(device).toHaveValue('gpu:1')
  await expect(page.getByText('At 3×, a 1080p source becomes 3240p.')).toBeVisible()
})

test('the managers can be asked which files they track, and one that cannot answer says so', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/arr-connections', route => json(route, [
    { id: 1, name: 'Radarr', type: 'Radarr', baseUrl: 'http://radarr:7878', hasApiKey: true, enabled: true, rescanAfterChanges: true, createdAt: '2026-11-07T00:00:00Z', updatedAt: '2026-11-07T00:00:00Z' },
  ]))
  await page.route('**/api/arr-connections/tracking', route => json(route, [
    { id: 1, name: 'Radarr', reachable: true, trackedFiles: 412, foundInLibraries: 410, unclear: 3, notFound: 2 },
    { id: 2, name: 'Sonarr', reachable: false, trackedFiles: 0, foundInLibraries: 0, unclear: 0, notFound: 0 },
    { id: 3, name: 'Sonarr', reachable: true, trackedFiles: 5, foundInLibraries: 5, unclear: 0, notFound: 0 },
  ]))
  await page.goto('/#/settings/download-managers')

  await page.getByRole('button', { name: 'Check tracked files' }).click()

  const results = page.getByTestId('arr-tracking')
  await expect(results).toContainText('Radarr tracks 412 files: 410 matched in your libraries, 3 possible matches, 2 not found.')
  await expect(results).toContainText('Sonarr could not be asked.')
})

test('a manager asked to rescan after changes says so, and the choice can be turned off', async ({ page }) => {
  await mockSettings(page)
  const radarr = { id: 1, name: 'Radarr', type: 'Radarr', baseUrl: 'http://radarr:7878', hasApiKey: true, enabled: true, rescanAfterChanges: true, createdAt: '2026-11-07T00:00:00Z', updatedAt: '2026-11-07T00:00:00Z' }
  await page.route('**/api/arr-connections', route => json(route, [radarr]))
  let saved: Record<string, unknown> | null = null
  await page.route('**/api/arr-connections/1', route => {
    saved = route.request().postDataJSON()
    return json(route, { ...radarr, rescanAfterChanges: false })
  })
  await page.goto('/#/settings/download-managers')

  await expect(page.locator('li').filter({ hasText: 'http://radarr:7878' }).getByText('Rescans', { exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Edit' }).click()
  const rescan = page.getByRole('checkbox', { name: 'Rescan after changes' })
  await expect(rescan).toBeChecked()
  await rescan.uncheck()
  await page.getByRole('button', { name: 'Save changes' }).click()

  await expect.poll(() => saved?.rescanAfterChanges).toBe(false)
})

test('a connection\'s import webhook shows its URL and a password once, and the last delivery', async ({ page }) => {
  await mockSettings(page)
  const sonarr = {
    id: 4, name: 'Sonarr', type: 'Sonarr', baseUrl: 'http://sonarr:8989', hasApiKey: true, enabled: true, rescanAfterChanges: true,
    createdAt: '2026-11-07T00:00:00Z', updatedAt: '2026-11-07T00:00:00Z',
    webhookEnabled: false, webhookPath: '/api/arr-webhooks/4', remotePathPrefix: null, localPathPrefix: null,
    webhookLastReceivedAt: null, webhookLastOutcome: null, webhookLastDetail: null,
  }
  let current = sonarr
  await page.route('**/api/arr-connections', route => json(route, [current]))
  let issued = 0
  await page.route('**/api/arr-connections/4/webhook-password', route => {
    issued++
    current = {
      ...sonarr, webhookEnabled: true, webhookLastReceivedAt: new Date().toISOString(), webhookLastOutcome: 'Queued',
      webhookLastDetail: 'Queued Show/Season 01/S01E01.mkv.',
    }
    return json(route, { username: 'optimisarr', password: 'fabricated-password-0123456789', webhookPath: '/api/arr-webhooks/4' })
  })
  await page.goto('/#/settings/download-managers')

  await page.getByRole('button', { name: 'Edit' }).click()
  const webhook = page.getByTestId('arr-webhook')
  await expect(webhook).toContainText('The webhook is off.')
  await expect(webhook.getByTestId('arr-webhook-last')).toContainText('Nothing received yet.')

  await webhook.getByRole('button', { name: 'Create webhook password' }).click()

  await expect.poll(() => issued).toBe(1)
  const origin = new URL(page.url()).origin
  await expect(webhook.getByLabel('Webhook URL')).toHaveValue(`${origin}/api/arr-webhooks/4`)
  await expect(webhook.getByLabel('Username')).toHaveValue('optimisarr')
  await expect(webhook.getByLabel('Password')).toHaveValue('fabricated-password-0123456789')
  await expect(webhook).toContainText('it cannot be shown again')
  await expect(webhook).toContainText('Turn on On File Import and On File Upgrade')
  await expect(webhook.getByTestId('arr-webhook-last')).toContainText('Queued')
  await expect(webhook.getByTestId('arr-webhook-last')).toContainText('Queued Show/Season 01/S01E01.mkv.')
  await expect(page.locator('li').filter({ hasText: 'http://sonarr:8989' }).getByText('webhook', { exact: true })).toBeVisible()
})

test('a saved webhook password is never shown again, and a path mapping is saved with the connection', async ({ page }) => {
  await mockSettings(page)
  const radarr = {
    id: 5, name: 'Radarr', type: 'Radarr', baseUrl: 'http://radarr:7878', hasApiKey: true, enabled: true, rescanAfterChanges: true,
    createdAt: '2026-11-07T00:00:00Z', updatedAt: '2026-11-07T00:00:00Z',
    webhookEnabled: true, webhookPath: '/api/arr-webhooks/5', remotePathPrefix: '/movies', localPathPrefix: '/data/movies',
    webhookLastReceivedAt: '2026-11-07T00:00:00Z', webhookLastOutcome: 'NotInLibrary', webhookLastDetail: '/elsewhere/Film.mkv is not inside any enabled library.',
  }
  await page.route('**/api/arr-connections', route => json(route, [radarr]))
  let saved: Record<string, unknown> | null = null
  await page.route('**/api/arr-connections/5', route => {
    saved = route.request().postDataJSON()
    return json(route, radarr)
  })
  await page.goto('/#/settings/download-managers')

  await page.getByRole('button', { name: 'Edit' }).click()
  const webhook = page.getByTestId('arr-webhook')
  await expect(webhook).toContainText('Set. It cannot be shown again.')
  await expect(webhook.getByLabel('Password')).toHaveCount(0)
  await expect(webhook.getByTestId('arr-webhook-last')).toContainText('Not in any enabled library')

  await expect(page.getByLabel('Folder in Radarr')).toHaveValue('/movies')
  await page.getByLabel('Same folder in Optimisarr').fill('/media/movies')
  await page.getByRole('button', { name: 'Save changes' }).click()

  await expect.poll(() => saved?.localPathPrefix).toBe('/media/movies')
  expect(saved?.remotePathPrefix).toBe('/movies')
})

test('a new connection says to save it before setting up its webhook', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/download-managers')

  await expect(page.getByText('Save this connection first, then edit it to set up its webhook.')).toBeVisible()
  await expect(page.getByTestId('arr-webhook')).toHaveCount(0)
})

test('each super-resolution engine can be checked and tested on its own', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  await page.route('**/api/system/super-resolution/realesrgan', route => json(route, { ...realCugan, engine: 'realesrgan', modelDirectory: 'models', readiness: 'NotInstalled' }))
  let probed = false
  await page.route('**/api/system/super-resolution/realesrgan/probe', route => {
    probed = true
    return json(route, { success: true, exitCode: 0, error: null, outputTail: '', deviceUsed: 'auto' })
  })
  await page.goto('/#/settings/super-resolution')

  await page.getByLabel('Engine to check').selectOption('realesrgan')

  await expect(page.getByText('Not installed — the engine executable was not found.')).toBeVisible()
  await page.getByRole('button', { name: 'Test with a real sample run' }).click()
  await expect(page.getByText('The engine produced an upscaled sample on device auto.')).toBeVisible()
  expect(probed).toBe(true)
})

test('choosing the CPU warns that Real-ESRGAN cannot use it', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  await page.goto('/#/settings/super-resolution')

  await page.locator('#sr-device').selectOption('cpu')

  await expect(page.getByText('Real-ESRGAN has no CPU mode')).toBeVisible()
})

test('switching engines while a check runs never shows the other engines answer', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  let answerCugan = () => {}
  await page.route('**/api/system/super-resolution/realcugan', async route => {
    await new Promise<void>(release => { answerCugan = release })
    await json(route, realCugan)
  })
  await page.route('**/api/system/super-resolution/realesrgan', route => json(route, { ...realCugan, engine: 'realesrgan', readiness: 'NotInstalled' }))
  await page.goto('/#/settings/super-resolution')
  await expect.poll(() => answerCugan.toString()).not.toBe('() => {}')

  await page.getByLabel('Engine to check').selectOption('realesrgan')
  answerCugan()

  await expect(page.getByText('Not installed — the engine executable was not found.')).toBeVisible()
  await expect(page.getByText('Installed and configured — run the probe to prove the runtime.')).toHaveCount(0)
})

test('the super-resolution probe shows software Vulkan, driver diagnostics and hardware GPUs', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  await page.route('**/api/system/super-resolution/realcugan/probe', route =>
    json(route, {
      success: true,
      exitCode: 0,
      error: null,
      outputTail: 'DRIVER: Searching for driver manifest files\n[0 llvmpipe (LLVM 20.1.2, 256 bits)]  queueC=0[1]',
      deviceUsed: 'auto',
      detectedDevice: 'llvmpipe (LLVM 20.1.2, 256 bits)',
      usingSoftwareVulkan: true,
      warning: "Upscaling ran on software Vulkan (llvmpipe (LLVM 20.1.2, 256 bits)) on the CPU instead of a GPU. Add 'graphics' to NVIDIA_DRIVER_CAPABILITIES.",
    }))
  await page.goto('/#/settings/super-resolution')

  await page.getByRole('button', { name: 'Test with a real sample run' }).click()
  const warnBanner = page.locator('.tone-warn')
  await expect(warnBanner).toContainText('llvmpipe')
  await expect(warnBanner).toContainText('NVIDIA_DRIVER_CAPABILITIES')
  await expect(page.locator('.tone-ok')).toHaveCount(0)
  const driverTrace = page.getByText('DRIVER: Searching for driver manifest files', { exact: false })
  await expect(driverTrace).toBeHidden()
  await page.getByText('Technical details', { exact: true }).click()
  await expect(driverTrace).toBeVisible()

  await page.route('**/api/system/super-resolution/realcugan/probe', route =>
    json(route, {
      success: true,
      exitCode: 0,
      error: null,
      outputTail: '[0 NVIDIA GeForce GTX 1050]  queueC=0[1]',
      deviceUsed: 'auto',
      detectedDevice: 'NVIDIA GeForce GTX 1050',
      usingSoftwareVulkan: false,
      warning: null,
    }))
  await page.getByRole('button', { name: 'Test with a real sample run' }).click()
  await expect(page.locator('.tone-ok')).toContainText('NVIDIA GeForce GTX 1050')
})

test('typing the saved free-disk headroom back clears the dirty state, and saved notices do not stay sticky across rooms', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', async (route) => {
    if (route.request().method() === 'PUT') return json(route, route.request().postDataJSON())
    return json(route, settings)
  })
  await page.goto('/#/settings/files')

  const freeDisk = page.locator('#free-disk')
  const freeDiskRow = page.locator('[data-setting-row]', { has: freeDisk })
  await freeDisk.fill('20')
  await expect(freeDiskRow).toHaveAttribute('data-setting-changed', '')
  await expect(page.locator('[data-settings-actions]')).toHaveCSS('position', 'sticky')

  await freeDisk.fill('10')
  await expect(freeDiskRow).not.toHaveAttribute('data-setting-changed', '')
  await expect(page.locator('[data-settings-actions]')).toHaveCount(0)

  await freeDisk.fill('25')
  await page.getByRole('button', { name: 'Save settings', exact: true }).click()
  await expect(page.locator('[data-settings-actions]')).toContainText('Settings saved.')
  await expect(page.locator('[data-settings-actions]')).toHaveCSS('position', 'static')

  await page.getByRole('button', { name: 'All settings' }).click()
  await expect(page.locator('[data-settings-actions]')).toHaveCount(0)
})

test('opening remote workers directly shows its own heading even when workers are switched off', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', route => json(route, { ...settings, remoteWorkersAvailable: true, remoteWorkersEnabled: false }))
  await page.goto('/#/settings/workers')
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Remote workers')
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' })).toContainText('Remote workers')
})

test('a help tip longer than the window can be scrolled to its end', async ({ page }) => {
  await page.setViewportSize({ width: 700, height: 260 })
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await page.addInitScript(() => localStorage.setItem('optimisarr:locale', 'ru'))
  await mockSettings(page)
  await page.goto('/#/settings/encoding')
  await expect(page.locator('main h1')).toBeVisible()
  await page.locator('html').evaluate((element) => { element.style.fontSize = '125%' })
  await page.locator('.workload-details summary').click()

  // Find a tip whose text overflows the room it is given, and scroll it with the wheel.
  const wrappers = page.locator('main span.group:has([role="tooltip"])')
  let scrolled = false
  for (const wrapper of await wrappers.all()) {
    await wrapper.locator('button').scrollIntoViewIfNeeded()
    await wrapper.locator('button').hover()
    const tip = wrapper.locator('[role="tooltip"]')
    await expect(tip).toBeVisible()
    const overflows = await tip.evaluate((el) => el.scrollHeight > el.clientHeight + 4)
    if (!overflows) continue
    await tip.hover()
    await page.mouse.wheel(0, 60)
    await expect.poll(() => tip.evaluate((el) => el.scrollTop)).toBeGreaterThan(0)
    scrolled = true
    break
  }
  expect(scrolled).toBe(true)
})
