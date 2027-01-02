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
    ...['h264', 'hevc', 'av1'].map(codec => ({ name: `software_${codec}`, codec, mode: 'CPU', available: true })),
    { name: 'h264_qsv', codec: 'h264', mode: 'Intel QSV', available: true },
    { name: 'hevc_qsv', codec: 'hevc', mode: 'Intel QSV', available: true },
    { name: 'av1_qsv', codec: 'av1', mode: 'Intel QSV', available: false },
  ],
  nvidiaRuntimeAvailable: false,
  driDeviceAvailable: true,
  error: null,
}

const locales = ['en', 'de', 'es', 'fr', 'it', 'ja', 'pl', 'pt', 'ru', 'vi', 'zh']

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

const loggingSettings = {
  level: { value: 'Normal', source: 'Default', variable: 'OPTIMISARR_LOG_LEVEL', variableInvalid: false },
  folder: { value: '/config/logs', source: 'Default', variable: 'OPTIMISARR_LOG_DIR', variableInvalid: false },
  keepDays: { value: 90, source: 'Default', variable: 'OPTIMISARR_LOG_KEEP_DAYS', variableInvalid: false },
  maxMegabytes: { value: 500, source: 'Default', variable: 'OPTIMISARR_LOG_MAX_MB', variableInvalid: false },
  defaultFolder: '/config/logs',
  storage: { folder: '/config/logs', usingFallback: false, unavailable: false, usedBytes: 39845888 },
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
    if (path === '/api/settings/logging') return json(route, loggingSettings)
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
    ['System', ['Appearance', 'Logging', 'Tools', 'Hardware acceleration', 'Encoders', 'Backup & restore', 'First-run setup']],
  ])

  for (const [room, headings] of expectedRooms) {
    await page.getByRole('button', { name: new RegExp(`^${room}`) }).click()
    const sections = page.locator('[data-config-section]')
    await expect(sections.getByRole('heading', { level: 2 })).toHaveText(headings)
    await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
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
    return json(route, { ...settings, remoteWorkersAvailable: true, remoteWorkersEnabled: true, workloadConcurrencyMode: 'Automatic', nonVideoSlots: 0,
      evidenceValidationSlots: 1, automaticNonVideoSlots: 1, automaticEvidenceValidationSlots: 2 })
  })
  await page.goto('/#/settings/encoding')
  await page.getByText('Extra jobs alongside video').click()
  await expect(page.getByText('1 video · 1 extra music or photo · 2 worker results')).toBeVisible()
  await page.getByLabel('How many extra jobs').selectOption('Manual')
  await page.getByLabel('Extra music and photo jobs').fill('2')
  await page.getByLabel('Worker results checked at once').fill('3')
  await expect(page.getByText('1 video · 2 extra music or photo · 3 worker results')).toBeVisible()
  await page.getByRole('button', { name: 'Save settings' }).click()
  expect(saved).toMatchObject({ workloadConcurrencyMode: 'Manual', nonVideoSlots: 2, evidenceValidationSlots: 3 })
  await page.setViewportSize({ width: 375, height: 667 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
})

test('strict sidecar verification defaults on and an explicit opt-out is saved', async ({ page }) => {
  await mockSettings(page)
  let current = { ...settings, remoteWorkersAvailable: true, workerVerificationRequired: true }
  await page.route('**/api/settings', async route => {
    if (route.request().method() === 'PUT') current = route.request().postDataJSON()
    return json(route, current)
  })
  await page.goto('/#/settings/files')
  const strict = page.getByRole('checkbox', { name: 'Workers check what they encode', exact: true })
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

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  await page.getByRole('button', { name: /^Files & safety/ }).click()
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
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
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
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
    await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  }
})

test('information tooltips are translated, populated, and readable in every locale', async ({ page }) => {
  // This traverses every tooltip in two rooms across all ten locales.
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
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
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
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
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
  await expect(page.locator('[data-settings-room]')).toHaveCount(8)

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
  await expect(trail.getByRole('link', { name: 'Settings' })).toBeVisible()
  await expect(trail.locator('[aria-current="page"]')).toHaveText('Encoding')
})

test('Encoding and Files & safety are setting rows that light up when changed and can be put back', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/encoding')
  for (const label of ['Hardware decoding', 'How HDR is turned into SDR']) {
    await expect(page.locator(`[data-setting-row="${label}"]`)).toBeVisible()
  }
  const toneMap = page.locator('[data-setting-row="How HDR is turned into SDR"]')
  await page.locator('#hdr-tone-map-mode').selectOption('Hardware')
  await expect(toneMap).toHaveAttribute('data-setting-changed', '')
  await expect(toneMap.getByText('was Software (compatible)')).toBeVisible()
  await toneMap.getByRole('button', { name: 'put back' }).click()
  await expect(page.locator('#hdr-tone-map-mode')).toHaveValue('Software')
  await expect(toneMap).not.toHaveAttribute('data-setting-changed', '')

  await page.goto('/#/settings/files')
  for (const label of ['Lock replacing (dry-run)', 'Allow replacing between different disks', 'Free space on the work disk', 'Keep replaced originals']) {
    await expect(page.locator(`[data-setting-row="${label}"]`)).toBeVisible()
  }
  await expect(page.locator('.settings-detail .card .card')).toHaveCount(0)

  const crossFs = page.locator('[data-setting-row="Allow replacing between different disks"]')
  await page.getByRole('checkbox', { name: 'Allow replacing between different disks', exact: true }).check()
  await expect(crossFs).toHaveAttribute('data-setting-changed', '')
  await expect(crossFs.getByText('was Off')).toBeVisible()
  await crossFs.getByRole('button', { name: 'put back' }).click()
  await expect(page.getByRole('checkbox', { name: 'Allow replacing between different disks', exact: true })).not.toBeChecked()

  const freeDisk = page.locator('[data-setting-row="Free space on the work disk"]')
  await page.locator('#free-disk-number').fill('20')
  await expect(freeDisk).toHaveAttribute('data-setting-changed', '')
  const actions = page.locator('[data-settings-actions]')
  await expect(actions).toHaveClass(/\bsticky-actions\b/)
  await expect(actions).toContainText('1 unsaved change')
  await actions.getByRole('button', { name: 'Discard' }).click()
  await expect(page.locator('#free-disk-number')).toHaveValue('10')
  await expect(actions).toHaveCount(0)
})

test('the files room says how long originals stay, and whether free space is checked', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', route => json(route, { ...settings, dryRunMode: false }))
  await page.goto('/#/settings/files')
  const state = page.locator('[data-settings-room="files"]')
  await page.locator('#cleanup-retention-number').fill('30')
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  await expect(state).toContainText('originals deleted after 30 days')
  await state.click()
  await page.locator('#cleanup-retention').selectOption({ label: 'Until I approve each one' })
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  await expect(state).toContainText('Keeps 10 GB free · originals kept until you approve')
  await state.click()
  await page.locator('#free-disk').selectOption({ label: 'Start jobs anyway' })
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  await expect(state).toContainText('Free space not checked · originals kept until you approve')
})

test('a number that can be switched off never needs a 0, and an empty box brings the last one back', async ({ page }) => {
  await mockSettings(page)
  let saved: Record<string, unknown> | null = null
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, settings)
    saved = route.request().postDataJSON() as Record<string, unknown>
    return json(route, saved)
  })
  await page.goto('/#/settings/files')
  const keep = page.getByLabel('Keep replaced originals', { exact: true }).and(page.locator('select'))
  const days = page.getByRole('spinbutton', { name: 'Keep replaced originals' })
  await expect(keep.locator('option:checked')).toHaveText('For a number of days')
  await expect(days).toHaveValue('14')

  // Nothing but a whole number above 0 is taken over.
  for (const typed of ['', '0', '-3', '2.5']) {
    await days.fill(typed)
    await days.blur()
    await expect(days).toHaveValue('14')
  }
  await expect(page.locator('[data-settings-actions]')).toHaveCount(0)

  await keep.selectOption({ label: 'Until I approve each one' })
  await expect(days).toHaveCount(0)
  await expect(page.locator('[data-setting-row="Keep replaced originals"]').getByText('was 14 days')).toBeVisible()
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  expect(saved).toMatchObject({ replacementQuarantineRetentionDays: 0 })

  // Switching it on again starts from the number it had.
  await keep.selectOption({ label: 'For a number of days' })
  await expect(days).toHaveValue('14')

  await page.goto('/#/settings/encoding')
  await expect(page.locator('#cpu-threads option:checked')).toHaveText('No limit')
  await page.locator('#cpu-threads').selectOption({ label: 'Limit each job' })
  await expect(page.locator('#cpu-threads-number')).toHaveValue('4')
})

test('only encoders this server has can be chosen, and the page says what the chosen one can make', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/encoding')
  const encoder = page.locator('#encoder-mode')
  const formats = page.locator('[data-encoder-formats]')
  await expect(encoder.locator('option')).toHaveText(['Automatic', 'Processor (CPU)', 'NVIDIA graphics (NVENC): not found here',
    'AMD graphics (AMF): not found here', 'Intel graphics (Quick Sync)', 'Linux graphics driver (VAAPI): not found here'])
  await expect(encoder.locator('option:disabled')).toHaveCount(3)
  await expect(formats).toHaveCount(0)

  await encoder.selectOption('IntelQsv')
  await expect(formats).toHaveText('Works on this server for HEVC and H.264. Libraries that save video as AV1 will fail on this server.')
  await encoder.selectOption('Cpu')
  await expect(formats).toHaveText('Works on this server for HEVC, H.264, and AV1.')
})

test('a saved encoder this server no longer has stays visible, with what to do', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', route => json(route, { ...settings, encoderMode: 'NvidiaNvenc' }))
  await page.goto('/#/settings/encoding')
  await expect(page.locator('#encoder-mode')).toHaveValue('NvidiaNvenc')
  await expect(page.locator('[data-encoder-formats]')).toHaveText('This server doesn’t have it, so every video it encodes will fail. Choose Automatic.')
})

test('every encoder is offered while the server cannot test its hardware', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/system/hardware', route => json(route, { code: 'x', error: 'no' }, 500))
  await page.goto('/#/settings/encoding')
  await expect(page.locator('#encoder-mode option')).toHaveCount(6)
  await expect(page.locator('#encoder-mode option:disabled')).toHaveCount(0)
})

test('worker results are only mentioned while workers are on', async ({ page }) => {
  await mockSettings(page)
  let workers = false
  await page.route('**/api/settings', route => json(route, { ...settings, workloadConcurrencyMode: 'Manual', nonVideoSlots: 1, evidenceValidationSlots: 2,
    automaticNonVideoSlots: 1, automaticEvidenceValidationSlots: 1, remoteWorkersAvailable: true, remoteWorkersEnabled: workers }))
  await page.goto('/#/settings/encoding')
  await page.getByText('Extra jobs alongside video', { exact: true }).click()
  await expect(page.locator('#non-video-slots')).toBeVisible()
  await expect(page.locator('#evidence-slots')).toHaveCount(0)
  await expect(page.locator('[data-workload-preview] strong')).toHaveText('1 video · 1 extra music or photo')
  workers = true
  await page.reload()
  await page.getByText('Extra jobs alongside video', { exact: true }).click()
  await expect(page.locator('#evidence-slots')).toBeVisible()
  await expect(page.locator('[data-workload-preview] strong')).toHaveText('1 video · 1 extra music or photo · 2 worker results')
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
    await expect(page.locator('[data-settings-room]')).toHaveCount(8)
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

test('a refused backup says which entries are wrong', async ({ page }) => {
  const reasons = [
    'Notification target #2: URL must be an absolute http(s) URL.',
    'Sonarr/Radarr connection #1: Name is required.',
    `Unknown setting key: ${'x'.repeat(200)}.`,
  ]
  await page.setViewportSize({ width: 360, height: 740 })
  await mockSettings(page)
  await page.route('**/api/settings/import', route => json(route, {
    code: 'settings.import.invalid', error: 'The config file is invalid.', details: [...reasons, { unexpected: true }],
  }, 400))
  await page.goto('/#/settings/system')

  await page.locator('#global-backup input[type="file"]').setInputFiles({
    name: 'optimisarr-config.json', mimeType: 'application/json', buffer: Buffer.from('{}'),
  })

  const refusal = page.locator('#global-backup .tone-bad')
  await expect(refusal).toContainText('The config file is invalid.')
  for (const reason of reasons) await expect(refusal).toContainText(reason)
  await expect(refusal).not.toContainText('[object Object]')
  expect(await refusal.evaluate(box => box.scrollWidth <= box.clientWidth)).toBe(true)
})

test('an import names the entries that need a token again and those added beside another', async ({ page }) => {
  const longName = `Hook ${'x'.repeat(120)} (Webhook)`
  let imported = { secretsCleared: ['Plex (Plex)', longName], addedBesideSameName: ['Home (Radarr)'] }
  let refused = false
  await page.setViewportSize({ width: 360, height: 740 })
  await mockSettings(page)
  await page.route('**/api/settings/import', route => refused ? json(route, { error: 'The config file is invalid.' }, 400) : json(route, {
    applied: true, errors: [], librariesCreated: 0, librariesUpdated: 0, watchersCreated: 0, watchersUpdated: 1,
    targetsCreated: 0, targetsUpdated: 1, arrConnectionsCreated: 1, arrConnectionsUpdated: 0, settingsApplied: 0, ...imported,
  }))
  await page.goto('/#/settings/system')
  const chooseFile = () => page.locator('#global-backup input[type="file"]').setInputFiles({
    name: 'optimisarr-config.json', mimeType: 'application/json', buffer: Buffer.from('{}'),
  })

  await chooseFile()

  const warnings = page.locator('#global-backup .tone-warn')
  await expect(warnings).toHaveCount(2)
  await expect(warnings.nth(0)).toContainText(`Check the address of each of these, then enter its token or key again: Plex (Plex), ${longName}.`)
  await expect(warnings.nth(1)).toContainText('same name: Home (Radarr).')
  expect(await warnings.nth(0).evaluate(box => box.scrollWidth <= box.clientWidth)).toBe(true)

  // The next file says nothing about the last one, whether it is refused or imported.
  refused = true
  await chooseFile()
  await expect(page.locator('#global-backup .tone-bad')).toBeVisible()
  await expect(warnings).toHaveCount(0)

  refused = false
  imported = { secretsCleared: [], addedBesideSameName: [] }
  await chooseFile()
  await expect(page.locator('#global-backup .tone-ok')).toBeVisible()
  await expect(warnings).toHaveCount(0)
})

test('a backup that is not valid JSON is refused without showing any of it', async ({ page }) => {
  await mockSettings(page)
  await page.goto('/#/settings/system')

  await page.locator('#global-backup input[type="file"]').setInputFiles({
    name: 'optimisarr-config.json', mimeType: 'application/json', buffer: Buffer.from('{"token": sekret123456}'),
  })

  await expect(page.locator('#global-backup .tone-bad')).toHaveText('The config file is invalid.')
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

test('colour-blind mode is local, survives reload and replaces the icon picker', async ({ page }) => {
  await mockSettings(page)
  await page.addInitScript(() => localStorage.setItem('optimisarr.brand', 'stellar'))
  await page.goto('/#/settings/system')
  await expect(page.locator('aside canvas').first()).toHaveAttribute('data-brand-style', 'pulse')
  await expect(page.getByLabel('Application icon')).toHaveCount(0)
  const mode = page.getByRole('checkbox', { name: 'Colour-blind mode' })
  await mode.click()
  await expect(mode).toBeChecked()
  await page.reload()
  await expect(mode).toBeChecked()
  await expect(page.locator('html')).toHaveClass(/enhanced/)
  await mode.click()
  await expect(page.locator('html')).not.toHaveClass(/enhanced/)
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

  await expect(page.getByRole('button', { name: /^AI super-resolution/ }).locator('[data-room-state]')).toHaveText('Off')
  await page.getByRole('button', { name: /^AI super-resolution/ }).click()

  // Off: only the switch is offered, and nothing about the engine runs.
  const toggle = page.getByLabel('Enable AI super-resolution (experimental)')
  await expect(toggle).toBeVisible()
  await expect(page.locator('#sr-preset')).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Test with a small picture' })).toHaveCount(0)
  expect(detections).toBe(0)

  // Switching it on reveals the engine settings; testing waits until the switch is saved.
  await toggle.check()
  await expect(page.getByText('Save to turn AI super-resolution on, then check and test the engine here.')).toBeVisible()
  await page.locator('#sr-preset').selectOption('pro')
  await page.locator('#sr-noise').selectOption('3')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  const section = (saved as { superResolution?: Record<string, unknown> } | null)?.superResolution
  expect(section).toMatchObject({ enabled: true, preset: 'pro', noiseLevel: 3 })

  // Saved on, the room checks the machine's real, mocked readiness.
  await expect(page.getByText('Installed. Run the test to make sure it works.')).toBeVisible()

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

  await page.getByRole('button', { name: 'Test with a small picture' }).click()
  await expect(page.getByText('It works. A small picture was upscaled on auto.')).toBeVisible()

  // A rejected save surfaces the server's specific error instead of pretending it worked.
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, enabled)
    // The wire error shape is flat: { code, error } with a human fallback string.
    return json(route, { code: 'superResolution.modelUnavailable', error: 'The models-pro model set ships no model for scale 2x at noise level 1.' }, 400)
  })
  await page.locator('#sr-preset').selectOption('pro')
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
  await expect(device.locator('option')).toHaveText(['Automatic', 'Processor (very slow)', 'Graphics card 0', 'Graphics card 1', 'Graphics card 2', 'Graphics card 3', 'Graphics card 5'])
  await device.selectOption('gpu:1')
  await expect(device).toHaveValue('gpu:1')
  await expect(page.getByText('At 3×, a 1080p video becomes 3240p.')).toBeVisible()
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

  await expect(page.getByText('Not installed. The program was not found.')).toBeVisible()
  await page.getByRole('button', { name: 'Test with a small picture' }).click()
  await expect(page.getByText('It works. A small picture was upscaled on auto.')).toBeVisible()
  expect(probed).toBe(true)
})

test('clearing a number key by key brings back the number it had, not a part of it', async ({ page }) => {
  await mockSettings(page)
  let saved: Record<string, unknown> | null = null
  const thirtyDays = { ...settings, replacementQuarantineRetentionDays: 30 }
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, thirtyDays)
    saved = route.request().postDataJSON() as Record<string, unknown>
    return json(route, saved)
  })
  await page.goto('/#/settings/files')
  const days = page.getByRole('spinbutton', { name: 'Keep replaced originals' })
  const actions = page.locator('[data-settings-actions]')

  // 30, 3, empty. Originals older than 3 days would be deleted if 3 were kept.
  await days.press('End')
  await days.press('Backspace')
  await days.press('Backspace')
  await expect(days).toHaveValue('')
  await days.blur()
  await expect(days).toHaveValue('30')
  await expect(actions).toHaveCount(0)

  // The same for a number that is only possible on the way to an impossible one.
  await days.press('ControlOrMeta+a')
  await days.pressSequentially('2.5')
  await days.blur()
  await expect(days).toHaveValue('30')
  await expect(actions).toHaveCount(0)

  // Clearing it and typing another number still works, and is what gets saved.
  await days.press('End')
  await days.press('Backspace')
  await days.press('Backspace')
  await days.pressSequentially('45')
  await expect(days).toHaveValue('45')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  expect(saved).toMatchObject({ replacementQuarantineRetentionDays: 45 })

  // From then on, 45 is the number that comes back.
  await days.press('End')
  await days.press('Backspace')
  await days.press('Backspace')
  await days.blur()
  await expect(days).toHaveValue('45')
})

test('switching a number on again starts from the saved one, also after another page', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', route => json(route, { ...settings, replacementQuarantineRetentionDays: 90 }))
  await page.goto('/#/settings/files')
  await page.locator('#cleanup-retention').selectOption('off')
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  await page.getByRole('button', { name: /^Files & safety/ }).click()
  await page.locator('#cleanup-retention').selectOption('on')
  await expect(page.getByRole('spinbutton', { name: 'Keep replaced originals' })).toHaveValue('90')
  await expect(page.locator('[data-settings-actions]')).toHaveCount(0)
})

test('a number typed while a save is running never hides the number that counts', async ({ page }) => {
  await mockSettings(page)
  let finishSave = () => {}
  const held = new Promise<void>(resolve => { finishSave = resolve })
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, { ...settings, replacementQuarantineRetentionDays: 30 })
    await held
    return json(route, route.request().postDataJSON())
  })
  await page.goto('/#/settings/files')
  const days = page.getByRole('spinbutton', { name: 'Keep replaced originals' })
  await days.fill('45')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await days.press('ControlOrMeta+a')
  await days.pressSequentially('60')
  await expect(days).toHaveValue('60')
  finishSave()
  await expect(page.getByText('Settings saved')).toBeVisible()
  await expect(days).toBeFocused()
  await expect(days).toHaveValue('45')
})

test('a saved upscaling choice its model does not have is shown and can be put right', async ({ page }) => {
  await mockSettings(page)
  let saved: Record<string, unknown> | null = null
  const restored = { ...settings, superResolution: { ...settings.superResolution, enabled: true, preset: 'nose', scale: 4, noiseLevel: 1 } }
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, restored)
    saved = route.request().postDataJSON() as Record<string, unknown>
    return json(route, saved)
  })
  await page.goto('/#/settings/super-resolution')
  const size = page.locator('#sr-scale')
  const warning = page.locator('[data-upscale-impossible]')
  await expect(size).toBeEnabled()
  await expect(size.locator('option:checked')).toHaveText('4× (720p → 2880p): not in this model')
  await expect(page.locator('#sr-noise option:checked')).toHaveText('Light: not in this model')
  for (const box of [size, page.locator('#sr-noise')]) await expect(box).toHaveAccessibleDescription(/^The chosen model does not have this size/)
  await expect(warning).toHaveText('The chosen model does not have this size with this noise removal. No setting can be saved until you choose another.')
  await expect(page.locator('[data-settings-actions]')).toHaveCount(0)

  await size.selectOption('2')
  await expect(warning).toHaveCount(0)
  await expect(size.locator('option')).toHaveText(['2× (720p → 1440p)'])
  await expect(size).toBeDisabled()
  await expect(page.locator('#sr-noise option:checked')).toHaveText('None')
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  expect(saved).toMatchObject({ superResolution: { preset: 'nose', scale: 2, noiseLevel: 0 } })
})

test('a saved upscaling choice its model does not have is also shown while upscaling is off', async ({ page }) => {
  // Backups never switch the engine on, so this is how a restored one arrives.
  await mockSettings(page)
  let saved: Record<string, unknown> | null = null
  const restored = { ...settings, superResolution: { ...settings.superResolution, enabled: false, preset: 'nose', scale: 4, noiseLevel: 1 } }
  await page.route('**/api/settings', async route => {
    if (route.request().method() !== 'PUT') return json(route, restored)
    saved = route.request().postDataJSON() as Record<string, unknown>
    return json(route, saved)
  })
  await page.goto('/#/settings')
  const room = page.getByRole('button', { name: /^AI super-resolution/ })
  await expect(room.locator('[data-room-state]')).toContainText('No setting can be saved until you choose another.')

  await room.click()
  const size = page.locator('#sr-scale')
  const warning = page.locator('[data-upscale-impossible]')
  await expect(warning).toBeVisible()
  await expect(size).toHaveAccessibleDescription(/No setting can be saved until you choose another\./)
  await expect(page.locator('#sr-device')).toHaveCount(0)

  // The boxes stay until it is saved, so the choice can still be seen and changed.
  await size.selectOption('2')
  await expect(warning).toHaveCount(0)
  await expect(size).toBeVisible()
  await page.getByRole('button', { name: 'Save settings' }).click()
  await expect(page.getByText('Settings saved')).toBeVisible()
  expect(saved).toMatchObject({ superResolution: { enabled: false, preset: 'nose', scale: 2, noiseLevel: 0 } })
  await expect(size).toHaveCount(0)
})

test('only sizes and noise levels the chosen upscaling model has are offered', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  await page.goto('/#/settings/super-resolution')
  const model = page.locator('#sr-preset'), size = page.locator('#sr-scale'), noise = page.locator('#sr-noise')
  await expect(size.locator('option')).toHaveText(['2× (720p → 1440p)', '3× (720p → 2160p)', '4× (720p → 2880p)'])
  await expect(noise.locator('option')).toHaveText(['Careful: changes least', 'None', 'Light', 'Medium', 'Strong'])
  await expect(noise).toHaveValue('1')

  // At 4× this model has no light or medium, so the nearest level it has is taken.
  await size.selectOption('4')
  await expect(noise.locator('option')).toHaveText(['Careful: changes least', 'None', 'Strong'])
  await expect(noise).toHaveValue('0')

  // Putting back a level that only exists at the saved size puts the size back with it.
  await page.locator('[data-setting-row="Noise removal"]').getByRole('button', { name: 'put back' }).click()
  await expect(noise).toHaveValue('1')
  await expect(size).toHaveValue('2')
  await expect(page.locator('[data-settings-actions]')).toHaveCount(0)

  await model.selectOption('nose')
  await expect(size).toBeDisabled()
  await expect(noise).toBeDisabled()
  await expect(noise).toHaveValue('0')
  await expect(page.locator('[data-setting-row="How much larger"] [data-setting-reason]')).toHaveText('This model has no other choice here.')
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
  await expect(page.getByRole('button', { name: /^AI super-resolution/ }).locator('[data-room-state]')).toHaveText('NoSE (2× only) · 2× · noise removal: None')
})

test('choosing the CPU warns that Real-ESRGAN cannot use it', async ({ page }) => {
  await mockSettings(page)
  const enabled = { ...settings, superResolution: { ...settings.superResolution, enabled: true } }
  await page.route('**/api/settings', route => json(route, enabled))
  await page.goto('/#/settings/super-resolution')

  await page.locator('#sr-device').selectOption('cpu')

  await expect(page.getByText('Real-ESRGAN can’t use the processor')).toBeVisible()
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

  await expect(page.getByText('Not installed. The program was not found.')).toBeVisible()
  await expect(page.getByText('Installed. Run the test to make sure it works.')).toHaveCount(0)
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

  await page.getByRole('button', { name: 'Test with a small picture' }).click()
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
  await page.getByRole('button', { name: 'Test with a small picture' }).click()
  await expect(page.locator('.tone-ok')).toContainText('NVIDIA GeForce GTX 1050')
})

test('typing the saved free-disk headroom back clears the dirty state, and saved notices do not stay sticky across rooms', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', async (route) => {
    if (route.request().method() === 'PUT') return json(route, route.request().postDataJSON())
    return json(route, settings)
  })
  await page.goto('/#/settings/files')

  const freeDisk = page.locator('#free-disk-number')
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

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Settings' }).click()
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

test('logging settings save only what changed, and the server log opens from them', async ({ page }) => {
  await mockSettings(page)
  let current = structuredClone(loggingSettings)
  let sent: Record<string, unknown> | null = null
  await page.route('**/api/settings/logging', route => {
    if (route.request().method() === 'PUT') {
      sent = route.request().postDataJSON()
      current = { ...current, level: { ...current.level, value: 'Verbose', source: 'Saved' }, keepDays: { ...current.keepDays, value: 45, source: 'Saved' } }
    }
    return json(route, current)
  })
  await page.route('**/api/logs/server/entries**', route => json(route, {
    state: 'Available', start: 's@0', end: 's@9', hasEarlier: false, restarted: false, problems: 0, attempts: 0, earlierText: null,
    entries: [{ time: '2026-09-17T10:00:00Z', attempt: 0, source: 'LibraryScanWorker', level: 'Info', kind: 'Step', code: 'server.Information', text: 'Scan finished', values: null }],
  }))
  await page.goto('/#/settings/system')
  const panel = page.locator('#logging')
  await expect(panel.getByRole('button', { name: 'Save changes' })).toHaveCount(0)
  await panel.getByRole('button', { name: 'Verbose' }).click()
  await panel.getByLabel('Keep logs for').selectOption('custom')
  await panel.getByLabel('Number of days').fill('45')
  await panel.getByRole('button', { name: 'Save changes' }).click()
  await expect(panel.getByRole('status')).toContainText('Logging settings saved')
  expect(sent).toEqual({ level: 'Verbose', keepDays: 45 })

  await panel.getByRole('button', { name: /^Open log/ }).click()
  await expect(page.locator('[data-log-dialog]')).toContainText('Scan finished')
  await expect(page.locator('[data-log-dialog]').getByLabel('Hide file names')).toHaveCount(0)
})

test('logging settings held by a variable are locked and say where to change them', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings/logging', route => json(route, {
    ...loggingSettings,
    level: { ...loggingSettings.level, value: 'Verbose', source: 'Environment' },
    folder: { ...loggingSettings.folder, value: '/mnt/logs', source: 'Environment' },
    keepDays: { ...loggingSettings.keepDays, variableInvalid: true },
    storage: { ...loggingSettings.storage, usingFallback: true },
  }))
  await page.goto('/#/settings/system')
  const panel = page.locator('#logging')
  await expect(panel.getByLabel('Log folder')).toBeDisabled()
  await expect(panel.getByRole('button', { name: 'Normal' })).toBeDisabled()
  await expect(panel).toContainText('Set by OPTIMISARR_LOG_DIR. Change it there and restart.')
  await expect(panel).toContainText('OPTIMISARR_LOG_KEEP_DAYS is set to something that cannot be used')
  await expect(panel.getByLabel('Keep logs for')).toBeEnabled()
  await expect(panel).toContainText('The folder /mnt/logs cannot be written to')
})

test('remote workers switched off by a variable stay visible and say so', async ({ page }) => {
  await mockSettings(page)
  await page.route('**/api/settings', route => json(route, { ...settings, remoteWorkersAvailable: false }))
  await page.goto('/#/settings/files')
  const row = page.locator('[data-setting-row="Remote workers"]')
  await expect(row).toContainText('Set by OPTIMISARR_EXPERIMENTAL_REMOTE_WORKERS')
  await expect(row.getByRole('checkbox')).toBeDisabled()
})

for (const reducedMotion of ['reduce', 'no-preference'] as const) {
  test(`colour schemes update the rail and tab, persist and follow brightness with motion ${reducedMotion}`, async ({ page }) => {
    await mockSettings(page)
    await page.emulateMedia({ colorScheme: 'light', reducedMotion })
    await page.goto('/#/settings/system')
    const root = page.locator('html')
    const picker = page.getByRole('group', { name: 'Colour scheme' })
    const icon = page.locator('link[rel~="icon"]').first()
    const canvas = page.locator('aside canvas').first()
    const dominantChannel = () => canvas.evaluate((element: HTMLCanvasElement) => {
      const data = element.getContext('2d')!.getImageData(0, 0, element.width, element.height).data
      const sums = [0, 0, 0]
      for (let i = 0; i < data.length; i += 4) {
        for (let channel = 0; channel < 3; channel++) sums[channel] += data[i + channel] * data[i + 3]
      }
      return sums.indexOf(Math.max(...sums))
    })
    const accent = () => root.evaluate(el => getComputedStyle(el).getPropertyValue('--accent'))
    await expect(picker.getByRole('radio', { name: 'Pulse' })).toBeChecked()
    const pulse = await accent()
    await picker.getByRole('radio', { name: 'Green' }).check()
    await expect.poll(dominantChannel).toBe(1)
    await expect(icon).toHaveAttribute('href', '/brand/pulse/green/favicon-light-steady.png')
    const green = await accent()
    expect(green).not.toBe(pulse)
    await page.keyboard.press('ArrowRight')
    await expect(picker.getByRole('radio', { name: 'Blue' })).toBeChecked()
    await expect.poll(dominantChannel).toBe(2)
    expect([green, pulse]).not.toContain(await accent())
    await page.getByRole('checkbox', { name: 'Colour-blind mode' }).check()
    await page.reload()
    await expect(picker.getByRole('radio', { name: 'Blue' })).toBeChecked()
    await expect(root).toHaveClass(/enhanced/)
    await page.emulateMedia({ colorScheme: 'dark', reducedMotion })
    await expect(icon).toHaveAttribute('href', '/brand/pulse/blue/favicon-dark-steady.png')
    await expect.poll(dominantChannel).toBe(2)
    await picker.getByRole('radio', { name: 'Pulse' }).check()
    await expect(icon).toHaveAttribute('href', '/brand/pulse/favicon-dark-steady.png')
    await expect.poll(dominantChannel).toBe(0)
  })
}
