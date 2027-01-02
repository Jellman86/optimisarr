import { expect, test, type Page, type Route } from '@playwright/test'

function json(route: Route, body: unknown) {
  return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
}

// Shaped after a live server rather than invented, so the fixtures exercise real proportions:
// a large lifetime tally, a small queue, and a failure count far larger than either.
const STATS = {
  bytesSaved: 1_803_156_582_298,
  originalBytes: 2_489_056_686_785,
  optimisedBytes: 685_900_104_487,
  filesOptimised: 1_885,
  averageSavingPercent: 72.44,
  inQuarantine: 64,
  quarantineReclaimableBytes: 71_454_607_697,
  queued: 14,
  running: 24,
  readyToReplace: 0,
  failed: 144,
  libraries: 4,
  enabledLibraries: 4,
  discoveredFiles: 7_014,
}

const QUEUE_CLEAR = {
  canStart: true,
  blockedReason: null,
  manuallyPaused: false,
  manualPauseMode: 'inactive',
  runningEncodesSuspended: false,
  suspendedEncodeCount: 0,
  pauseFailedEncodeCount: 0,
  runningJobs: 0,
  hardwareAccelerated: false,
  freeDiskBytes: 3_171_405_266_944,
  workRoot: '/work',
  waitingReason: null,
  maxConcurrentJobs: 1,
}

function liveJob(overrides: Record<string, unknown> = {}) {
  return {
    id: 5845,
    mediaFileId: 5845,
    libraryId: 1,
    relativePath: 'TV/Harborlight/S02/Harborlight.S02E07.mkv',
    status: 'Transcoding',
    priority: 0,
    progress: 0.68,
    errorMessage: null,
    enqueueReason: null,
    failureCategory: null,
    ffmpegArguments: null,
    videoEncoder: 'hevc_qsv',
    requestedVideoQuality: 24,
    effectiveVideoQuality: 24,
    videoQualityMode: 'AdaptiveVmaf',
    qualityRetryCount: 0,
    outputSizeBytes: null,
    verificationPassed: null,
    verificationReportJson: null,
    verifiedAt: null,
    enqueuedAt: '2026-09-15T11:00:00Z',
    startedAt: '2026-09-15T11:40:00Z',
    finishedAt: null,
    clearable: false,
    workerName: null,
    remoteStage: null,
    waitingForWorker: false,
    ...overrides,
  }
}

type Fixture = {
  queue?: Record<string, unknown>
  jobs?: unknown[]
  workers?: unknown[]
  workersAvailable?: boolean
  failures?: unknown[]
  stats?: Record<string, unknown>
  results?: unknown[]
  daily?: unknown[]
}

async function mockDashboard(page: Page, fixture: Fixture = {}) {
  const workersAvailable = fixture.workersAvailable ?? false
  const seen: string[] = []
  await page.route('**/api/**', async (route: Route) => {
    const url = new URL(route.request().url())
    seen.push(url.pathname + url.search)
    const path = url.pathname
    if (path === '/api/auth/status') return json(route, { required: false })
    if (path === '/api/setup') {
      return json(route, { version: 1, completedStep: 5, currentStep: 5, stepCount: 5, completed: true })
    }
    if (path === '/api/health') return json(route, { status: 'healthy' })
    if (path === '/api/system/tools') {
      return json(route, { tools: [{ name: 'ffmpeg', required: true, available: true, version: '7.1' }] })
    }
    if (path === '/api/stats') return json(route, { ...STATS, ...fixture.stats })
    if (path === '/api/queue/status') return json(route, { ...QUEUE_CLEAR, ...fixture.queue })
    if (path === '/api/jobs') return json(route, fixture.jobs ?? [])
    if (path === '/api/jobs/failures') return json(route, fixture.failures ?? [])
    if (path === '/api/settings') {
      return json(route, { remoteWorkersAvailable: workersAvailable, remoteWorkersEnabled: workersAvailable })
    }
    if (path === '/api/workers') return json(route, fixture.workers ?? [])
    if (path === '/api/results') return json(route, fixture.results ?? [])
    if (path === '/api/results/daily') return json(route, fixture.daily ?? [])
    if (path === '/api/queue/pause' && route.request().method() === 'POST') {
      return json(route, { ...QUEUE_CLEAR, ...fixture.queue, manuallyPaused: true, manualPauseMode: 'suspended', canStart: false, blockedReason: 'Paused manually.' })
    }
    return route.fulfill({ status: 404, contentType: 'application/json', body: '{}' })
  })
  return seen
}

test('the status bar names the state, and the job list says what is being worked on', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })

  await page.goto('/#/')

  // Scoped to main so the test checks the Dashboard's own in-flight list directly.
  const main = page.locator('main')
  await expect(page.locator('.status-strip-label')).toHaveText('Encoding')
  await expect(main.getByText('Harborlight S02E07', { exact: true })).toBeVisible()
  await expect(main.getByText('hevc_qsv')).toBeVisible()
  await expect(main.getByText('68%', { exact: true })).toBeVisible()
  // The enum name is read out in words rather than printed as PascalCase.
  await expect(main.getByText('Adaptive VMAF')).toBeVisible()
})

test('the sidebar shows what is encoding on pages without a live job list', async ({ page }) => {
  // The mark already moves while work runs; the card beneath the navigation says what the work
  // is, so a reader on Settings or Libraries does not have to go to the Queue to find out.
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })

  await page.goto('/#/settings')

  const card = page.locator('aside').getByRole('link', { name: /Now encoding/ })
  await expect(card).toBeVisible()
  await expect(card).toContainText('Harborlight.S02E07')
  await expect(card).toContainText('hevc_qsv')
  await expect(card).toContainText('68%')
  await expect(card.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '68')
})

test('an idle server carries no encoding card', async ({ page }) => {
  await mockDashboard(page)

  await page.goto('/#/')

  await expect(page.locator('aside').getByText('Now encoding')).toBeHidden()
})

test('the sidebar does not call an unfinished encode complete', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob({ progress: 0.9999 })] })
  await page.goto('/#/settings')
  const card = page.locator('aside').getByRole('link', { name: /Now encoding/ })
  await expect(card.getByRole('progressbar')).toHaveAttribute('aria-valuenow', '99')
  await expect(card).toContainText('99%')
})

test('a candidate a worker has returned is shown being checked here, not encoding on the worker', async ({ page }) => {
  // Regression: the sidebar said "Now encoding · Scott's MacBook Air" while the Mac reported itself
  // idle. The job keeps the worker's name after delivery; the work is this server's now.
  await mockDashboard(page, {
    jobs: [liveJob({ status: 'AwaitingVerification', workerName: "Scott's MacBook Air", videoEncoder: 'hevc_videotoolbox', progress: 0 })],
  })
  await page.goto('/#/settings')

  const card = page.locator('aside').getByRole('link', { name: /Waiting to verify/ })
  await expect(card).toContainText("On this server, from Scott's MacBook Air")
  await expect(page.locator('aside').getByText('Now encoding')).toBeHidden()
})

test('an encode on a worker is placed on that worker', async ({ page }) => {
  await mockDashboard(page, {
    jobs: [liveJob({ status: 'Leased', remoteStage: 'Encoding', workerName: 'PICARD', videoEncoder: 'hevc_nvenc' })],
  })
  await page.goto('/#/settings')

  const card = page.locator('aside').getByRole('link', { name: /Now encoding/ })
  await expect(card).toContainText('On PICARD')
})

test('the dashboard asks only for jobs still being worked on', async ({ page }) => {
  // Regression: the unfiltered list is the entire job history — 1,773 rows on the server this
  // was checked against — and the dashboard re-reads it every fifteen seconds.
  const seen = await mockDashboard(page, { jobs: [] })

  await page.goto('/#/')
  await expect(page.getByText('Holding', { exact: true }).or(page.getByText('Nothing running', { exact: true }))).toBeVisible()

  expect(seen.some((request) => request === '/api/jobs?live=true')).toBe(true)
  expect(seen.some((request) => request === '/api/jobs')).toBe(false)
})

test('a queue held by playback says so instead of showing an empty page', async ({ page }) => {
  // The defect this dashboard exists to fix: "0 running, 14 queued" used to render identically
  // whether the queue was held, paused, waiting on a window, or wedged. The wording is the
  // server's own, taken from a live instance.
  await mockDashboard(page, {
    queue: { canStart: false, blockedReason: 'Paused while Riker Plex is active (1 stream).' },
  })

  await page.goto('/#/')

  await expect(page.getByText('Holding', { exact: true })).toBeVisible()
  await expect(page.getByText('Paused while Riker Plex is active (1 stream).').first()).toBeVisible()
})

test('a queue held by playback names what is playing and who is watching', async ({ page }) => {
  const hold = { watcher: 'Riker Plex', year: null, artist: null, paused: false }
  await mockDashboard(page, {
    queue: {
      canStart: false, blockedReason: 'Paused while Riker Plex is active (2 streams).',
      playbackHolds: [
        { ...hold, kind: 'Episode', title: 'Pilot', series: 'Example Show', season: 2, episode: 5, user: 'alex', device: 'Living Room TV' },
        { ...hold, kind: 'Movie', title: 'Example Film', series: null, season: null, episode: null, year: 1999, user: null, device: null, paused: true },
      ],
    },
  })

  await page.goto('/#/')

  // The strip has one line: the first playback and who, then how many more; every playback is in its tooltip.
  const reason = page.locator('.status-strip-reason')
  await expect(reason).toHaveText('Playback (2): Example Show · S2E5 · Pilot · alex +1 more')
  await expect(reason).toHaveAttribute('href', '#/queue')
  await reason.focus()
  await expect(reason).toBeFocused()
  await page.keyboard.press('Enter')
  await expect(page).toHaveURL(/#\/queue$/)
  await expect(reason).toHaveAttribute('title', 'Riker Plex · Example Show · S2E5 · Pilot · alex on Living Room TV\nRiker Plex · Example Film (1999) (paused)')
})

test('the status strip reads as one tidy block: state over its reason, beside the artwork, without shouting', async ({ page }) => {
  await mockDashboard(page, {
    queue: {
      canStart: false, blockedReason: 'Paused while Riker Plex is active (1 stream).',
      playbackHolds: [{ watcher: 'Riker Plex', year: null, artist: null, paused: false, kind: 'Episode', title: 'Pilot',
        series: 'Example Show', season: 2, episode: 5, user: 'alex', device: 'Living Room TV', artworkUrl: '/api/artwork/1' }],
    },
  })
  await page.goto('/#/')
  const strip = page.locator('.status-strip')
  const state = strip.getByText('Holding', { exact: true })
  const reason = strip.locator('.status-strip-reason')
  await expect(state).toBeVisible()
  // The reason sits directly under the state, both beside the artwork, so the strip has one visual block.
  const [stateBox, reasonBox] = [await state.boundingBox(), await reason.boundingBox()]
  expect(reasonBox!.y).toBeGreaterThan(stateBox!.y + stateBox!.height - 1)
  expect(Math.abs(reasonBox!.x - stateBox!.x)).toBeLessThan(2)
  // A playback link reads as text until hovered or focused.
  await expect(reason).toHaveCSS('text-decoration-line', 'none')
  await reason.hover()
  await expect(reason).toHaveCSS('text-decoration-line', 'underline')
  // The figures share the block's vertical centre.
  const block = await strip.locator('.status-strip-state').boundingBox()
  const fact = await strip.locator('.status-strip-fact').first().boundingBox()
  expect(Math.abs((block!.y + block!.height / 2) - (fact!.y + fact!.height / 2))).toBeLessThan(3)
})

test('a shut optimise window is reported as waiting, in the server’s own words', async ({ page }) => {
  const waiting = '1418 job(s) waiting for the TV optimise window (00:00–05:00)'
  await mockDashboard(page, { queue: { waitingReason: waiting } })

  await page.goto('/#/')

  await expect(page.getByText('Waiting', { exact: true })).toBeVisible()
  await expect(page.getByText(waiting).first()).toBeVisible()
})

test('a queue that should be running but is not is called out rather than drawn as idle', async ({ page }) => {
  await mockDashboard(page, { queue: { canStart: false } })

  await page.goto('/#/')

  await expect(page.getByText('Nothing running', { exact: true })).toBeVisible()
})

test('a worker encoding while this server is held reads as work on workers, not a stall', async ({ page }) => {
  // Regression: a sidecar was encoding while playback held the server, and the bar said the
  // queue was not starting. The hold is still shown, as this server's reason.
  await mockDashboard(page, {
    queue: {
      canStart: false,
      blockedReason: 'Paused while Riker Plex is active (1 stream).',
      workloadLanes: [
        { lane: 'Video', active: 0, capacity: 1, waiting: 0, reason: null },
        { lane: 'Workers', active: 1, capacity: 2, waiting: 0, reason: null },
      ],
    },
  })

  await page.goto('/#/')

  const strip = page.getByRole('region', { name: 'State' })
  await expect(strip.locator('.status-strip-label')).toHaveText('Encoding on workers')
  await expect(strip.getByText('This server: Paused while Riker Plex is active (1 stream).')).toBeVisible()
  await expect(strip.getByText('1 / 2', { exact: true })).toBeVisible()
})

test('an empty queue reads as idle, not as a problem', async ({ page }) => {
  await mockDashboard(page, {
    stats: { queued: 0, running: 0, readyToReplace: 0, inQuarantine: 0, failed: 0 },
  })

  await page.goto('/#/')

  // An idle worker says so too, as soon as the worker list has loaded.
  await expect(page.locator('[data-fleet-doing]').first()).toHaveText('Idle')
  await expect(page.getByRole('region', { name: 'State' }).getByText('Idle', { exact: true })).toBeVisible()
  await expect(page.getByText('Nothing is waiting on a decision from you.')).toBeVisible()
})

test('failures are named by cause rather than counted', async ({ page }) => {
  await mockDashboard(page, {
    failures: [
      { category: 'SizeSaving', description: 'The attempt failed the configured size rule.', count: 7, samples: [] },
      { category: 'Verification', description: 'A verification gate rejected the output.', count: 3, samples: [] },
      { category: 'SourceUnreadable', description: 'Source unreadable', count: 1, samples: [] },
    ],
  })

  await page.goto('/#/')

  // Known categories use the app's short wording; one the app does not know keeps the server's.
  await expect(page.getByText('7 not small enough · 3 failed a check · 1 Source unreadable')).toBeVisible()
  await page.getByRole('button', { name: 'Inspect' }).click()
  await expect(page).toHaveURL(/#\/queue\/failures$/)
})

test('the fleet lists this server alone when remote workers are switched off', async ({ page }) => {
  await mockDashboard(page, { workersAvailable: false })

  await page.goto('/#/')

  await expect(page.locator('[data-fleet-machine]').getByText('This server', { exact: true })).toBeVisible()
  await expect(page.getByText('No workers paired.')).toBeHidden()
  await expect(page.getByRole('region', { name: 'Fleet' }).locator('.load-meter')).toHaveCount(0)
})

test('a paired worker appears beside this server, with what it is doing, and its last problem behind the Issues button', async ({ page }) => {
  await mockDashboard(page, {
    workersAvailable: true,
    workers: [
      {
        id: 1,
        name: "Scott's MacBook Air",
        operatingSystem: 'macOS',
        architecture: 'arm64',
        protocolVersion: 1,
        sidecarVersion: '0.1.4',
        cpuBusyFraction: 0.41,
        gpuBusyFraction: null,
        loadReportedAt: '2026-09-15T11:59:00Z',
        videoEncoders: ['hevc_videotoolbox'],
        audioEncoders: ['aac'],
        hardwareDecoders: ['videotoolbox'],
        vmaf: { available: true, cuda: false },
        freeScratchBytes: 96_000_000_000,
        maxConcurrency: 2,
        pairedAt: '2026-09-13T09:00:00Z',
        lastSeenAt: '2026-09-15T11:59:00Z',
        revokedAt: null,
        online: true,
        drainRequestedAt: null,
        heldLeases: 1,
        activeJobs: [{ jobId: 4, relativePath: 'Film (2009)/Film (2009).mkv', stage: 'Encoding', progress: 0.424 }],
        lastProblem: 'worker does not advertise libopus',
        lastProblemAt: '2026-09-15T10:00:00Z',
      },
    ],
  })

  await page.goto('/#/')

  await expect(page.getByText("Scott's MacBook Air")).toBeVisible()
  const fleet = page.getByRole('region', { name: 'Fleet' })
  // The row says what the machine is doing; what went wrong waits behind one button.
  await expect(fleet).not.toContainText('worker does not advertise libopus')
  const load = page.getByRole('listitem').filter({ hasText: "Scott's MacBook Air" })
  await expect(load.getByRole('img', { name: 'macOS' })).toBeVisible()
  await expect(load.locator('[data-fleet-doing]')).toHaveText('Now encoding 42% · Film (2009)')
  // This server counts itself in the tally above the list.
  await expect(fleet.getByText('2 of 2 online')).toBeVisible()
  // A machine that reports no accelerator is drawn as reporting nothing, never as idle.
  await expect(load.locator('.load-meter > span')).toHaveCount(1)
  await expect(load.locator('.load-meter > span')).toHaveAttribute('style', /41%/)

  await fleet.getByRole('button', { name: '1 issue' }).click()
  const issues = page.getByRole('dialog', { name: 'Fleet issues' })
  await expect(issues.getByRole('listitem')).toHaveCount(1)
  await expect(issues).toContainText("Scott's MacBook Air")
  await expect(issues).toContainText('worker does not advertise libopus')
  await expect(issues.getByRole('link', { name: 'Open worker settings' })).toHaveAttribute('href', '#/settings/workers')
  await page.keyboard.press('Escape')
  await expect(issues).toHaveCount(0)
  await expect(fleet.getByRole('button', { name: '1 issue' })).toBeFocused()
})

test('resetting the lifetime total asks first, and the bindable confirm reaches the rail', async ({ page }) => {
  // Guards the two-way binding onto TelemetryRail: a bind: onto an absent prop throws at
  // runtime and blanks the page while `npm run check` stays clean.
  await mockDashboard(page)

  await page.goto('/#/')

  await page.getByRole('button', { name: 'Reset the lifetime space-saved total' }).click()
  await expect(page.getByRole('button', { name: 'Reset', exact: true })).toBeVisible()
  await page.getByRole('button', { name: 'Cancel' }).click()
  await expect(page.getByRole('button', { name: 'Reset the lifetime space-saved total' })).toBeVisible()
})

test('only the entries that need a decision carry a figure', async ({ page }) => {
  // A count on every row is seven numbers competing and five that never change. The queue and
  // quarantine can ask something of you; the rest are just places to go.
  await mockDashboard(page)

  await page.goto('/#/')

  const sidebar = page.locator('aside')
  await expect(sidebar.getByText('64', { exact: true })).toBeVisible()
  await expect(sidebar.getByText('14', { exact: true })).toBeVisible()
  // The inventory count is deliberately absent.
  await expect(sidebar.getByText('7,014')).toBeHidden()
})

test('a figure that is zero is absent rather than shown as nothing to do', async ({ page }) => {
  await mockDashboard(page, { stats: { queued: 0, inQuarantine: 0 } })

  await page.goto('/#/')

  const sidebar = page.locator('aside')
  await expect(sidebar.getByRole('button', { name: /Queue/ })).toBeVisible()
  await expect(sidebar.getByText('0', { exact: true })).toBeHidden()
})

test('a long in-flight list is capped and says what it is hiding', async ({ page }) => {
  // Real servers carry a dozen or more outstanding jobs; an uncapped list pushes the rest of
  // the page off the screen.
  const many = Array.from({ length: 13 }, (_, index) =>
    liveJob({ id: 6000 + index, relativePath: `TV/Show/S01/Episode.${index}.mkv` }),
  )
  await mockDashboard(page, { queue: { runningJobs: 13 }, jobs: many })

  await page.goto('/#/')

  // Rows read as titles: the extension and scene dots are dropped, the full path stays in the tooltip.
  await expect(page.getByText('Episode 0', { exact: true })).toBeVisible()
  await expect(page.getByText('Episode 5', { exact: true })).toBeVisible()
  await expect(page.getByText('Episode 6', { exact: true })).toBeHidden()
  await expect(page.getByRole('button', { name: '7 more in flight →' })).toBeVisible()
})

test('the application mark keeps transparency and reports the server state', async ({ page }) => {
  // Pulse moves while work runs, without an opaque square in the rail.
  await mockDashboard(page, { queue: { runningJobs: 2 }, jobs: [liveJob()] })

  await page.goto('/#/')

  const mark = page.locator('aside canvas').first()
  await expect(mark).toBeVisible()
  // Decorative: every placement sits beside the word "Optimisarr", so the mark must not repeat it.
  await expect(mark).toHaveAttribute('aria-hidden', 'true')

  await expect(mark).toHaveAttribute('data-light-state', 'excited')
  // Something is actually rasterised onto it, and it keeps its alpha channel.
  const painted = await mark.evaluate((el: HTMLCanvasElement) => {
    const d = el.getContext('2d')!.getImageData(0, 0, el.width, el.height).data
    let lit = 0
    let clear = 0
    for (let i = 0; i < d.length; i += 4) (d[i + 3] > 0 ? lit++ : clear++)
    const border = []
    for (let i = 0; i < el.width; i++) {
      border.push(d[i * 4 + 3], d[((el.height - 1) * el.width + i) * 4 + 3])
      border.push(d[(i * el.width) * 4 + 3], d[(i * el.width + el.width - 1) * 4 + 3])
    }
    return { lit, clear, border, area: el.width * el.height }
  })
  expect(painted.lit).toBeGreaterThan(50)
  expect(painted.border.every(alpha => alpha === 0)).toBe(true)
  expect(painted.clear).toBeGreaterThan(painted.area * 0.3)
})

test('the collapsed rail keeps a name on the brand button', async ({ page }) => {
  // The wordmark is hidden on the icon rail, and the mark itself is decorative, so the button
  // is the only thing left that can carry the name.
  await mockDashboard(page)

  await page.goto('/#/')

  await expect(page.locator('aside').getByRole('button', { name: 'Dashboard', exact: true }).first()).toBeVisible()
})

test('the favicon reports Pulse activity with an excited still', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })

  await page.goto('/#/')

  const href = page.locator('link[rel~="icon"]').first()
  await expect(href).toHaveAttribute('href', /\/brand\/pulse\/favicon-(dark|light)-excited\.png$/, { timeout: 10_000 })
})

test('encoding uses the track spectrum or static stripes, and keeps its percentage in forced colours', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
  await page.goto('/#/')
  const fill = page.locator('main .progress-fill-encoding').first()
  await expect(fill).toBeVisible()
  await expect(fill).toHaveCSS('background-image', /^linear-gradient/)
  await expect(fill.locator('..')).toHaveAttribute('aria-valuenow', '68')
  await page.evaluate(() => localStorage.setItem('optimisarr.contrast', 'on'))
  await page.reload()
  await expect(fill).toHaveCSS('background-image', /^repeating-linear-gradient/)
  const live = page.locator('.live-marker').first()
  await expect(live).toHaveCSS('border-radius', '2px')
  await expect(live).toHaveCSS('rotate', '45deg')
  await expect(live).toHaveCSS('animation-name', 'none')
  await page.emulateMedia({ forcedColors: 'active' })
  await expect(fill).toHaveCSS('background-image', 'none')
  await expect(fill.locator('..')).toHaveAttribute('aria-valuenow', '68')
  // The sidebar card only appears on pages without an in-flight list.
  await page.emulateMedia({ forcedColors: 'none' })
  await page.goto('/#/settings')
  await expect(page.locator('aside .progress-fill-encoding')).toHaveCSS('background-image', /^repeating-linear-gradient/)
})

test('remote work animates Pulse and reduced motion holds an active still', async ({ page }) => {
  await mockDashboard(page, { jobs: [liveJob({ status: 'Leased', workerName: 'Mac mini' })] })
  await page.goto('/#/')
  const mark = page.locator('aside canvas').first()
  await expect(mark).toHaveAttribute('data-light-state', 'excited')
  await expect(mark).toHaveAttribute('data-light-motion', 'playing')
  const before = await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())
  await expect.poll(() => mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())).not.toBe(before)
  await page.emulateMedia({ reducedMotion: 'reduce' })
  // The animation stops at once, but the still replaces its last frame only once it has loaded.
  await expect(mark).toHaveAttribute('data-brand-mode', 'rest')
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
  const held = await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())
  await page.waitForTimeout(400)
  expect(await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())).toBe(held)
})

async function mockJobsHub(page: Page) {
  let notify = () => {}
  let push: (message: string) => void = () => {}
  let handshake = () => {}
  const ready = new Promise<void>(resolve => { handshake = resolve })
  await page.route('**/hubs/jobs/negotiate?*', route => json(route, {
    negotiateVersion: 1, connectionId: 'brand-test', connectionToken: 'brand-test',
    availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text'] }],
  }))
  await page.routeWebSocket('**/hubs/jobs?*', socket => {
    socket.onMessage(message => {
      if (!String(message).includes('"protocol"')) return
      socket.send('{}\u001e')
      handshake()
    })
    push = message => socket.send(message)
    notify = () => socket.send(JSON.stringify({ type: 1, target: 'jobsChanged', arguments: [] }) + '\u001e')
  })
  // Events sent before the handshake completes are dropped, so a test can wait for `ready`.
  const progress = (update: Record<string, unknown>) =>
    push(JSON.stringify({ type: 1, target: 'jobProgress', arguments: [update] }) + '\u001e')
  return Object.assign(() => notify(), { ready, progress })
}

test('a job event refreshes the dashboard list before its next poll', async ({ page }) => {
  const fixture: Fixture = { queue: { runningJobs: 1 }, jobs: [liveJob()] }
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.goto('/#/')
  const list = page.locator('main').getByRole('region', { name: 'In flight' })
  await expect(list.getByText('Harborlight S02E07', { exact: true })).toBeVisible()
  await expect(page.locator('aside canvas').first()).toHaveAttribute('data-light-state', 'excited')

  fixture.jobs = [liveJob({ id: 5846, mediaFileId: 5846, relativePath: 'New feature.mkv' })]
  await notify.ready
  notify()
  await expect(list.getByText('New feature', { exact: true })).toBeVisible()
  await expect(list.getByText('Harborlight S02E07', { exact: true })).toHaveCount(0)
})

test('a burst of job events folds into one follow-up dashboard refresh', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
  const held: Route[] = []
  await page.route('**/api/results/daily*', route => { held.push(route) })
  const notify = await mockJobsHub(page)
  await page.goto('/#/')
  await expect.poll(() => held.length).toBe(1)
  await notify.ready

  for (let event = 0; event < 4; event++) notify()
  await page.waitForTimeout(300)
  expect(held.length).toBe(1)

  await json(held[0], [])
  await expect.poll(() => held.length).toBe(2)
  await json(held[1], [])
  await page.waitForTimeout(300)
  expect(held.length).toBe(2)
})

test('job events change Pulse activity and suspended work settles', async ({ page }) => {
  const fixture: Fixture = { queue: { runningJobs: 1 }, jobs: [liveJob()] }
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.goto('/#/')
  const mark = page.locator('aside canvas').first()
  await expect(mark).toHaveAttribute('data-light-motion', 'playing')
  fixture.queue = { runningJobs: 1, suspendedEncodeCount: 1, runningEncodesSuspended: true }
  await notify.ready
  notify()
  await expect(mark).toHaveAttribute('data-light-state', 'steady')
  await expect(mark).toHaveAttribute('data-light-motion', 'still', { timeout: 15_000 })
  const paused = await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())
  await page.waitForTimeout(200)
  expect(await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())).toBe(paused)
  fixture.queue = { runningJobs: 1 }
  notify()
  await expect(mark).toHaveAttribute('data-light-motion', 'playing')
  fixture.queue = { runningJobs: 0 }
  fixture.jobs = []
  notify()
  await expect(mark).toHaveAttribute('data-light-state', 'steady')
  await expect(page.locator('link[rel~="icon"]').first()).toHaveAttribute('href', /\/brand\/pulse\/favicon-(dark|light)-steady\.png$/)
})

test('missing animation code leaves a complete still and the app usable', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
  await page.route('**/media-icons.ts*', route => route.abort())
  await page.goto('/#/')
  const mark = page.locator('aside canvas').first()
  await expect(mark).toHaveAttribute('data-light-state', 'excited')
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
  expect(await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL().length)).toBeGreaterThan(1000)
  await expect(page.locator('.status-strip-label')).toHaveText('Encoding')
})

test('reduced-motion sessions never load graphics code', async ({ page }) => {
  const graphics: string[] = []
  page.on('request', request => { if (/media-icons/.test(request.url())) graphics.push(request.url()) })
  const fixture: Fixture = {}
  await page.emulateMedia({ reducedMotion: 'reduce' })
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.goto('/#/')
  await expect(page.locator('aside canvas').first()).toHaveAttribute('data-light-state', 'steady')
  await page.emulateMedia({ reducedMotion: 'reduce' })
  fixture.queue = { runningJobs: 1 }
  fixture.jobs = [liveJob()]
  await notify.ready
  notify()
  await expect(page.locator('aside canvas').first()).toHaveAttribute('data-light-state', 'excited')
  expect(graphics).toEqual([])
})

test('the icon stops scheduling paints offscreen and rests when idle', async ({ page }) => {
  await page.addInitScript(() => {
    const target = window as Window & { brandPaints: number }
    target.brandPaints = 0
    const clear = CanvasRenderingContext2D.prototype.clearRect
    CanvasRenderingContext2D.prototype.clearRect = function (...args) {
      if (this.canvas.closest('aside')) target.brandPaints++
      return clear.apply(this, args)
    }
  })
  const fixture: Fixture = { queue: { runningJobs: 1 }, jobs: [liveJob()] }
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.goto('/#/')
  const mark = page.locator('aside canvas').first()
  const paints = () => page.evaluate(() => (window as Window & { brandPaints: number }).brandPaints)
  await expect(mark).toHaveAttribute('data-light-motion', 'playing')
  const moving = await paints()
  await expect.poll(paints).toBeGreaterThan(moving)
  await page.locator('aside').evaluate(el => { el.style.transform = 'translateX(-2000px)' })
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
  const hidden = await paints()
  await page.waitForTimeout(250)
  expect(await paints()).toBe(hidden)
  await page.locator('aside').evaluate(el => { el.style.transform = '' })
  await expect(mark).toHaveAttribute('data-light-motion', 'playing')
  fixture.queue = { runningJobs: 0 }
  fixture.jobs = []
  await notify.ready
  notify()
  await expect(mark).toHaveAttribute('data-light-state', 'steady')
  await expect(mark).toHaveAttribute('data-light-motion', 'still', { timeout: 15_000 })
  const idle = await paints()
  await page.waitForTimeout(250)
  expect(await paints()).toBe(idle)
})

test('the desktop sidebar has breathing room above and below in both widths', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 })
  await mockDashboard(page)
  await page.goto('/#/')
  const rail = page.locator('aside')
  for (const collapsed of [false, true]) {
    if (collapsed) await page.getByRole('button', { name: 'Collapse sidebar', exact: true }).click()
    const box = await rail.boundingBox()
    expect(box!.y).toBeGreaterThanOrEqual(16)
    expect(900 - box!.y - box!.height).toBeGreaterThanOrEqual(16)
  }
  await page.setViewportSize({ width: 375, height: 812 })
  await page.getByRole('button', { name: 'Open menu', exact: true }).click()
  const drawer = await rail.boundingBox()
  expect(drawer!.y).toBe(0)
  expect(drawer!.height).toBe(812)
})

test('theme changes update reduced-motion stills and the favicon', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce', colorScheme: 'dark' })
  await mockDashboard(page)
  await page.goto('/#/')
  const mark = page.locator('aside canvas').first()
  const favicon = page.locator('link[rel~="icon"]').first()
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
  await expect(favicon).toHaveAttribute('href', '/brand/pulse/favicon-dark-steady.png')
  const before = await mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())
  await page.getByRole('button', { name: 'Toggle theme', exact: true }).click()
  await expect(favicon).toHaveAttribute('href', '/brand/pulse/favicon-light-steady.png')
  await expect.poll(() => mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())).not.toBe(before)
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
})

test('a working sidebar keeps its footer reachable in a short window', async ({ page }) => {
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
  await page.setViewportSize({ width: 1280, height: 600 })
  // Settings, because the rail's encoding card only shows on pages that do not show the work themselves.
  await page.goto('/#/settings')
  const rail = page.locator('aside')
  await expect(rail.getByRole('button', { name: 'Language: English' })).toBeInViewport()
  await expect(rail.getByRole('button', { name: 'Toggle theme' })).toBeInViewport()
  await rail.getByRole('button', { name: 'Language: English' }).click()
  await expect(page.getByRole('option', { name: '简体中文' })).toBeInViewport()
})


test('the sidebar recovers artwork when the next job follows one without a poster', async ({ page }) => {
  const fixture: Fixture = { queue: { runningJobs: 1 }, jobs: [liveJob({ mediaFileId: 7 })] }
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.route('**/api/media/7/thumbnail', route => route.fulfill({ status: 404 }))
  await page.route('**/api/media/8/thumbnail', route => route.fulfill({ contentType: 'image/png', path: 'public/favicon-192.png' }))
  await page.goto('/#/settings')
  await expect(page.locator('aside [data-thumbnail]')).toBeVisible()
  await expect(page.locator('aside [data-thumbnail] img')).toHaveCount(0)
  fixture.jobs = [liveJob({ id: 8, mediaFileId: 8, relativePath: 'New film.mkv' })]
  await notify.ready
  notify()
  await expect(page.locator('aside [data-thumbnail] img')).toHaveJSProperty('naturalWidth', 192)
  await expect(page.locator('aside [data-thumbnail] img')).toHaveCSS('opacity', '1')
})

test('the status strip reports the queue on every page and pauses it from there', async ({ page }) => {
  await mockDashboard(page, { stats: { queued: 0 } })
  await page.goto('/#/libraries')

  const strip = page.getByRole('region', { name: 'State' })
  await expect(strip.getByText('Idle', { exact: true })).toBeVisible()
  await strip.getByRole('button', { name: 'Pause queue' }).click()
  await expect(strip.getByText('Paused', { exact: true })).toHaveClass(/text-warn/)
  await expect(strip.getByRole('button', { name: 'Resume queue' })).toBeVisible()
})

test('recent results show each file before and after, with what it saved', async ({ page }) => {
  await mockDashboard(page, {
    results: [{
      jobId: 41, mediaFileId: 7, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E07 - The Long Tide WEBDL-1080p.mkv',
      sourceSizeBytes: 1_282_683_553, outputSizeBytes: 368_922_428, vmafHarmonicMean: 91.31,
      videoEncoder: 'hevc_qsv', workerName: null, finishedAt: new Date(Date.now() - 3 * 3600_000).toISOString(),
    }],
    daily: [{ date: '2026-09-24', bytesSaved: 0, files: 0 }, { date: '2026-09-25', bytesSaved: 913_761_125, files: 1 }],
  })
  await page.goto('/#/')

  const results = page.getByRole('region', { name: 'Recent results' })
  // The release tags describe the copy, not the programme; the row reads as show, episode, title.
  await expect(results.getByText('Harborlight', { exact: true })).toBeVisible()
  await expect(results.getByText('The Long Tide')).toBeVisible()
  await expect(results.getByText('1.2 GB → 352 MB')).toBeVisible()
  await expect(results.getByText('−71%')).toBeVisible()
  await expect(page.getByRole('region', { name: 'Saved per day' }).getByRole('slider')).toHaveAccessibleName('Last 2 days: 871 MB saved')
})

test('a file that grew says so, and never claims a saving', async ({ page }) => {
  await mockDashboard(page, {
    results: [{
      jobId: 42, mediaFileId: 8, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E08 - The Quiet Hour WEBDL-1080p.mkv',
      sourceSizeBytes: 1_000_000_000, outputSizeBytes: 1_200_000_000, vmafHarmonicMean: 88.02,
      videoEncoder: 'hevc_qsv', workerName: null, finishedAt: new Date(Date.now() - 3 * 3600_000).toISOString(),
    }, {
      jobId: 43, mediaFileId: 9, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E09 - Low Tide WEBDL-1080p.mkv',
      sourceSizeBytes: 1_000_000_000, outputSizeBytes: 1_000_000_000, vmafHarmonicMean: 90.11,
      videoEncoder: 'hevc_qsv', workerName: null, finishedAt: new Date(Date.now() - 3 * 3600_000).toISOString(),
    }, {
      // A change finer than one percent, where an old rounding could read as no change at all.
      jobId: 44, mediaFileId: 10, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E10 - Salt Water WEBDL-1080p.mkv',
      sourceSizeBytes: 1_000_000_000, outputSizeBytes: 999_000_000, vmafHarmonicMean: 91.4,
      videoEncoder: 'hevc_qsv', workerName: null, finishedAt: new Date(Date.now() - 3 * 3600_000).toISOString(),
    }],
  })
  await page.goto('/#/')

  const results = page.getByRole('region', { name: 'Recent results' })
  // The figure is signed by what happened: a larger output reads "+20%", an unchanged one "0%".
  await expect(results.getByText('+20%')).toBeVisible()
  await expect(results.getByText('0%', { exact: true })).toBeVisible()
  await expect(results.getByText('−20%')).toHaveCount(0)
  // The growth is drawn in the warning tone, and a figure with nothing to say in neutral ink.
  await expect(results.getByText('+20%')).toHaveClass(/text-warn/)
  await expect(results.getByText('0%', { exact: true })).toHaveClass(/text-ink-2/)
  // A saving finer than a percent still reads as a saving, at a tenth of a percent: ink beside
  // the filled ok mark.
  const saving = results.getByText('−0.1%')
  await expect(saving).toHaveAttribute('data-size-change', 'saved')
  await expect(saving).toHaveClass(/text-ink/)
  await expect(saving).not.toHaveClass(/text-ok/)
  await expect(saving.locator('[data-ok-mark]')).toBeVisible()
})

test('an idle in-flight panel shows the last finished title instead of an empty box', async ({ page }) => {
  await mockDashboard(page, {
    results: [{
      jobId: 41, mediaFileId: 7, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E07 - The Long Tide WEBDL-1080p.mkv',
      sourceSizeBytes: 1_282_683_553, outputSizeBytes: 368_922_428, vmafHarmonicMean: 91.31,
      videoEncoder: 'hevc_qsv', workerName: 'Mac Studio', finishedAt: new Date(Date.now() - 3 * 3600_000).toISOString(),
    }],
  })
  await page.goto('/#/')

  const last = page.getByRole('region', { name: 'Last finished' })
  await expect(last).toContainText('Harborlight')
  await expect(last).toContainText('S02E07 · The Long Tide')
  await expect(last).toContainText('1.2 GB → 352 MB −71%')
  await expect(last).toContainText('TV · Mac Studio · 3 hours ago')
  // A dashboard panel is not a detail header: the poster identifies the title on its own,
  // with no artwork glow behind it.
  await expect(last.locator('[data-thumbnail]')).toBeVisible()
  await expect(last.locator('.poster-glow')).toHaveCount(0)
})

async function systemHighlight(page: Page) {
  return page.evaluate(() => {
    const sample = document.createElement('span')
    sample.style.cssText = 'forced-color-adjust: none; background: Highlight'
    document.body.append(sample)
    const colour = getComputedStyle(sample).backgroundColor
    sample.remove()
    return colour
  })
}

test('the idle in-flight panel reads a grown file the same way the results table does', async ({ page }) => {
  await mockDashboard(page, {
    results: [{
      jobId: 45, mediaFileId: 11, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E11 - The Ferry WEBDL-1080p.mkv',
      sourceSizeBytes: 1_000_000_000, outputSizeBytes: 1_200_000_000, vmafHarmonicMean: 89.9,
      videoEncoder: 'hevc_qsv', workerName: null, finishedAt: new Date(Date.now() - 3 * 3600_000).toISOString(),
    }],
  })
  await page.goto('/#/')

  const last = page.getByRole('region', { name: 'Last finished' })
  await expect(last).toContainText('954 MB → 1.1 GB +20%')
  await expect(last.locator('.size-meter-saved')).toHaveCount(0)
  const growth = last.locator('.size-meter .bg-warn')
  await expect(growth).toBeVisible()
  await page.emulateMedia({ forcedColors: 'active' })
  await expect(growth).toHaveCSS('background-color', await systemHighlight(page))
  await expect(page.getByRole('region', { name: 'Recent results' }).getByText('+20%')).toBeVisible()
})

test('an idle in-flight panel with no history says so and nothing more', async ({ page }) => {
  await mockDashboard(page, { stats: { queued: 0, running: 0, readyToReplace: 0, inQuarantine: 0, failed: 0 } })
  await page.goto('/#/')
  await expect(page.getByText('Nothing queued and nothing running. Everything eligible is done.')).toBeVisible()
  await expect(page.getByRole('region', { name: 'Last finished' })).toHaveCount(0)
})

test('all playback holds are reachable by keyboard on a phone', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 720 })
  await mockDashboard(page, { queue: { canStart: false, blockedReason: 'Playback active.',
    playbackHolds: Array.from({ length: 10 }, (_, i) => ({ watcher: 'Plex', kind: 'Movie',
      title: `Film number ${i + 1}`, user: null, device: null, paused: false })),
  } })
  await page.goto('/#/queue')
  const more = page.locator('.playback-holds summary')
  await expect(more).toHaveText('+2 more')
  await more.focus()
  await page.keyboard.press('Enter')
  await expect(page.locator('.playback-holds').getByText('Film number 10', { exact: false })).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)).toBeLessThanOrEqual(2)
})

test('an overlapping later poll does not starve a completed status response', async ({ page }) => {
  await mockDashboard(page)
  // Libraries hosts the same strip without the dashboard's independent queue request.
  await page.goto('/#/libraries')
  await expect(page.locator('.status-strip')).toBeVisible()
  // Finish startup polling before intercepting the two requests this test controls.
  await page.evaluate(async () => {
    const modulePath = '/src/lib/stores/counts.svelte.ts'
    const { counts } = await import(modulePath)
    counts.stop()
    await counts.refresh()
  })
  const pending: Route[] = []
  await page.route('**/api/queue/status', route => { pending.push(route) })
  for (let i = 0; i < 2; i++) {
    await page.evaluate(async () => {
      const modulePath = '/src/lib/stores/counts.svelte.ts'
      const { counts } = await import(modulePath)
      void counts.refresh()
    })
    await expect.poll(() => pending.length).toBe(i + 1)
  }
  await json(pending[0], { ...QUEUE_CLEAR, canStart: false, blockedReason: 'First completed poll' })
  await expect(page.locator('.status-strip-reason')).toHaveText('First completed poll')
  await json(pending[1], { ...QUEUE_CLEAR, canStart: false, blockedReason: 'Second completed poll' })
  await expect(page.locator('.status-strip-reason')).toHaveText('Second completed poll')
})

test('the rail leaves the encoding card to the pages that already show the work', async ({ page }) => {
  // Dashboard and Queue show the running job on the page; the rail repeating it beside them was
  // the same job three times on one screen. Every other page still gets the card.
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
  const card = page.locator('aside').getByRole('link', { name: /Now encoding/ })

  await page.goto('/#/settings')
  await expect(card).toBeVisible()

  await page.goto('/#/')
  await expect(page.locator('.status-strip-label')).toHaveText('Encoding')
  await expect(card).toHaveCount(0)

  await page.goto('/#/queue')
  await expect(page.getByRole('heading', { level: 1, name: 'Queue' })).toBeVisible()
  await expect(card).toHaveCount(0)

  // Query parameters on Queue and unknown routes that fall back to Dashboard stay consistent.
  await page.goto('/#/queue?filter=active')
  await expect(card).toHaveCount(0)
  await page.goto('/#/nowhere')
  await expect(page.getByRole('heading', { level: 1, name: 'Dashboard' })).toBeVisible()
  await expect(card).toHaveCount(0)

  // The rail's own activity figure stays everywhere, so the queue entry still says work is running.
  await expect(page.locator('aside').getByRole('button', { name: /Queue/ })).toContainText('1 / 14')
})

test('the browser tab names the page that is open', async ({ page }) => {
  await mockDashboard(page)
  await page.goto('/#/')
  await expect(page).toHaveTitle('Dashboard · Optimisarr')

  const rail = page.locator('aside')
  // The queue entry carries its count, so its name is "Queue 14".
  await rail.getByRole('button', { name: /^Queue/ }).click()
  await expect(page).toHaveTitle('Queue · Optimisarr')
  await rail.getByRole('button', { name: 'Settings', exact: true }).click()
  await expect(page).toHaveTitle('Settings · Optimisarr')

  // A page inside a section names itself first, then the section.
  await page.evaluate(() => { window.location.hash = '/settings/encoding' })
  await expect(page).toHaveTitle('Encoding · Settings · Optimisarr')
  await page.evaluate(() => { window.location.hash = '/inventory/duplicates' })
  await expect(page).toHaveTitle('Find duplicates · Inventory · Optimisarr')

  // The title follows the language too.
  await rail.getByRole('button', { name: 'Language: English' }).click()
  await page.getByRole('option', { name: 'Deutsch' }).click()
  await expect(page).not.toHaveTitle(/Find duplicates/)
  await expect(page).toHaveTitle(/ · Bestand · Optimisarr$/)
})

test('moving to another page puts keyboard focus on its heading, and the first page leaves focus alone', async ({ page }) => {
  await mockDashboard(page)
  await page.goto('/#/')
  await expect(page.getByRole('heading', { level: 1, name: 'Dashboard' })).toBeVisible()
  await expect(page.locator('body')).toBeFocused()

  const rail = page.locator('aside')
  await rail.getByRole('button', { name: 'Schedule', exact: true }).focus()
  await page.keyboard.press('Enter')
  const schedule = page.getByRole('heading', { level: 1, name: 'Schedule' })
  await expect(schedule).toBeFocused()
  // Focus that the heading takes for a screen reader is not a tab stop.
  await expect(schedule).toHaveAttribute('tabindex', '-1')

  await rail.getByRole('button', { name: 'Inventory', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Inventory' })).toBeFocused()

  // Back and forward are navigation too.
  await page.goBack()
  await expect(schedule).toBeFocused()

  // Navigating between Settings rooms and overview keeps focus moving on Back and Forward too.
  await rail.getByRole('button', { name: 'Settings', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Settings' })).toBeFocused()
  await page.locator('#settings-room-encoding').click()
  await expect(page.locator('#room-heading')).toBeFocused()
  await page.goBack()
  await expect(page.locator('#settings-room-encoding')).toBeFocused()
  await page.goForward()
  await expect(page.locator('#room-heading')).toBeFocused()
})

test('a new page starts at its top', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 600 })
  await mockDashboard(page)
  await page.goto('/#/')
  const main = page.locator('main')
  await expect(page.getByRole('heading', { level: 1, name: 'Dashboard' })).toBeVisible()
  await main.evaluate((element) => { element.style.paddingBottom = '3000px'; element.scrollTop = 1500 })
  await expect.poll(() => main.evaluate((element) => element.scrollTop)).toBeGreaterThan(0)
  await page.locator('aside').getByRole('button', { name: 'Schedule', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Schedule' })).toBeFocused()
  expect(await main.evaluate((element) => element.scrollTop)).toBe(0)
})

test('a long status reason wraps onto further lines instead of being cut off once the phone strip is open', async ({ page }) => {
  // The reason used to be clipped to one line with an ellipsis, and the rest lived only in a
  // tooltip that touch and keyboard users could not open. A phone still shows one line until the
  // strip is opened, with a real button, and then the whole reason is on screen.
  const waiting = '1418 job(s) waiting for the TV optimise window (00:00–05:00), and 12 more waiting for the Films optimise window (01:00–06:00) on this server'
  await page.setViewportSize({ width: 390, height: 844 })
  await mockDashboard(page, { queue: { waitingReason: waiting } })
  await page.goto('/#/')

  const reason = page.locator('.status-strip-reason')
  await expect(reason).toHaveText(waiting)
  await page.getByRole('region', { name: 'State' }).getByRole('button', { name: 'Status details' }).click()
  await expect(reason).not.toHaveCSS('text-overflow', 'ellipsis')
  await expect(reason).not.toHaveCSS('white-space', 'nowrap')
  // All of it is on screen: more than one line tall, and nothing hidden past its right edge.
  const metrics = await reason.evaluate((element) => ({
    height: element.getBoundingClientRect().height,
    lineHeight: Number.parseFloat(getComputedStyle(element).lineHeight),
    overflow: element.scrollWidth - element.clientWidth,
  }))
  expect(metrics.height).toBeGreaterThan(metrics.lineHeight * 1.5)
  expect(metrics.overflow).toBeLessThanOrEqual(0)
  // The full sentence is on screen, so it needs no tooltip repeating it.
  await expect(reason).not.toHaveAttribute('title')
  const strip = await page.locator('.status-strip').boundingBox()
  expect(strip!.x + strip!.width).toBeLessThanOrEqual(390)
})

test('a wrapped playback link keeps its lines together on a touch screen', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  const hold = { watcher: 'Riker Plex', year: null, artist: null, paused: false, kind: 'Episode', season: 2, episode: 5, device: 'Living Room TV' }
  await mockDashboard(page, {
    queue: {
      canStart: false, blockedReason: 'Paused while Riker Plex is active (2 streams).',
      playbackHolds: [
        { ...hold, title: 'A Very Long Episode Title That Will Need More Than One Line', series: 'An Example Show With A Long Name', user: 'alex' },
        { ...hold, title: 'Second', series: 'Other', user: 'sam' },
      ],
    },
  })
  await page.goto('/#/')
  await page.getByRole('region', { name: 'State' }).getByRole('button', { name: 'Status details' }).click()
  const reason = page.locator('.status-strip-playback')
  await expect(reason).toContainText('An Example Show With A Long Name')
  const metrics = await reason.evaluate((element) => ({
    height: element.getBoundingClientRect().height,
    lineHeight: Number.parseFloat(getComputedStyle(element).lineHeight),
    fontSize: Number.parseFloat(getComputedStyle(element).fontSize),
  }))
  // A 44px target, but lines spaced as text rather than 44px apart.
  expect(metrics.height).toBeGreaterThanOrEqual(44)
  expect(metrics.lineHeight).toBeLessThan(metrics.fontSize * 2)
})

const NOTHING_WAITING = { readyToReplace: 0, inQuarantine: 0, failed: 0 }

async function panelHeadings(page: Page) {
  return page.locator('main').getByRole('heading', { level: 2 }).allTextContents()
}

for (const viewport of [{ width: 390, height: 844 }, { width: 1280, height: 800 }, { width: 2560, height: 1440 }]) {
  test(`a decision waiting on you leads the dashboard at ${viewport.width}px, ahead of the figures`, async ({ page }) => {
    await page.setViewportSize(viewport)
    await mockDashboard(page, { stats: { readyToReplace: 3 } })
    await page.goto('/#/')

    const needs = page.getByRole('region', { name: 'Needs you' })
    const savings = page.getByRole('region', { name: 'Total space saved' })
    await expect(needs.getByRole('button', { name: 'Replace' })).toBeVisible()
    // First in the document as well as on screen, so a keyboard reaches it first too.
    expect((await panelHeadings(page))[0]).toBe('Needs you')
    const [needsBox, savingsBox] = [await needs.boundingBox(), await savings.boundingBox()]
    expect(needsBox!.y + needsBox!.height).toBeLessThanOrEqual(savingsBox!.y + 1)
    // The figure beside each decision is a title, never a second display figure competing with the saving.
    await expect(needs.getByText('3', { exact: true })).toHaveClass(/text-title/)
    await expect(page.locator('main .text-hero')).toHaveCount(1)
    await expect(page.locator('main .text-display')).toHaveCount(0)
  })

  test(`with nothing waiting at ${viewport.width}px, the saving and the work in flight lead instead`, async ({ page }) => {
    await page.setViewportSize(viewport)
    await mockDashboard(page, { stats: NOTHING_WAITING })
    await page.goto('/#/')

    const needs = page.getByRole('region', { name: 'Needs you' })
    const savings = page.getByRole('region', { name: 'Total space saved' })
    await expect(needs.getByText('Nothing is waiting on a decision from you.')).toBeVisible()
    const headings = await panelHeadings(page)
    expect(headings[0]).toBe('Total space saved')
    expect(headings.indexOf('Needs you')).toBeGreaterThan(0)
    const [needsBox, savingsBox] = [await needs.boundingBox(), await savings.boundingBox()]
    expect(needsBox!.y).toBeGreaterThan(savingsBox!.y + savingsBox!.height - 1)
  })
}

test('waiting decisions sit side by side when the panel spans a wide screen, and stack on a phone', async ({ page }) => {
  await mockDashboard(page, { stats: { readyToReplace: 3 } })
  const items = page.getByRole('region', { name: 'Needs you' }).getByRole('listitem')

  await page.setViewportSize({ width: 2560, height: 1440 })
  await page.goto('/#/')
  await expect(items).toHaveCount(3)
  const wide = await Promise.all([0, 1, 2].map(index => items.nth(index).boundingBox()))
  expect(Math.abs(wide[0]!.y - wide[2]!.y)).toBeLessThan(2)
  expect(wide[1]!.x).toBeGreaterThan(wide[0]!.x + wide[0]!.width - 2)

  await page.setViewportSize({ width: 390, height: 844 })
  const narrow = await Promise.all([0, 1].map(index => items.nth(index).boundingBox()))
  expect(narrow[1]!.y).toBeGreaterThan(narrow[0]!.y + narrow[0]!.height - 2)
})

test('one or two waiting decisions fill the wide banner without leaving empty columns', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  await mockDashboard(page, { stats: { readyToReplace: 2, inQuarantine: 0, failed: 0 } })
  await page.goto('/#/')
  const panel = page.getByRole('region', { name: 'Needs you' })
  const one = panel.getByRole('listitem')
  await expect(one).toHaveCount(1)
  const [panelBox, oneBox] = [await panel.boundingBox(), await one.first().boundingBox()]
  expect(oneBox!.width).toBeGreaterThan(panelBox!.width * 0.9)

  await page.unroute('**/api/**')
  await mockDashboard(page, { stats: { readyToReplace: 2, inQuarantine: 5, failed: 0 } })
  await page.reload()
  const two = panel.getByRole('listitem')
  await expect(two).toHaveCount(2)
  const [left, right] = [await two.nth(0).boundingBox(), await two.nth(1).boundingBox()]
  expect(Math.abs(left!.y - right!.y)).toBeLessThan(2)
  expect(left!.width + right!.width).toBeGreaterThan(panelBox!.width * 0.9)
})

test('suspended local encodes pause cleanly in In flight while finalizing work labels itself as replacing', async ({ page }) => {
  await mockDashboard(page, {
    queue: { runningJobs: 1, manuallyPaused: true, manualPauseMode: 'suspended', runningEncodesSuspended: true, canStart: false, blockedReason: 'Paused manually.' },
    jobs: [
      liveJob(),
      liveJob({ id: 5846, mediaFileId: 5846, relativePath: 'TV/Harborlight/S02/Harborlight.S02E08.mkv', status: 'ReadyToReplace', finalizing: true, progress: 0 }),
    ],
  })
  await page.goto('/#/')
  const inFlight = page.getByRole('region', { name: 'In flight' })
  const pausedStage = inFlight.locator('[data-stage-tone="paused"]')
  await expect(pausedStage).toHaveText('Paused')
  await expect(pausedStage).toHaveClass(/text-warn/)
  await expect(pausedStage.locator('.animate-pulse')).toHaveCount(0)
  const finalizingStage = inFlight.locator('[data-stage-tone="live"]')
  await expect(finalizingStage).toContainText('Finalising replacement')
  await page.goto('/#/settings')
  const card = page.locator('aside').getByRole('link', { name: /Paused/ })
  await expect(card.locator('.progress-fill-paused')).toBeVisible()
  await expect(card.locator('.animate-pulse')).toHaveCount(0)
  await expect(card).not.toContainText(/×|left/)
})

test('in-flight values carry their names and the encoder’s own quality control', async ({ page }) => {
  await mockDashboard(page, {
    queue: { runningJobs: 1 },
    jobs: [
      liveJob({ videoQualityMode: 'icq', effectiveVideoQuality: 20 }),
      liveJob({ id: 5846, mediaFileId: 5846, relativePath: 'TV/Harborlight/S02/Harborlight.S02E08.mkv', videoEncoder: 'libx265', videoQualityMode: 'AdaptiveVmaf' }),
    ],
  })

  for (const viewport of [{ width: 1280, height: 800 }, { width: 390, height: 844 }]) {
    await page.setViewportSize(viewport)
    await page.goto('/#/')
    const main = page.locator('main')
    // A hardware encode is labelled with its own control, never "CRF" beside a bare "icq".
    await expect(main.getByText('ICQ 20', { exact: true })).toBeVisible()
    await expect(main.getByText('icq', { exact: true })).toHaveCount(0)
    await expect(main.getByText('CRF 24', { exact: true })).toBeVisible()
    await expect(main.getByText('Adaptive VMAF', { exact: true })).toBeVisible()
    // A mode the chip does not name sits under its name, on a phone as well as on a wide screen.
    // "ICQ 20" already names its mode, so it is not repeated in a capsule of its own.
    const labels = main.getByText('Quality mode', { exact: true })
    await expect(labels).toHaveCount(1)
    await expect(labels.first()).toBeVisible()
    await expect(main.getByText('ICQ', { exact: true })).toHaveCount(0)
  }
})

test('only running work is drawn in the live blue; waiting work is plain and a failure is failed', async ({ page }) => {
  await mockDashboard(page, {
    queue: { runningJobs: 1 },
    jobs: [
      liveJob(),
      liveJob({ id: 5846, mediaFileId: 5846, relativePath: 'TV/Harborlight/S02/Harborlight.S02E08.mkv', status: 'Queued', progress: 0 }),
      liveJob({ id: 5847, mediaFileId: 5847, relativePath: 'TV/Harborlight/S02/Harborlight.S02E09.mkv', status: 'ReadyToReplace', progress: 0 }),
      liveJob({ id: 5848, mediaFileId: 5848, relativePath: 'TV/Harborlight/S02/Harborlight.S02E10.mkv', status: 'Failed', progress: 0 }),
    ],
  })
  await page.goto('/#/')

  const stage = (name: string) => page.locator('main [data-stage-tone]').filter({ hasText: name })
  await expect(stage('Encoding')).toHaveClass(/text-accent/)
  await expect(stage('Encoding').locator('.animate-pulse')).toHaveCount(1)
  for (const name of ['Queued', 'Ready to replace']) {
    await expect(stage(name)).toHaveClass(/text-ink-2/)
    await expect(stage(name)).not.toHaveClass(/text-accent/)
    await expect(stage(name).locator('.animate-pulse')).toHaveCount(0)
  }
  await expect(stage('Failed')).toHaveClass(/text-bad/)
  await expect(stage('Failed')).not.toHaveClass(/text-accent/)
  // Waiting work holds still rather than sweeping as if it were running.
  const queuedRow = page.locator('main li').filter({ has: stage('Queued') })
  await expect(queuedRow.locator('.progress-indeterminate')).toHaveCount(0)
  await expect(queuedRow.getByText('in progress')).toHaveCount(0)
})

test('an in-flight title stays readable when the panel takes half of a laptop screen', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 })
  await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
  await page.goto('/#/')

  const title = page.locator('main').getByRole('button', { name: /^Harborlight S02E07/ })
  await expect(title).toBeVisible()
  // The full title fits: it is not cut to its first letter by a three-column row.
  expect(await title.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
  const words = title.locator('span').first()
  expect(await words.evaluate(element => element.scrollWidth <= element.clientWidth && element.scrollHeight <= element.clientHeight + 1)).toBe(true)
})

test('the fleet names its columns and shows this server’s free work space', async ({ page }) => {
  await mockDashboard(page, { workersAvailable: true })
  await page.goto('/#/')

  const fleet = page.locator('.area-fleet')
  const columns = fleet.locator('[data-fleet-columns]')
  await expect(columns).toBeVisible()
  await expect(columns).toHaveText(/Machine\s*CPU\s*GPU\s*Free space/)
  // QUEUE_CLEAR reports 3,171,405,266,944 bytes free on the work disk.
  const local = fleet.getByRole('listitem').first()
  await expect(local).toContainText('This server')
  await expect(local.getByText('2.9 TB', { exact: true })).toBeVisible()

  await expect(local.locator('[data-fleet-doing]')).toHaveText('Idle')
  // Nothing has gone wrong, so there is no Issues button to press.
  await expect(fleet.locator('[data-fleet-issues]')).toHaveCount(0)
  await fleet.getByRole('link', { name: 'Pair one →' }).click()
  await expect(page).toHaveURL(/#\/settings\/workers$/)
})

test('on a phone, free space is named on its own line rather than left as a bare size', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await mockDashboard(page, { queue: { freeDiskBytes: null } })
  await page.goto('/#/')

  const local = page.locator('.area-fleet').getByRole('listitem').first()
  await expect(page.locator('.area-fleet [data-fleet-columns]')).toBeHidden()
  await expect(local.getByText('Free space', { exact: true })).toBeVisible()
  // An unknown size is an accessible dash, not an empty cell.
  const cell = local.getByText('Free space', { exact: true }).locator('..')
  await expect(cell.getByText('—', { exact: true })).toBeVisible()
  await expect(cell).toHaveText(/^Free space\s*—\s*Unknown$/)
})

test('the saved-per-day chart steps through days from the keyboard and reads its figures in words', async ({ page }) => {
  const MB = 1024 * 1024
  await mockDashboard(page, {
    daily: [
      { date: '2026-09-21', bytesSaved: 100 * MB, files: 1 },
      { date: '2026-09-22', bytesSaved: 0, files: 0 },
      { date: '2026-09-23', bytesSaved: 500 * MB, files: 2 },
      { date: '2026-09-24', bytesSaved: 1024 * MB, files: 1 },
      { date: '2026-09-25', bytesSaved: 200 * MB, files: 3 },
    ],
  })
  await page.goto('/#/')

  const chart = page.getByRole('region', { name: 'Saved per day' })
  const plot = chart.getByRole('slider')
  const readout = chart.locator('[data-saved-readout]')
  const spoken = chart.locator('[data-saved-announcement]')
  await expect(plot).toHaveAccessibleName('Last 5 days: 1.8 GB saved')
  await expect(plot).toHaveAccessibleDescription('Use Left and Right arrow keys to inspect individual days.')
  await expect(spoken).toHaveAttribute('aria-live', 'polite')

  // The figures are on screen without a pointer.
  const summary = chart.locator('[data-saved-summary]')
  await expect(readout).toHaveText('Last 5 days: 1.8 GB saved')
  await expect(summary).toContainText('365 MB a day on average')
  await expect(summary).toContainText(/Peak .+: 1\.0 GB/)
  // Nothing is spoken until a key moves the selection; hovering stays quiet.
  await plot.hover()
  await expect(spoken).toHaveText('')

  await page.mouse.move(0, 0)
  await plot.focus()
  await page.keyboard.press('ArrowLeft')
  // The first key lands on the latest day that saved something: today here.
  await expect(readout).toHaveText(/200 MB saved from 3 files/)
  await expect(spoken).toHaveText(/200 MB saved from 3 files/)
  await page.keyboard.press('ArrowLeft')
  await expect(readout).toHaveText(/1\.0 GB saved from 1 file$/)
  await expect(spoken).toHaveText(/1\.0 GB saved from 1 file$/)
  await expect(chart.locator('.saved-day-selected')).toHaveCount(1)
  await page.keyboard.press('ArrowLeft')
  await page.keyboard.press('ArrowLeft')
  await expect(readout).toHaveText(/nothing finished/)
  await page.keyboard.press('ArrowRight')
  await expect(readout).toHaveText(/500 MB saved from 2 files/)
  await page.keyboard.press('Home')
  await expect(readout).toHaveText(/100 MB saved from 1 file$/)
  await page.keyboard.press('End')
  await expect(readout).toHaveText(/200 MB saved from 3 files/)
  await page.keyboard.press('Escape')
  await expect(readout).toHaveText('Last 5 days: 1.8 GB saved')
  await expect(spoken).toHaveText('')
  await expect(chart.locator('.saved-day-selected')).toHaveCount(0)

  // Leaving the chart also clears the day selection back to the summary.
  await page.keyboard.press('ArrowLeft')
  await expect(chart.locator('.saved-day-selected')).toHaveCount(1)
  await plot.blur()
  await expect(readout).toHaveText('Last 5 days: 1.8 GB saved')
  await expect(chart.locator('.saved-day-selected')).toHaveCount(0)
})

test('the sidebar toggle names what pressing it will do', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 900 })
  await mockDashboard(page)
  await page.goto('/#/')
  const collapse = page.getByRole('button', { name: 'Collapse sidebar', exact: true })
  await expect(collapse).toHaveAttribute('aria-expanded', 'true')
  await collapse.click()
  const expand = page.getByRole('button', { name: 'Expand sidebar', exact: true })
  await expect(expand).toHaveAttribute('aria-expanded', 'false')
  await expand.click()
  await expect(collapse).toBeVisible()
})

test(`pulse animates while working and honours reduced motion and theme changes`, async ({ page }) => {
  await page.emulateMedia({ colorScheme: 'dark', reducedMotion: 'reduce' })
  await page.addInitScript(value => localStorage.setItem('optimisarr.brand', value), 'precession')
  const fixture: Fixture = { queue: { runningJobs: 1 }, jobs: [liveJob()] }
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.goto('/#/')
  const mark = page.locator('aside canvas').first()
  const favicon = page.locator('link[rel~="icon"]').first()
  await expect(mark).toHaveAttribute('data-brand-style', 'pulse')
  await expect(mark).toHaveAttribute('data-light-state', 'excited')
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
  await expect(favicon).toHaveAttribute('href', `/brand/pulse/favicon-dark-excited.png`)
  await page.emulateMedia({ reducedMotion: 'no-preference' })
  await expect(mark).toHaveAttribute('data-light-motion', 'playing')
  const frame = () => mark.evaluate((el: HTMLCanvasElement) => el.toDataURL())
  const initial = await frame()
  await expect.poll(frame).not.toBe(initial)
  await page.getByRole('button', { name: 'Toggle theme', exact: true }).click()
  await expect(favicon).toHaveAttribute('href', `/brand/pulse/favicon-light-excited.png`)
  fixture.queue = { runningJobs: 0 }
  fixture.jobs = []
  await notify.ready
  notify()
  await expect(favicon).toHaveAttribute('href', `/brand/pulse/favicon-light-steady.png`)
  await expect(mark).toHaveAttribute('data-brand-mode', 'rest', { timeout: 15_000 })
  await expect(mark).toHaveAttribute('data-light-motion', 'still')
})

test('Pulse highlights the reclaimed share consistently and keeps the phone chart readable without colour', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.emulateMedia({ colorScheme: 'dark' })
  const MB = 1024 ** 2
  await mockDashboard(page, {
    stats: { queued: 0, running: 0, inQuarantine: 3, failed: 61, quarantineReclaimableBytes: 5_600_000_000 },
    results: [{
      jobId: 41, mediaFileId: 7, libraryId: 1, libraryName: 'TV',
      relativePath: 'Harborlight/Season 2/Harborlight - S02E07 - The Long Tide WEBDL-1080p.mkv',
      sourceSizeBytes: 512 * MB, outputSizeBytes: 160 * MB, vmafHarmonicMean: 91.31,
      videoEncoder: 'hevc_qsv', workerName: 'Quark Linux dev', finishedAt: new Date(Date.now() - 31 * 60_000).toISOString(),
    }],
    daily: Array.from({ length: 30 }, (_, index) => ({
      date: new Date(Date.UTC(2026, 10, 21 + index)).toISOString().slice(0, 10),
      bytesSaved: (index % 3 ? 0 : (index + 1) * 300 + 100) * MB, files: index % 3 ? 0 : 2,
    })),
  })
  await page.goto('/#/')
  const total = page.getByRole('region', { name: 'Total space saved' })
  await expect(total.locator('[data-ok-mark]')).toHaveCSS('color',
    await total.locator('.text-hero').evaluate(node => getComputedStyle(node).color))
  const savings = page.locator('.size-meter-saved')
  await expect(savings).toHaveCount(3)
  for (const fill of await savings.all()) await expect(fill).toHaveCSS('background-image', /linear-gradient/)
  for (const region of ['Last finished', 'Recent results']) {
    const fill = page.getByRole('region', { name: region }).locator('.size-meter-saved')
    const share = await fill.evaluate(node => node.getBoundingClientRect().width / node.parentElement!.getBoundingClientRect().width)
    expect(share).toBeCloseTo(352 / 512, 2)
  }
  const bars = page.locator('.saved-day-bar')
  await expect(bars.first()).toHaveCSS('background-image', /linear-gradient/)
  expect(await bars.first().evaluate(node => getComputedStyle(node).backgroundPosition))
    .not.toEqual(await bars.last().evaluate(node => getComputedStyle(node).backgroundPosition))
  await expect(page.getByRole('slider')).not.toContainText('a day on average')
  await expect(page.locator('[data-saved-summary]')).toContainText('a day on average')
  for (const width of [390, 320]) {
    await page.setViewportSize({ width, height: 844 })
    expect(await page.locator('main').evaluate(node => node.scrollWidth - node.clientWidth)).toBe(0)
  }

  await page.evaluate(() => localStorage.setItem('optimisarr.contrast', 'on'))
  await page.reload()
  await expect(bars.first()).toHaveCSS('background-image', 'none')
  await expect(savings.first()).toHaveCSS('background-image', /repeating-linear-gradient/)
  await expect(page.getByRole('region', { name: 'Last finished' })).toContainText('−69%')
})

test.describe('phone dashboard interactions', () => {
  test.use({ hasTouch: true, viewport: { width: 390, height: 844 } })

  test('tap to inspect daily savings, including empty days, and tap again to reset', async ({ page }) => {
    await mockDashboard(page, {
      daily: Array.from({ length: 30 }, (_, index) => ({
        date: new Date(Date.UTC(2026, 8, 1 + index)).toISOString().slice(0, 10),
        bytesSaved: index === 0 ? 512 * 1024 ** 2 : 0, files: index === 0 ? 1 : 0,
      })),
    })
    await page.goto('/#/')
    const plot = page.getByRole('slider')
    const day = plot.locator('.saved-day')
    const detail = page.locator('[data-saved-readout]')
    await day.first().tap()
    await expect(detail).toContainText('512 MB saved from 1 file')
    await expect(plot).toHaveAttribute('aria-valuenow', '1')
    await day.last().tap()
    await expect(detail).toContainText('nothing finished')
    await expect(plot).toHaveAttribute('aria-valuenow', '30')
    await day.last().tap()
    await expect(detail).toHaveText('Last 30 days: 512 MB saved')
  })

  test('online machines have filled violet dots and offline machines do not show stale load', async ({ page }) => {
    await mockDashboard(page, {
      workersAvailable: true,
      workers: [
        { id: 1, name: 'Studio', online: true, heldLeases: 0, cpuBusyFraction: 0.42, gpuBusyFraction: 0.25 },
        { id: 2, name: 'Office', online: false, heldLeases: 0, cpuBusyFraction: 0.88, gpuBusyFraction: 0.61 },
      ],
    })
    await page.goto('/#/')
    const fleet = page.getByRole('region', { name: 'Fleet' })
    await expect(fleet.getByText('2 of 3 online')).toBeVisible()
    await expect(fleet.locator('.fleet-online')).toHaveCount(2)
    const offline = fleet.getByRole('listitem').filter({ hasText: 'Office' })
    await expect(offline).toContainText('Offline')
    await expect(offline.locator('.fleet-online, .load-meter')).toHaveCount(0)
    await expect(fleet.locator('.fleet-online').first()).toHaveCSS('background-color',
      await page.locator('.load-meter .bg-accent').first().evaluate(node => getComputedStyle(node).backgroundColor))
    await page.emulateMedia({ forcedColors: 'active' })
    const highlight = await systemHighlight(page)
    await expect(fleet.locator('.load-meter .bg-accent').first()).toHaveCSS('background-color', highlight)
    await expect(fleet.locator('.load-gpu').first()).toHaveCSS('background-color', highlight)
  })
})

test('an answer that never comes holds up neither the other panels nor later refreshes', async ({ page }) => {
  const fixture: Fixture = {
    workersAvailable: true,
    results: [{ jobId: 1, mediaFileId: 1, relativePath: 'Film (2009)/Film (2009).mkv', libraryId: 1, libraryName: 'Films', sourceSizeBytes: 2_000_000_000, outputSizeBytes: 1_000_000_000, vmafHarmonicMean: 95, videoEncoder: 'libx265', workerName: null, finishedAt: '2026-09-25T04:02:48Z' }],
  }
  await mockDashboard(page, fixture)
  const notify = await mockJobsHub(page)
  await page.route('**/api/workers', () => {})
  let statsRequests = 0
  await page.route('**/api/system/tools', route => { statsRequests++; return route.fallback() })
  await page.goto('/#/')
  await expect(page.getByRole('region', { name: 'Recent results' }).getByRole('table')).toBeVisible()
  await expect(page.getByRole('region', { name: 'Saved per day' }).locator('.animate-pulse')).toHaveCount(0)

  await notify.ready
  const before = statsRequests
  notify()
  await expect.poll(() => statsRequests).toBeGreaterThan(before)
})

test('a first load that fails offers a retry instead of reporting a health fault', async ({ page }) => {
  await mockDashboard(page)
  let fail = true
  await page.route('**/api/system/tools', route => fail ? route.fulfill({ status: 500, json: {} }) : route.fallback())
  await page.goto('/#/')
  const alert = page.locator('main').getByRole('alert')
  await expect(alert).toBeVisible()
  await expect(page.locator('.dashboard-grid')).toHaveCount(0)
  await expect(page.locator('main .page-pending')).toHaveCount(0)
  fail = false
  await alert.getByRole('button', { name: 'Try again' }).click()
  await expect(page.locator('.dashboard-grid')).toBeVisible()
  await expect(alert).toHaveCount(0)
})

test('history that cannot be read says so instead of loading for ever', async ({ page }) => {
  await mockDashboard(page)
  await page.route('**/api/results**', route => route.fulfill({ status: 500, json: {} }))
  await page.goto('/#/')
  for (const name of ['Recent results', 'Saved per day']) {
    const panel = page.getByRole('region', { name })
    await expect(panel).toContainText('Couldn’t load this yet. It will be tried again shortly.')
    await expect(panel.locator('.animate-pulse, .data-table-skeleton')).toHaveCount(0)
  }
})

test('a closed drawer is out of the keyboard order, and an open one holds it', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await mockDashboard(page)
  await page.goto('/#/')
  const rail = page.locator('aside')
  const menu = page.getByRole('button', { name: 'Open menu', exact: true })
  await expect(menu).toBeVisible()
  await expect(rail).toHaveAttribute('inert', '')
  await menu.click()
  await expect(rail).not.toHaveAttribute('inert')
  await expect(rail.locator('button').first()).toBeFocused()
  await page.keyboard.press('Escape')
  await expect(rail).toHaveAttribute('inert', '')
  await expect(menu).toBeFocused()
  await page.setViewportSize({ width: 1280, height: 800 })
  await expect(rail).not.toHaveAttribute('inert')
})

test('the controls a thumb uses on the phone dashboard are 44px tall', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await mockDashboard(page, { queue: { runningJobs: 8 }, jobs: Array.from({ length: 8 }, (_, index) => liveJob({ id: index + 1 })) })
  await page.goto('/#/')
  const inFlight = page.getByRole('region', { name: 'In flight' })
  await expect(inFlight).toBeVisible()
  for (const control of [page.locator('header').getByRole('button', { name: 'Optimisarr' }), inFlight.locator('li button').first(), inFlight.locator('> button')]) {
    expect((await control.boundingBox())!.height).toBeGreaterThanOrEqual(44)
  }
})

test('quick jump keeps its active option visible in forced colours', async ({ page }) => {
  await mockDashboard(page)
  await page.goto('/#/')
  await expect(page.locator('.dashboard-grid')).toBeVisible()
  await page.keyboard.press('Control+k')
  const option = page.getByRole('option', { selected: true })
  await expect(option).toBeVisible()
  await page.emulateMedia({ forcedColors: 'active' })
  await expect(option).toHaveCSS('outline-style', 'solid')
})

for (const scheme of ['pulse', 'green', 'blue']) {
  test(`${scheme} keeps its activity colours when enhanced mode adds stripes`, async ({ page }) => {
    await mockDashboard(page, { queue: { runningJobs: 1 }, jobs: [liveJob()] })
    await page.addInitScript(value => localStorage.setItem('optimisarr.colourScheme', value), scheme)
    const fill = page.locator('main .progress-fill-encoding').first()
    const colours = () => fill.evaluate(element => {
      const style = getComputedStyle(element)
      return ['--accent', '--ok', '--warn', '--bad', '--panel', '--pulse-spectrum'].map(name => style.getPropertyValue(name))
    })
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.emulateMedia({ colorScheme, reducedMotion: 'reduce', contrast: 'no-preference' })
      await page.goto('/#/')
      await expect(fill).toHaveCSS('background-image', /^linear-gradient/)
      const normal = await colours()
      expect(normal[1]).toBe(normal[0])
      const folder = scheme === 'pulse' ? '/brand/pulse' : `/brand/pulse/${scheme}`
      await expect(page.locator('link[rel~="icon"]').first()).toHaveAttribute('href', `${folder}/favicon-${colorScheme}-excited.png`)
      await page.emulateMedia({ colorScheme, reducedMotion: 'reduce', contrast: 'more' })
      await expect(fill).toHaveCSS('background-image', /^repeating-linear-gradient/)
      expect(await colours()).toEqual(normal)
    }
  })
}

test('total space saved shows recent velocity, reclaimable shortcut, and per-library breakdown', async ({ page }) => {
  const GB = 1024 ** 3
  await mockDashboard(page, {
    stats: {
      bytesSaved: 200 * GB,
      originalBytes: 300 * GB,
      optimisedBytes: 100 * GB,
      filesOptimised: 100,
      averageSavingPercent: 66.7,
      inQuarantine: 4,
      quarantineReclaimableBytes: 12 * GB,
      byLibrary: [
        { libraryId: 1, libraryName: 'TV Shows', mediaType: 'Tv', bytesSaved: 110 * GB, originalBytes: 160 * GB, optimisedBytes: 50 * GB, filesOptimised: 60 },
        { libraryId: 2, libraryName: 'Films', mediaType: 'Film', bytesSaved: 60 * GB, originalBytes: 90 * GB, optimisedBytes: 30 * GB, filesOptimised: 20 },
        { libraryId: 3, libraryName: 'Photos', mediaType: 'Photo', bytesSaved: 15 * GB, originalBytes: 22 * GB, optimisedBytes: 7 * GB, filesOptimised: 10 },
        { libraryId: 4, libraryName: 'Music', mediaType: 'Music', bytesSaved: 10 * GB, originalBytes: 18 * GB, optimisedBytes: 8 * GB, filesOptimised: 6 },
        { libraryId: 5, libraryName: 'Clips', mediaType: 'Other', bytesSaved: 5 * GB, originalBytes: 10 * GB, optimisedBytes: 5 * GB, filesOptimised: 4 },
      ],
    },
    daily: Array.from({ length: 30 }, (_, index) => ({
      date: new Date(Date.UTC(2026, 10, 21 + index)).toISOString().slice(0, 10),
      bytesSaved: index >= 23 ? 2 * GB : GB,
      files: 1,
    })),
  })
  await page.setViewportSize({ width: 1280, height: 800 })
  await page.goto('/#/')

  const savings = page.getByRole('region', { name: 'Total space saved' })
  await expect(savings.locator('[data-savings-velocity]')).toContainText('14 GB')
  await expect(savings.locator('[data-savings-velocity]')).toContainText('37 GB')
  await expect(savings).toContainText('Avg saved per file')
  await expect(savings).toContainText('2.0 GB')

  const libraries = savings.locator('[data-savings-libraries]')
  await expect(libraries).toContainText('TV Shows')
  await expect(libraries).toContainText('Films')
  await expect(libraries).toContainText('Photos')
  await expect(libraries).toContainText('Music')
  await expect(libraries).toContainText('Other libraries')
  await expect(libraries).not.toContainText('Clips')

  await savings.getByRole('button', { name: /Reclaimable/ }).click()
  await expect(page).toHaveURL(/#\/quarantine$/)
})

const FLEET = [
  { id: 1, name: 'Studio', operatingSystem: 'macOS', online: true, cpuBusyFraction: 0.42, gpuBusyFraction: 0.25, freeScratchBytes: 96_000_000_000,
    activeJobs: [{ jobId: 2, relativePath: 'TV/Harborlight/Harborlight - S02E08 - The Quiet Hour WEBDL-1080p.mkv', stage: 'Encoding', progress: 0.4 }] },
  { id: 2, name: 'Office with a rather long machine name', operatingSystem: 'Windows', online: true, cpuBusyFraction: 0.02, gpuBusyFraction: 0, freeScratchBytes: 412_000_000_000 },
]
const THREE_JOBS = [
  liveJob({ id: 1, mediaFileId: 1, mediaKind: 'Video', relativePath: 'TV/Harborlight/Harborlight - S02E07 - The Long Tide WEBDL-1080p.mkv' }),
  liveJob({ id: 2, mediaFileId: 2, mediaKind: 'Video', status: 'Leased', remoteStage: 'Encoding', workerName: 'Studio', progress: 0.4, relativePath: 'TV/Harborlight/Harborlight - S02E08 - The Quiet Hour WEBDL-1080p.mkv' }),
  liveJob({ id: 3, mediaFileId: 3, mediaKind: 'Video', status: 'Leased', remoteStage: 'Measuring', workerName: 'Office with a rather long machine name', progress: 0, relativePath: 'TV/Harborlight/Harborlight - S02E09 - Low Tide WEBDL-1080p.mkv' }),
]
const MONTH = Array.from({ length: 30 }, (_, index) => ({
  date: new Date(Date.UTC(2026, 10, 21 + index)).toISOString().slice(0, 10), bytesSaved: (index + 1) * 1024 ** 3, files: 1,
}))

test('a laptop pairs the rail of figures with the work in flight, in the order a keyboard meets them', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 })
  await mockDashboard(page, { workersAvailable: true, workers: FLEET, jobs: THREE_JOBS, daily: MONTH })
  await page.goto('/#/')
  const box = async (name: string) => (await page.getByRole('region', { name, exact: true }).boundingBox())!
  const [saved, fleet, flight, daily, recent] = await Promise.all(
    ['Total space saved', 'Fleet', 'In flight', 'Saved per day', 'Recent results'].map(box))
  expect(await panelHeadings(page)).toEqual(['Needs you', 'Total space saved', 'Fleet', 'In flight', 'Saved per day', 'Recent results'])

  // The rail is one column, and the work beside it is the wider one.
  expect(Math.abs(saved.x - fleet.x)).toBeLessThan(2)
  expect(fleet.y).toBeGreaterThan(saved.y + saved.height)
  expect(Math.abs(saved.y - flight.y)).toBeLessThan(2)
  expect(flight.x).toBeGreaterThan(saved.x + saved.width)
  expect(flight.width).toBeGreaterThan(saved.width)
  expect(Math.abs(daily.y - recent.y)).toBeLessThan(2)
  expect(daily.y).toBeGreaterThan(flight.y + flight.height)
  expect(recent.x).toBeGreaterThan(daily.x + daily.width)

  // The first job leads across its card, with the others side by side beneath it.
  const jobs = page.getByRole('region', { name: 'In flight' }).getByRole('listitem')
  const [lead, second, third] = await Promise.all([0, 1, 2].map(async index => (await jobs.nth(index).boundingBox())!))
  expect(lead.width).toBeGreaterThan(second.width * 1.9)
  expect(Math.abs(second.y - third.y)).toBeLessThan(2)
  expect(second.y).toBeGreaterThan(lead.y + lead.height)
})

test('a full dashboard never scrolls sideways, down to the smallest phone and in the longest words', async ({ page }) => {
  await mockDashboard(page, {
    workersAvailable: true, workers: FLEET, jobs: THREE_JOBS, daily: MONTH,
    stats: { readyToReplace: 3, byLibrary: [{ libraryId: 1, libraryName: 'A library with a remarkably long name', bytesSaved: 10 ** 12 }] },
    failures: [{ category: 'SizeSaving', description: '', count: 120, samples: [] }, { category: 'Verification', description: '', count: 24, samples: [] }],
  })
  for (const locale of ['en', 'de', 'pl', 'ru']) {
    await page.addInitScript(code => localStorage.setItem('optimisarr:locale', code), locale)
    for (const width of [320, 390, 768, 1024, 1280]) {
      await page.setViewportSize({ width, height: 800 })
      await page.goto('/#/')
      await page.reload()
      await expect(page.locator('.dashboard-grid')).toBeVisible()
      await expect(page.locator('html')).toHaveAttribute('lang', locale)
      expect(await page.locator('main').evaluate(node => node.scrollWidth - node.clientWidth), `${locale} at ${width}px`).toBe(0)
    }
  }
})

test('speed and time left appear only once the encoder has reported them, and leave with the encode', async ({ page }) => {
  const fixture: Fixture = { queue: { runningJobs: 1 }, jobs: THREE_JOBS }
  await mockDashboard(page, fixture)
  const hub = await mockJobsHub(page)
  await page.goto('/#/')
  const flight = page.getByRole('region', { name: 'In flight' })
  await expect(flight.getByText('68%', { exact: true })).toBeVisible()
  // A job that has reported nothing shows no estimate of its own making.
  await expect(flight.locator('[data-flight-pace]')).toHaveCount(0)

  await hub.ready
  hub.progress({ jobId: 1, progress: 0.71, fps: 88, speed: 3.2, etaSeconds: 480 })
  await expect(flight.getByText('71%', { exact: true })).toBeVisible()
  await expect(flight.locator('[data-flight-pace]')).toHaveText('3.20× · ~8m left')

  fixture.jobs = [liveJob({ id: 1, mediaFileId: 1, mediaKind: 'Video', status: 'Verifying', progress: 0 })]
  hub()
  await expect(flight.getByRole('listitem')).toHaveCount(1)
  await expect(flight.locator('[data-stage-tone]')).toHaveText('Verifying media in container')
  await expect(flight.locator('[data-flight-pace]')).toHaveCount(0)
})

test('the words on a working card keep clear of the picture behind it', async ({ page }) => {
  await mockDashboard(page, { workersAvailable: true, workers: FLEET, jobs: THREE_JOBS })
  // The harshest picture a dark card can be given.
  await page.route('**/api/media/*/frames/*', route => route.fulfill({
    contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 9"><path fill="#fff" d="M0 0h16v9H0z"/></svg>' }))
  for (const width of [1280, 320]) {
    await page.setViewportSize({ width, height: 800 })
    await page.goto('/#/')
    const cards = page.getByRole('region', { name: 'In flight' }).getByRole('listitem')
    await expect(cards.locator('[data-film-backdrop] img')).toHaveCount(3)
    for (const card of await cards.all()) {
      const measured = await card.evaluate(element => {
        const own = element.getBoundingClientRect()
        const title = element.querySelector('h3')!.getBoundingClientRect()
        const foot = element.querySelector('.flight-foot')!
        const words = foot.firstElementChild!.getBoundingClientRect()
        const { left, right, bottom, top } = foot.getBoundingClientRect()
        return {
          // The tint is at full strength across the first 66% of the card.
          title: (title.right - own.left) / own.width,
          foot: [left - own.left, own.right - right, own.bottom - bottom],
          // The foot's fill is solid below its first 2rem, where its words begin.
          words: words.top - top,
          pills: [...element.querySelectorAll('.flight-pill')].map(pill => getComputedStyle(pill).backgroundColor),
        }
      })
      expect(measured.title).toBeLessThanOrEqual(0.67)
      for (const gap of measured.foot) expect(Math.abs(gap)).toBeLessThan(1)
      expect(measured.words).toBeGreaterThanOrEqual(32)
      for (const fill of measured.pills) expect(fill, 'a capsule is opaque').toMatch(/^rgb\(/)
    }
  }
})

test('originals and now share one scale, so the freed part is the saving', async ({ page }) => {
  await mockDashboard(page)
  await page.goto('/#/')
  const compare = page.locator('[data-savings-compare]')
  await expect(compare).toHaveText(/Originals\s*2\.3 TB\s*Now\s*1\.6 TB freed\s*639 GB/)
  const widths = await compare.evaluate(element => {
    const [originals, now] = [...element.querySelectorAll('.size-meter')]
    const width = (node: Element) => node.getBoundingClientRect().width
    return { originals: width(originals.firstElementChild!), kept: width(now.firstElementChild!), track: width(now), freed: width(now.querySelector('.size-meter-saved')!) }
  })
  expect(widths.originals).toBeCloseTo(widths.track, 0)
  expect(widths.kept / widths.track).toBeCloseTo(685_900_104_487 / 2_489_056_686_785, 1)
  expect(widths.kept + widths.freed).toBeGreaterThan(widths.track - 4)
  // Stripes and system colours are no ground for words; the figure is at the head of the card too.
  const freed = compare.locator('.size-meter-freed')
  await expect(freed).toBeVisible()
  await page.emulateMedia({ forcedColors: 'active' })
  await expect(freed).toBeHidden()
})

test('a recent result shows its sizes and age in full in the narrowest card a laptop gives it', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 })
  await mockDashboard(page, {
    results: [{ jobId: 1, mediaFileId: 1, relativePath: 'TV/Harborlight/Harborlight - S02E07 - The Long Tide WEBDL-1080p.mkv', libraryId: 1, libraryName: 'TV', sourceSizeBytes: 1_932_735_283, outputSizeBytes: 566_231_040, vmafHarmonicMean: 95, videoEncoder: 'libx265', workerName: null, finishedAt: new Date(Date.now() - 12 * 60_000).toISOString() }],
  })
  await page.goto('/#/')
  const recent = page.getByRole('region', { name: 'Recent results', exact: true })
  const row = recent.getByRole('row').filter({ has: page.locator('time') }).first()
  for (const text of [row.getByText('→'), row.locator('time')]) {
    await expect(text).toBeVisible()
    expect(await text.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
  }
  // The column names are there for a screen reader and take no room.
  await expect(recent.getByRole('columnheader', { name: 'Title' })).toBeAttached()
  expect((await recent.locator('thead').boundingBox())!.height).toBeLessThan(2)
})

const PANELS = ['Total space saved', 'In flight', 'Fleet', 'Saved per day', 'Recent results']

for (const viewport of [{ width: 1280, height: 800 }, { width: 390, height: 844 }]) {
  test(`every panel explains itself a tap away, inside the window, at ${viewport.width}px`, async ({ page }) => {
    await page.setViewportSize(viewport)
    await mockDashboard(page, { workersAvailable: true, queue: { runningJobs: 1 }, jobs: [liveJob()] })
    await page.goto('/#/')
    await expect(page.getByRole('region', { name: 'Total space saved' })).toBeVisible()

    for (const name of PANELS) {
      const panel = page.getByRole('region', { name, exact: true })
      const help = panel.getByRole('button', { name: `About: ${name}`, exact: true })
      await help.scrollIntoViewIfNeeded()
      await help.click()
      const tip = page.locator(`[id="${await help.getAttribute('aria-describedby')}"]`)
      await expect(tip).toBeVisible()
      await expect(help).toHaveAccessibleDescription(/\w{4,}/)
      // Drawn over the card, never cut by it, and wholly inside the window.
      const box = (await tip.boundingBox())!
      expect(box.x).toBeGreaterThanOrEqual(0)
      expect(box.y).toBeGreaterThanOrEqual(0)
      expect(box.x + box.width).toBeLessThanOrEqual(viewport.width)
      expect(box.y + box.height).toBeLessThanOrEqual(viewport.height)
      const covering = await tip.evaluate((element) => {
        const rect = element.getBoundingClientRect()
        const hit = document.elementFromPoint(rect.left + rect.width / 2, rect.top + Math.min(rect.height / 2, 20))
        return element.contains(hit)
      })
      expect(covering, `${name} help is on top`).toBe(true)

      await page.keyboard.press('Escape')
      await page.mouse.move(0, 0)
      await expect(tip).toBeHidden()
    }
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0)
  })
}

test('panel help says what the grey and coloured parts of each bar mean', async ({ page }) => {
  await mockDashboard(page, { workersAvailable: true })
  await page.goto('/#/')
  const described = async (name: string) => {
    const help = page.getByRole('region', { name, exact: true }).getByRole('button', { name: `About: ${name}`, exact: true })
    const id = await help.getAttribute('aria-describedby')
    return page.locator(`[id="${id}"]`).textContent()
  }
  expect(await described('Total space saved')).toMatch(/grey is space still used on disk and colour is space freed/)
  expect(await described('In flight')).toMatch(/colour is done, grey is still to do/)
  expect(await described('Fleet')).toMatch(/grey segments are spare/)
  expect(await described('Recent results')).toMatch(/grey is the new file's size and colour is the space saved/)
  // The bars' key is on screen too, not only behind a button.
  await expect(page.locator('[data-savings-legend]')).toHaveText(/On disk\s*Freed/)
})

test('a second tap on a touch screen closes the help it opened', async ({ browser }) => {
  const context = await browser.newContext({ viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true })
  const page = await context.newPage()
  await mockDashboard(page)
  await page.goto('/#/')
  const panel = page.getByRole('region', { name: 'Total space saved' })
  const help = panel.getByRole('button', { name: 'About: Total space saved', exact: true })
  const tip = page.locator(`[id="${await help.getAttribute('aria-describedby')}"]`)
  await help.tap()
  await expect(tip).toBeVisible()
  await help.tap()
  await expect(tip).toBeHidden()
  await context.close()
})

test('pointing at a bar says what its parts are, with its own figures', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 })
  const workers = [{
    id: 1, name: 'Studio Mac', operatingSystem: 'macOS', online: true, revokedAt: null, drainRequestedAt: null,
    cpuBusyFraction: 0.62, gpuBusyFraction: null, freeScratchBytes: 400e9, activeJobs: [], lastProblem: null, lastProblemAt: null, lastSeenAt: null,
  }]
  await mockDashboard(page, {
    workersAvailable: true,
    workers,
    queue: { runningJobs: 1 },
    jobs: [liveJob()],
    results: [{ jobId: 1, mediaFileId: 1, relativePath: 'Films/Lumen Coast (2024)/Lumen Coast.mkv', libraryId: 1, libraryName: 'Films', sourceSizeBytes: 20 * 2 ** 30, outputSizeBytes: 8 * 2 ** 30, vmafHarmonicMean: 95, videoEncoder: 'libx265', workerName: null, finishedAt: new Date().toISOString() }],
  })
  await page.goto('/#/')
  const hint = page.locator('.bar-hint')

  await page.locator('[data-savings-compare] [data-size-meter]').hover()
  await expect(hint).toBeVisible()
  await expect(hint).toHaveText('639 GB kept (grey) · 1.6 TB saved (colour), from 2.3 TB')

  await page.locator('.flight-foot').hover()
  await expect(hint).toHaveText(/^68% done \(colour\) · 32% to go \(grey\)/)

  const mac = page.locator('[data-fleet-machine]').filter({ hasText: 'Studio Mac' })
  await mac.getByText('62%', { exact: true }).hover()
  await expect(hint).toHaveText('CPU 62% busy (lit) · 38% spare (grey)')
  await mac.getByText('Unknown', { exact: true }).locator('..').hover()
  await expect(hint).toHaveText('GPU: this machine does not report it')

  const recent = page.getByRole('region', { name: 'Recent results', exact: true })
  await recent.locator('[data-size-meter]').first().hover()
  await expect(hint).toHaveText('8.0 GB kept (grey) · 12 GB saved (colour), from 20 GB')
  // Kept inside the window, and gone once the pointer leaves the bar.
  const box = (await hint.boundingBox())!
  expect(box.x + box.width).toBeLessThanOrEqual(1280)
  await page.mouse.move(0, 0)
  await expect(hint).toBeHidden()
})
