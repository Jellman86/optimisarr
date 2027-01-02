import { expect, test, type Locator, type Page, type Route } from '@playwright/test'
import AxeBuilder from '@axe-core/playwright'

const library = {
  id: 1, name: 'Films', path: '/media/films', mediaType: 'Tv', ruleProfile: 'ConservativeHevc',
  enabled: true, priority: 0, minFileSizeBytes: null, maxHeight: null,
  reencodeSameCodecAboveBytes: null, skipEfficientSources: true, targetVideoCodec: null,
  targetContainer: null, hdrHandling: null, optimiseDolbyVision: false, excludePaths: null,
  qualityCrf: null, encoderPreset: null, audioTargetCodec: null, audioBitrateKbps: null,
  videoAudioCodec: null, videoAudioBitrateKbps: null, downmixToStereo: false,
  normalizeOpusChannelLayout: true,
  keepAudioLanguages: null, keepSubtitleLanguages: null, reencodeLossyAudio: false,
  targetImageFormat: null, imageQuality: null, reencodeLossyImages: false,
  imageDownscaleMode: 'None', imageDownscaleValue: 0, moveOnComplete: false,
  targetFolder: null, moveOverwrite: false, minVmafHarmonicMean: null, minVmafMin: null,
  vmafQualityGateEnabled: false, minVmafCatastrophicMin: null, clipVmafEnabled: null,
  vmafFrameSubsample: null, durationTolerancePercent: 1, requireAudioRetained: true,
  requireSubtitlesRetained: false, requireSizeReduction: true,
  minimumSizeSavingPercent: null, maximumSizeSavingPercent: null,
  audioLoudnessGateEnabled: false, maxLoudnessDriftLufs: 1,
  audioClippingGateEnabled: false, maxTruePeakDbtp: 0,
  imageQualityGateEnabled: true, minimumImageSsim: 0.95, imageMetadataGateEnabled: true,
  autoEnqueueEnabled: false, autoEnqueueWindowStart: '00:00',
  autoEnqueueWindowEnd: '00:00', autoReplace: false, videoQualityStrategy: 'Fixed',
  lastAutoEnqueueAt: null, fileCount: 1,
}

const SKIP_EFFICIENT = /^Skip video that is already small/

async function mockLibraries(page: Page, configuredLibrary = library, superResolutionOn = false, extraOptions: Record<string, unknown> = {}) {
  let currentLibrary = { ...configuredLibrary }
  const { settings: settingOverrides, ...optionOverrides } = extraOptions
  await page.route('**/api/**', async (route: Route) => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/auth/status') return json(route, { required: false })
    if (path === '/api/setup') return json(route, { version: 1, completedStep: 5, currentStep: 5, stepCount: 5, completed: true })
    if (path === '/api/libraries') return json(route, [currentLibrary])
    if (path === '/api/settings') return json(route, {
      remoteWorkersAvailable: false, remoteWorkersEnabled: false,
      dryRunMode: false, replacementQuarantineRetentionDays: 30,
      superResolution: { enabled: superResolutionOn, preset: 'mixed', scale: 2, noiseLevel: 1, device: 'auto', binaryPath: '', modelsPath: '' },
      ...(settingOverrides as Record<string, unknown> | undefined),
    })
    if (path === '/api/fs/browse') {
      const folder = new URL(route.request().url()).searchParams.get('path') || '/'
      return json(route, folder === '/'
        ? { path: '/', parent: null, directories: [{ name: 'media', path: '/media' }, { name: 'optimised', path: '/optimised' }] }
        : folder === '/media'
          ? { path: '/media', parent: '/', directories: [{ name: 'films', path: '/media/films' }] }
          : { path: folder, parent: '/', directories: [] })
    }
    // The same answers the server gives: a folder inside the library is refused by name.
    if (path === '/api/libraries/target-folder-check') {
      const folder = String(route.request().postDataJSON().path)
      return json(route, folder.startsWith('/media/films')
        ? { path: folder, allowed: false, reason: 'insideLibrary', libraryName: 'Films', message: 'inside', availableBytes: null }
        : folder.startsWith('/unmounted')
          ? { path: folder, allowed: false, reason: 'missing', libraryName: null, message: 'missing', availableBytes: null }
          : { path: folder, allowed: true, reason: 'none', libraryName: null, message: 'ok', availableBytes: 1_500_000_000_000 })
    }
    if (path === '/api/library-options') return json(route, {
      mediaTypes: ['Film', 'TV', 'Music', 'Photo', 'Other'],
      ruleProfiles: ['CompatibilityH264', 'ConservativeHevc', 'ExperimentalAv1', 'ScottsSettings', 'RemuxCleanup', 'TrackCleanup'],
      ruleProfileSpecs: [
        { profile: 'CompatibilityH264', codec: 'h264', container: 'mp4', crf: 20, hdrHandling: 'Exclude', videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 209_715_200, skipsEfficientSources: true },
        { profile: 'ConservativeHevc', codec: 'hevc', container: 'mp4', crf: 24, hdrHandling: 'Exclude', videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 209_715_200, skipsEfficientSources: true },
        { profile: 'ExperimentalAv1', codec: 'av1', container: 'mkv', crf: 30, hdrHandling: 'Preserve', videoAudioCodec: null, videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 209_715_200, skipsEfficientSources: false },
        { profile: 'ScottsSettings', codec: 'hevc', container: 'mp4', crf: 24, hdrHandling: 'TonemapToSdr', videoAudioCodec: 'aac', videoAudioBitrateKbps: 96, audioTargetCodec: 'aac', audioBitrateKbps: 96, downmixToStereo: true, minFileSizeBytes: 209_715_200, skipsEfficientSources: true },
        { profile: 'RemuxCleanup', codec: null, container: 'mkv', crf: null, hdrHandling: 'Preserve', videoAudioCodec: null, videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 0, skipsEfficientSources: false },
        { profile: 'TrackCleanup', codec: null, container: null, crf: null, hdrHandling: 'Preserve', videoAudioCodec: null, videoAudioBitrateKbps: 160, downmixToStereo: false, minFileSizeBytes: 0, skipsEfficientSources: false },
      ],
      hdrHandlings: ['Exclude', 'Preserve', 'TonemapToSdr'],
      videoCodecs: ['h264', 'hevc', 'av1'], containers: ['mp4', 'mkv'],
      encoderPresets: ['quick', 'balanced', 'efficient'], legacyEncoderPresets: ['veryslow'],
      imageFormats: ['webp'],
      ...optionOverrides,
    })
    if (path === '/api/candidates/summary') return json(route, [{ libraryId: 1, eligible: 0, skipped: 1 }])
    if (path === '/api/candidates' || path === '/api/exclusions') return json(route, [])
    if (path === '/api/libraries/1/access') return json(route, {
      path: configuredLibrary.path, exists: true, readable: true, writable: true, ok: true,
      message: 'ready', issue: 'none', fileSystemId: 'dev', mountId: '1', mountPoint: '/',
      fileSystemType: 'ext4', availableBytes: 100_000_000_000, totalBytes: 200_000_000_000,
      atomicWithWork: true, atomicWithQuarantine: true,
    })
    if (path === '/api/libraries/1' && route.request().method() === 'PUT') {
      currentLibrary = { ...currentLibrary, ...route.request().postDataJSON() }
      return json(route, currentLibrary)
    }
    return route.fulfill({ status: 404, contentType: 'application/json', body: '{}' })
  })
}

function json(route: Route, body: unknown) {
  return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
}

test('library cards and overview open exact-copy review with that library selected', async ({ page }) => {
  await mockLibraries(page)
  const scanPosts: string[] = []
  await page.route('**/api/libraries/1/duplicates', route => {
    if (route.request().method() === 'POST') scanPosts.push(route.request().method())
    return json(route, { libraryId: 1, status: 'NotStarted', result: null, error: null,
      progress: { checked: 0, skipped: 0, total: 0, bytesRead: 0 } })
  })
  await page.goto('/#/libraries')
  await page.locator('[data-library-card="1"]').getByRole('link', { name: 'Find duplicates', exact: true }).click()
  await expect(page).toHaveURL(/#\/libraries\/1\/duplicates$/)
  await expect(page.getByLabel('Library', { exact: true })).toHaveValue('1')
  await page.getByRole('link', { name: 'Films', exact: true }).click()
  await expect(page).toHaveURL(/#\/libraries\/1\/configure$/)
  await page.getByRole('button', { name: 'Find duplicates', exact: true }).click()
  await expect(page).toHaveURL(/#\/libraries\/1\/duplicates$/)
  await page.reload()
  await expect(page.getByLabel('Library', { exact: true })).toHaveValue('1')
  expect(scanPosts).toEqual([])
})

const filesChoice = (page: Page, name: 'ask' | 'auto' | 'elsewhere') => page.getByRole('radio', {
  name: {
    ask: 'Replace the original after I press Replace',
    auto: 'Replace the original automatically',
    elsewhere: 'Save optimised files in another folder',
  }[name],
  exact: true,
})

for (const mediaType of ['Film', 'TV', 'Music', 'Photo', 'Other']) {
  test(`${mediaType} replacing automatically needs risk acknowledgement and confirmation before saving`, async ({ page }) => {
    await mockLibraries(page, { ...library, mediaType })
    await page.goto('/#/libraries/1/configure/automate')
    const setting = filesChoice(page, 'auto')
    await expect(filesChoice(page, 'ask')).toBeChecked()
    await expect(setting).not.toBeChecked()
    await expect(page.getByText(/asks you to confirm first, and explains the risk/)).toBeVisible()
    await setting.click()
    const dialog = page.getByRole('dialog', { name: 'Do you really, really mean it?' })
    await expect(dialog).toBeVisible()
    await expect(setting).not.toBeChecked()
    await expect(dialog.getByText(/Misconfigured settings can leave you with broken files/)).toBeVisible()
    await expect(dialog.getByText(/Originals stay in Quarantine/)).toBeVisible()
    const enable = dialog.getByRole('button', { name: 'Yes, really. Replace automatically' })
    await expect(enable).toBeDisabled()
    await expect(dialog.getByRole('button', { name: 'Keep it off' })).toBeFocused()
    await page.keyboard.press('Escape')
    await expect(dialog).not.toBeVisible()
    await expect(setting).not.toBeChecked()
    await expect(filesChoice(page, 'ask')).toBeChecked()
    await expect(setting).toBeFocused()
    await setting.click()
    await expect(enable).toBeDisabled()
    await dialog.getByRole('checkbox', { name: 'I understand that incorrect settings can damage my media.' }).check()
    await enable.click()
    await expect(dialog).not.toBeVisible()
    await expect(setting).toBeChecked()
    const saved = page.waitForRequest(request => request.method() === 'PUT' && request.url().endsWith('/api/libraries/1'))
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    expect((await saved).postDataJSON()).toMatchObject({ autoReplace: true, moveOnComplete: false, mediaType })
  })
}

test('replacing automatically can be switched back to asking without confirmation and stays off', async ({ page }) => {
  await mockLibraries(page, { ...library, autoReplace: true })
  await page.goto('/#/libraries/1/configure/automate')
  await expect(filesChoice(page, 'auto')).toBeChecked()
  await filesChoice(page, 'ask').check()
  await expect(page.getByRole('dialog')).not.toBeVisible()
  const saved = page.waitForRequest(request => request.method() === 'PUT' && request.url().endsWith('/api/libraries/1'))
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ autoReplace: false, moveOnComplete: false })
  await expect(page.getByText('Updated library "Films".', { exact: true })).toBeVisible()
  await expect(page.locator('[data-library-workflow] fieldset[data-library-page]')).toBeEnabled()
  await expect(filesChoice(page, 'ask')).toBeChecked()
})

test('new libraries ask before replacing even when an existing library replaces automatically', async ({ page }) => {
  await mockLibraries(page, { ...library, autoReplace: true })
  await page.goto('/#/libraries/new/automate')
  await expect(page).toHaveURL(/#\/libraries\/new\/automate$/)
  await expect(filesChoice(page, 'ask')).toBeChecked()
})

test('what happens to files is one choice of three, and each says where both files end up', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/automate')
  const choice = page.locator('[data-files-choice]')
  await expect(choice.getByRole('radio')).toHaveCount(3)
  await expect(choice.getByText('A file that fails a check is never used. Your original stays exactly as it was.')).toBeVisible()
  await expect(choice.getByText(/Moves to Quarantine. It still uses its space and can be put back. After 30 days it is deleted. The space is freed and this can't be undone./)).toBeVisible()
  await expect(choice.getByText('Takes its place in your library, in the same folder.')).toBeVisible()
  await expect(choice.getByText(/one setting for every library, in Settings → Files & safety. Quarantine is not a backup./)).toBeVisible()
  await expect(choice.locator('[data-files-choice-dry-run]')).toHaveCount(0)

  await filesChoice(page, 'elsewhere').check()
  await expect(choice.getByText('Stays in your library. It is never moved or deleted, and nothing is sent to Quarantine.')).toBeVisible()
  await expect(choice.getByText('You end up with two files. Your library is not changed. You save no space.')).toBeVisible()
  await expect(choice.getByText('Plex, Jellyfin, Emby, Sonarr and Radarr are not told about the copies.')).toBeVisible()
  await expect(choice.getByText(/Moves to Quarantine/)).toHaveCount(0)
})

test('a library kept until approved and locked by dry-run says both beside the choice', async ({ page }) => {
  await mockLibraries(page, library, false, { settings: { dryRunMode: true, replacementQuarantineRetentionDays: 0 } })
  await page.goto('/#/libraries/1/configure/automate')
  const choice = page.locator('[data-files-choice]')
  await expect(choice.getByText(/It stays there until you approve it, so you free the space yourself./)).toBeVisible()
  await expect(choice.locator('[data-files-choice-dry-run]')).toContainText('Replacing is locked (dry-run) for every library.')
})

test('saving elsewhere needs a folder, refuses one inside a library with the reason, and saves an allowed one', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/automate')
  await filesChoice(page, 'elsewhere').check()
  const save = page.getByRole('button', { name: 'Save', exact: true })
  const folder = page.getByLabel('Folder for optimised files', { exact: true })
  await expect(page.getByText('Choose a folder before you save.').first()).toBeVisible()
  await expect(save).toBeDisabled()

  await page.getByRole('button', { name: 'Browse', exact: true }).click()
  const picker = page.getByRole('dialog', { name: 'Choose a folder' })
  await picker.getByRole('button', { name: 'media', exact: true }).click()
  await picker.getByRole('button', { name: 'films', exact: true }).click()
  await picker.getByRole('button', { name: 'Select folder', exact: true }).click()
  await expect(folder).toHaveValue('/media/films')
  await expect(page.locator('[data-target-folder-state="insideLibrary"]')).toContainText('This is inside the Films library. Optimisarr would find its own output on the next scan')
  await expect(folder).toHaveAttribute('aria-invalid', 'true')
  await expect(save).toBeDisabled()

  await page.getByRole('button', { name: 'Browse', exact: true }).click()
  await picker.getByRole('button', { name: 'Up one level', exact: true }).click()
  await picker.getByRole('button', { name: 'optimised', exact: true }).click()
  await picker.getByRole('button', { name: 'Select folder', exact: true }).click()
  await expect(page.locator('[data-target-folder-state="none"]')).toContainText('Not inside any library.')
  await expect(page.locator('[data-target-folder-state="none"]')).toContainText('Optimisarr can write here.')
  await expect(save).toBeEnabled()
  const saved = page.waitForRequest(request => request.method() === 'PUT' && request.url().endsWith('/api/libraries/1'))
  await save.click()
  expect((await saved).postDataJSON()).toMatchObject({ moveOnComplete: true, targetFolder: '/optimised', moveOverwrite: false, autoReplace: false })
})

test('a library saved with both switches on shows saving elsewhere, says so, and saves replace automatically off', async ({ page }) => {
  await mockLibraries(page, { ...library, autoReplace: true, moveOnComplete: true, targetFolder: '/optimised' })
  await page.goto('/#/libraries')
  await expect(page.locator('[data-library-card="1"]')).toContainText('saves to another folder')
  await expect(page.locator('[data-library-card="1"]')).not.toContainText('auto-replace')
  await page.goto('/#/libraries/1/configure/automate')
  await expect(filesChoice(page, 'elsewhere')).toBeChecked()
  await expect(filesChoice(page, 'auto')).not.toBeChecked()
  await expect(page.locator('[data-files-choice-both]')).toContainText('Saving in another folder won, so nothing was replaced.')
  await page.getByRole('checkbox', { name: /Overwrite a file that is already there/ }).check()
  const saved = page.waitForRequest(request => request.method() === 'PUT' && request.url().endsWith('/api/libraries/1'))
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ moveOnComplete: true, targetFolder: '/optimised', moveOverwrite: true, autoReplace: false })
  await expect(page.locator('[data-files-choice-both]')).toHaveCount(0)
})

test('the choice of three fits a phone without horizontal overflow', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 667 })
  await mockLibraries(page, { ...library, moveOnComplete: true, targetFolder: '/media/films/optimised' })
  await page.goto('/#/libraries/1/configure/automate')
  await expect(page.locator('[data-target-folder-state="insideLibrary"]')).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true)
  const accessibility = await new AxeBuilder({ page }).include('[data-files-choice]').analyze()
  expect(accessibility.violations).toEqual([])
})

test('the replace automatically confirmation fits a phone and stops pulsing with reduced motion', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 667 })
  await page.emulateMedia({ reducedMotion: 'reduce', colorScheme: 'dark' })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/automate')
  await filesChoice(page, 'auto').click()
  const dialog = page.getByRole('dialog', { name: 'Do you really, really mean it?' })
  await expect(dialog).toBeVisible()
  expect(await dialog.locator('[data-auto-accept-warning]').evaluate(element => getComputedStyle(element).animationName)).toBe('none')
  expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
  await expect(dialog.getByRole('button', { name: 'Keep it off' })).toBeVisible()
  await dialog.getByRole('button', { name: 'Keep it off' }).click()
  await expect(filesChoice(page, 'auto')).not.toBeChecked()
})

for (const [theme, viewport] of [
  ['light', { width: 1440, height: 900 }],
  ['dark', { width: 667, height: 375 }],
] as const) {
  test(`replace automatically ${theme} confirmation stays accessible and cancellation never saves`, async ({ page }, testInfo) => {
    await page.setViewportSize(viewport)
    await page.addInitScript(value => localStorage.setItem('optimisarr.theme', value), theme)
    await mockLibraries(page, { ...library, name: 'A long library name '.repeat(6) })
    const writes: string[] = []
    page.on('request', request => { if (request.method() === 'PUT') writes.push(request.url()) })
    await page.goto('/#/libraries/1/configure/automate')
    const setting = filesChoice(page, 'auto')
    await setting.click()
    const dialog = page.getByRole('dialog', { name: 'Do you really, really mean it?' })
    await expect(dialog).toBeVisible()
    const box = await dialog.boundingBox()
    expect(box).not.toBeNull()
    expect(box!.height).toBeLessThanOrEqual(viewport.height)
    expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
    const accessibility = await new AxeBuilder({ page }).include('dialog').analyze()
    expect(accessibility.violations).toEqual([])
    await page.screenshot({ path: testInfo.outputPath(`auto-accept-${theme}.png`), animations: 'disabled' })
    await dialog.getByRole('checkbox', { name: 'I understand that incorrect settings can damage my media.' }).check()
    await page.mouse.click(2, 2)
    await expect(dialog).not.toBeVisible()
    await expect(setting).not.toBeChecked()
    expect(writes).toEqual([])
    await setting.click()
    await expect(dialog.getByRole('button', { name: 'Yes, really. Replace automatically' })).toBeDisabled()
    await dialog.getByRole('button', { name: 'Keep it off' }).click()
    expect(writes).toEqual([])
  })
}

test('the library list leads with the count, one Scan button, and the rest in a menu', async ({ page }) => {
  await mockLibraries(page, { ...library, autoEnqueueEnabled: true, autoEnqueueWindowStart: '00:00', autoEnqueueWindowEnd: '09:00', autoReplace: true })
  await page.goto('/#/libraries')

  const card = page.locator('[data-library-card="1"]')
  await expect(card).toBeVisible()
  // The API serialises the media type as "Tv"; the badge must still read the translated label.
  await expect(card.getByText('TV', { exact: true })).toBeVisible()
  await expect(card.getByText('1', { exact: true })).toBeVisible()
  await expect(card.getByText('All already optimal')).toBeVisible()
  await expect(card.getByText('Auto-optimise 00:00–09:00 · auto-replace')).toBeVisible()
  await expect(card.getByText('access ok')).toHaveCount(0)

  // One default Scan button on the card; the secondary and destructive ones are one click away.
  // The only other button explains the skipped files behind the count.
  await expect(card.getByRole('button')).toHaveCount(3)
  await expect(card.getByRole('button', { name: /^About: / })).toHaveAccessibleDescription(/skipped: already optimal, excluded, or not yet eligible/)
  await expect(card.getByRole('button', { name: 'Scan' })).toBeVisible()
  await expect(card.getByRole('button', { name: 'Delete' })).toHaveCount(0)

  await card.getByRole('button', { name: 'More actions for Films' }).click()
  const menu = page.getByRole('menu', { name: 'More actions for Films' })
  await expect(menu.getByRole('menuitem')).toHaveText([/^\s*Enqueue\b/, 'Configure', 'Delete'])
  // What Enqueue does is on screen under its name, not in a hover-only title.
  const enqueue = menu.getByRole('menuitem', { name: 'Enqueue', exact: true })
  await expect(enqueue).toHaveAccessibleDescription("Queue this library's eligible files")
  await expect(enqueue.getByText("Queue this library's eligible files")).toBeVisible()
  await expect(enqueue).not.toHaveAttribute('title')
  await menu.getByRole('menuitem', { name: 'Configure' }).click()
  await expect(page).toHaveURL(/#\/libraries\/1\/configure$/)
})

test('Scan reports where inventory and jobs were kept during a storage outage', async ({ page }) => {
  await mockLibraries(page)
  await page.route('**/api/libraries/1/scan', route => json(route, {
    discovered: 1, added: 0, updated: 0, removed: 0, skippedUnsettled: 0,
    unavailableFolders: ['/media/films/share'],
  }))
  await page.goto('/#/libraries')

  await page.locator('[data-library-card="1"]').getByRole('button', { name: 'Scan' }).click()

  await expect(page.getByText(/Kept inventory and jobs for \/media\/films\/share/)).toBeVisible()
})

test('the library list says how many files are ready when some are', async ({ page }) => {
  await mockLibraries(page)
  await page.route('**/api/candidates/summary', (route) => json(route, [{ libraryId: 1, eligible: 12, skipped: 3 }]))
  await page.goto('/#/libraries')

  const card = page.locator('[data-library-card="1"]')
  await expect(card.getByText('12 ready to optimise')).toBeVisible()
  await expect(card.getByText('All already optimal')).toHaveCount(0)
})

test('the library list keeps one accent fill, for Add library, and its summaries in ink', async ({ page }) => {
  await mockLibraries(page, { ...library, lastAutoEnqueueAt: '2026-07-23T11:00:00Z' })
  await page.route('**/api/candidates/summary', (route) => json(route, [{ libraryId: 1, eligible: 12, skipped: 3 }]))
  await page.goto('/#/libraries')

  const card = page.locator('[data-library-card="1"]')
  await expect(card.getByText('12 ready to optimise')).toBeVisible()
  // Scan advances one library; adding a library is the page's single primary action.
  await expect(page.locator('main .btn-primary')).toHaveCount(1)
  await expect(page.locator('main .btn-primary')).toHaveText('Add library')
  const scan = card.getByRole('button', { name: 'Scan' })
  await expect(scan).toHaveClass(/(^|\s)btn(\s|$)/)
  await expect(scan).not.toHaveClass(/btn-primary/)
  // The count is a fact, not a link, so it never wears the clickable blue.
  const ready = card.locator('[data-library-ready]')
  await expect(ready).not.toHaveClass(/text-accent/)
  expect(await ready.evaluate((element) => element.closest('a, button'))).toBeNull()
  const run = card.locator('time')
  await expect(run).toHaveAttribute('datetime', '2026-07-23T11:00:00Z')
  await expect(run).toHaveAttribute('title', /2026/)
})

test('a library with nothing waiting says so beside the ok mark', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries')
  const optimal = page.locator('[data-library-card="1"] [data-library-optimal]')
  await expect(optimal).toHaveText('All already optimal')
  await expect(optimal.locator('[data-ok-mark]')).toHaveCount(1)
  await expect(optimal).not.toHaveClass(/text-accent/)
})

test('an empty library list offers Add library once, in the empty state', async ({ page }) => {
  await mockLibraries(page)
  await page.route('**/api/libraries', (route) => json(route, []))
  await page.goto('/#/libraries')
  await expect(page.getByText('No libraries yet')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Add library' })).toHaveCount(1)
  await expect(page.locator('main .btn-primary')).toHaveCount(1)
  await page.getByRole('button', { name: 'Add library' }).click()
  await expect(page).toHaveURL(/#\/libraries\/new$/)
})

test('loading and failed library fetches do not flash a false empty state', async ({ page }) => {
  await mockLibraries(page)
  let releaseLoad = () => {}
  let requested = false
  await page.route('**/api/libraries', async (route) => {
    await new Promise<void>((resolve) => { releaseLoad = resolve; requested = true })
    await route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: 'Database offline' }) })
  })
  await page.goto('/#/libraries')
  // The page arrives after its route; hold the list's own load until the page is asking for it.
  await expect(page.getByRole('heading', { name: 'Libraries', level: 1 })).toBeVisible()
  await expect.poll(() => requested).toBe(true)
  await expect(page.getByRole('status')).toContainText('Loading')
  await expect(page.getByText('No libraries yet')).toHaveCount(0)
  releaseLoad()
  await expect(page.getByText('Database offline')).toBeVisible()
  await expect(page.getByText('No libraries yet')).toHaveCount(0)
})

test('excluded files show when they were excluded as a humane date with the exact time on hover', async ({ page }) => {
  await mockLibraries(page)
  await page.route('**/api/exclusions*', (route) => json(route, [{
    id: 7, path: '/media/films/a.mkv', libraryId: 1, relativePath: 'a.mkv', reason: null, source: 'Manual', createdAt: '2026-07-23T11:00:00Z',
  }]))
  await page.goto('/#/libraries/1/configure/files')
  await page.getByRole('button', { name: /Excluded \(/ }).click()
  await expect(page.getByText('a.mkv', { exact: true })).toBeVisible()
  const excludedAt = page.locator('time[datetime="2026-07-23T11:00:00Z"]')
  await expect(excludedAt).toBeVisible()
  await expect(excludedAt).toHaveAttribute('title', /2026/)
})

test('the library list stacks on a phone without horizontal overflow', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await mockLibraries(page)
  await page.goto('/#/libraries')
  await page.locator('[data-library-card="1"]').waitFor()

  const fit = await page.locator('main').evaluate((main) => ({
    scrollWidth: main.scrollWidth,
    clientWidth: main.clientWidth,
  }))
  expect(fit.scrollWidth).toBeLessThanOrEqual(fit.clientWidth)
})

const pageTab = (page: Page, name: string) => page.getByRole('navigation', { name: 'Library settings pages' }).getByRole('button', { name, exact: true })
const savedRequest = (page: Page) => page.waitForRequest(request => request.method() === 'PUT' && request.url().endsWith('/api/libraries/1'))
const row = (page: Page, label: string) => page.locator(`[data-setting-row="${label}"]`)

test('the overview says what the library does in sentences, with a tag for anything it removes', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'TV', keepAudioLanguages: 'eng', targetContainer: 'source', minFileSizeBytes: 209_715_200,
    vmafQualityGateEnabled: true, minVmafHarmonicMean: 93, minVmafMin: 80, minVmafCatastrophicMin: 50, videoQualityStrategy: 'AdaptiveVmaf' })
  await page.route('**/api/candidates/summary', (route) => json(route, [{ libraryId: 1, eligible: 12, skipped: 3 }]))
  await page.goto('/#/libraries/1/configure')
  const summary = page.locator('[data-library-summary]')
  await expect(summary.getByRole('heading', { name: 'What this library does' })).toBeVisible()
  await expect(summary.locator('[data-summary-line]')).toHaveCount(5)
  await expect(summary.locator('[data-summary-line="files"]')).toContainText('Only video files over 200 MB. Skips files already in HEVC (H.265)')
  await expect(summary.locator('[data-summary-line="files"] [data-summary-detail]')).toHaveText('12 picked · 3 skipped, each with its reason in Candidates')
  await expect(summary.locator('[data-summary-line="video"]')).toContainText('Each file gets the smallest size that still scores 93 (Visually lossless) against the original.')
  await expect(summary.locator('[data-summary-line="video"] [data-summary-tag="warn"]')).toHaveText(['Renames some files'])
  await expect(summary.locator('[data-summary-line="audio"] [data-summary-tag="warn"]')).toHaveText('Removes tracks')
  await expect(summary.locator('[data-summary-line="checks"]')).toContainText('A new file must play from start to end, be the same length')
  await expect(summary.locator('[data-summary-line="schedule"]')).toContainText('You queue files yourself. A file that passes waits for you, then replaces the original. Originals stay in Quarantine for 30 days, then they are deleted.')
  await expect(summary.locator('[data-summary-line="schedule"] [data-summary-tag="warn"]')).toHaveText('Deletes originals after 30 days')
  await expect(page.locator('[data-library-facts]')).toHaveText('/media/films · 1 file · 12 can be optimised')
  const accessibility = await new AxeBuilder({ page }).include('[data-library-summary]').analyze()
  expect(accessibility.violations).toEqual([])
})

test('Edit on a summary line opens the page with every control for it, and the summary follows unsaved edits', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure')
  await page.getByRole('button', { name: 'Edit Video', exact: true }).click()
  await expect(page).toHaveURL(/\/configure\/video$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Video')
  await page.getByRole('checkbox', { name: 'Remove black bars', exact: true }).check()
  await expect(row(page, 'Remove black bars').locator('[data-setting-tag]')).toHaveText('Changes the picture')
  await pageTab(page, 'Overview').click()
  const video = page.locator('[data-summary-line="video"]')
  await expect(video).toContainText('Removes black bars.')
  await expect(video.locator('[data-summary-tag="warn"]').first()).toHaveText('Changes the picture')
  await expect(page.locator('[data-summary-unsaved]')).toHaveText('Includes changes you have not saved yet.')
  // The counts describe the saved rules, so they step aside while something is unsaved.
  await expect(page.locator('[data-summary-line="files"] [data-summary-detail]')).toHaveCount(0)
})

test('unsaved edits disable Scan and the overview says so beside it, not in a hover title', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  await page.getByRole('checkbox', { name: 'Remove black bars', exact: true }).check()
  await pageTab(page, 'Overview').click()
  const scan = page.getByRole('button', { name: 'Scan', exact: true })
  await expect(scan).toBeDisabled()
  await expect(scan).not.toHaveAttribute('title')
  await expect(page.locator('[data-scan-unsaved]')).toHaveText('Save changes first')
  await expect(scan).toHaveAccessibleDescription('Save changes first')
  await expect(page.locator('[data-duplicates-unsaved]')).toHaveText('Save changes first')
})

test('a film library has an overview and five pages, a music library has no Video page and a photo library has Images', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure')
  const tabs = page.getByRole('navigation', { name: 'Library settings pages' }).getByRole('button')
  await expect(tabs).toHaveText(['Overview', 'Which files', 'Video', 'Audio & subtitles', 'Checks', 'Schedule & replace'])
  await expect(pageTab(page, 'Overview')).toHaveAttribute('aria-current', 'page')
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Media type', { exact: true }).selectOption('Music')
  await expect(tabs).toHaveText(['Overview', 'Which files', 'Audio', 'Checks', 'Schedule & replace'])
  await page.getByLabel('Media type', { exact: true }).selectOption('Photo')
  await expect(tabs).toHaveText(['Overview', 'Which files', 'Images', 'Checks', 'Schedule & replace'])
  await page.getByLabel('Media type', { exact: true }).selectOption('Other')
  await expect(tabs).toHaveText(['Overview', 'Which files', 'Video', 'Audio & subtitles', 'Images', 'Checks', 'Schedule & replace'])
  // Nothing is called Advanced, on any page.
  for (const name of ['Which files', 'Video', 'Audio & subtitles', 'Images', 'Checks', 'Schedule & replace']) {
    await pageTab(page, name).click()
    await expect(page.locator('[data-library-workflow]').getByText(/Advanced/)).toHaveCount(0)
  }
})

test('pages preserve drafts across the page list, the breadcrumb and browser history', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure')
  await pageTab(page, 'Which files').click()
  await expect(page.getByLabel('Media type', { exact: true })).toHaveValue('TV')
  await page.getByLabel('Name', { exact: true }).fill('Film archive')
  await pageTab(page, 'Video').click()
  await page.getByLabel('Encoder effort', { exact: true }).selectOption('efficient')
  await page.goBack()
  await expect(page).toHaveURL(/\/configure\/files$/)
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Film archive' }).click()
  await expect(page).toHaveURL(/\/configure$/)
  await pageTab(page, 'Which files').click()
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Film archive')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ name: 'Film archive', encoderPreset: 'efficient' })
})

test('bookmarks to the rooms the editor used to have land on the page that took them in', async ({ page }) => {
  await mockLibraries(page)
  for (const [room, heading] of [
    ['source/advanced', 'Which files'], ['encode', 'Video'], ['encode/quality', 'Video'], ['encode/video/advanced', 'Video'],
    ['encode/audio/advanced', 'Audio & subtitles'], ['verify/advanced', 'Checks'], ['automate', 'Schedule & replace'],
  ]) {
    await page.goto(`/#/libraries/1/configure/${room}`)
    await expect(page.getByRole('heading', { level: 1 }), room).toHaveText(heading)
  }
  // A page this kind of library does not have shows the one it does.
  await page.goto('/#/libraries/1/configure/encode/images')
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Video')
})

test('unknown bookmarked pages return to the overview instead of rendering an empty editor', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/constructor')
  await expect(page.locator('[data-library-summary]')).toBeVisible()
  await expect(page.getByRole('heading', { name: 'Films', exact: true, level: 1 })).toBeVisible()
})

test('track cleanup keeps the language choices and leaves out the encoder pages', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.getByRole('group', { name: 'What to do' }).getByRole('radio')).toHaveCount(3)
  await page.getByRole('radio', { name: /Only remove unwanted audio\/subtitle languages/ }).check()
  await expect(page.getByRole('radio', { name: /Re-encode video/ })).not.toBeChecked()
  await expect(page.locator('#lib-vmaf-policy')).toHaveCount(0)
  await expect(page.locator('#lib-codec')).toHaveCount(0)
  await expect(page.getByText('This only removes tracks. Set the languages to keep, or every file is skipped.')).toBeVisible()
  await page.locator('.callout').getByRole('button', { name: 'Audio & subtitles', exact: true }).click()
  await expect(page.getByLabel('Keep audio languages', { exact: true })).toBeVisible()
  await expect(page.getByLabel('Keep subtitle languages', { exact: true })).toBeVisible()
  await expect(page.locator('#lib-video-audio-codec')).toHaveCount(0)
  await pageTab(page, 'Which files').click()
  await expect(page.locator('#lib-minsize')).toHaveCount(0)
  await page.getByLabel('Media type', { exact: true }).selectOption('Music')
  await expect(pageTab(page, 'Video')).toHaveCount(0)
})

test('new video libraries pick the smallest file that meets the target, with one named target', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/new/video')
  await expect(page.getByLabel('How quality is chosen', { exact: true })).toHaveValue('target')
  await expect(page.getByLabel('How quality is chosen', { exact: true }).locator('option')).toHaveText([
    'Smallest that meets the target', 'One setting, then checked', 'One setting, not checked'])
  await expect(page.locator('#lib-vmaf-policy')).toHaveValue('lossless')
  await expect(page.locator('#lib-vmaf-policy').locator('option')).toHaveText([
    'Space-saver · 80', 'Balanced · 85', 'High · 90', 'Visually lossless · 93', 'Archival · 96', 'Custom'])
  await expect(page.locator('[data-vmaf-floors]')).toHaveText('Whole file 93 Weakest scenes 80 Worst frame 50')
  await expect(row(page, 'How quality is chosen').locator('[data-setting-tag]')).toHaveText('Experimental')
  await expect(page.getByRole('group', { name: 'Preset' }).getByRole('button', { pressed: true })).toHaveCount(1)
})

test('the AV1 preset tries files that are already small, and the switch says so', async ({ page }) => {
  await mockLibraries(page, { ...library, ruleProfile: 'ExperimentalAv1', skipEfficientSources: true })
  await page.goto('/#/libraries/1/configure/files')
  const skip = page.getByRole('checkbox', { name: SKIP_EFFICIENT })
  await expect(skip).toBeDisabled()
  await expect(row(page, 'Skip video that is already small').locator('[data-setting-reason]')).toHaveText('The AV1 preset tries these files anyway.')
  await pageTab(page, 'Overview').click()
  await expect(page.getByText('already small for their picture')).toHaveCount(0)
})

test('how quality is chosen is one control: the target, a checked fixed setting, or no picture check', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const how = page.getByLabel('How quality is chosen', { exact: true })
  const target = page.locator('#lib-vmaf-policy')
  const sampling = page.locator('#lib-vmaf-sampling')
  // This library was saved with a fixed setting and no VMAF gate.
  await expect(how).toHaveValue('fixed-unchecked')
  await expect(target).toBeDisabled()
  await expect(sampling).toBeDisabled()
  await expect(row(page, 'Quality target').locator('[data-setting-reason]')).toHaveText('Not used. This library does not check the picture.')
  const unchecked = page.locator('[data-quality-unchecked]')
  await expect(unchecked).toHaveText('Nothing compares the picture with the original, so a file can pass and still look worse.')

  await how.selectOption('target')
  await expect(unchecked).toHaveCount(0)
  await expect(target).toBeEnabled()
  await expect(target).toHaveValue('lossless')
  await expect(sampling).toHaveValue('samples')
  await expect(row(page, 'How quality is chosen').getByRole('button', { name: 'More about this', exact: true })).toBeVisible()
  await target.selectOption('high')
  await sampling.selectOption('full-3')
  let saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ videoQualityStrategy: 'AdaptiveVmaf', vmafQualityGateEnabled: true,
    minVmafHarmonicMean: 90, minVmafMin: 75, minVmafCatastrophicMin: 45, clipVmafEnabled: false, vmafFrameSubsample: 3 })

  await how.selectOption('fixed-checked')
  saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ videoQualityStrategy: 'Fixed', vmafQualityGateEnabled: true, minVmafHarmonicMean: 90 })

  await how.selectOption('fixed-unchecked')
  saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ videoQualityStrategy: 'Fixed', vmafQualityGateEnabled: false, minVmafHarmonicMean: null })
})

test('custom quality numbers are edited in place and a saved sampling pair outside the three choices is kept', async ({ page }) => {
  await mockLibraries(page, { ...library, vmafQualityGateEnabled: true, minVmafHarmonicMean: 91, minVmafMin: 78, minVmafCatastrophicMin: 44,
    clipVmafEnabled: true, vmafFrameSubsample: 5 })
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#lib-vmaf-policy')).toHaveValue('custom')
  await expect(page.getByLabel('Whole file', { exact: true })).toHaveValue('91')
  await expect(page.locator('#lib-vmaf-sampling')).toHaveValue('custom')
  await expect(page.locator('#lib-vmaf-sampling option:checked')).toHaveText('Custom (three samples, every 5 frames)')
  await page.getByLabel('Weakest scenes', { exact: true }).fill('95')
  await expect(page.locator('#lib-vmaf-error')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  await pageTab(page, 'Checks').click()
  await page.getByRole('alert').getByRole('button').click()
  await expect(page).toHaveURL(/\/configure\/video$/)
  await page.getByLabel('Weakest scenes', { exact: true }).fill('80')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ minVmafMin: 80, clipVmafEnabled: true, vmafFrameSubsample: 5 })
})

test("choosing a preset fills in its whole bundle, and switching away from Scott's restores the next one's", async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const presets = page.getByRole('group', { name: 'Preset' })
  await presets.getByRole('button', { name: /Scott's/ }).click()
  await expect(page.getByText(/HEVC, with HDR converted to SDR and audio as AAC 96 kb\/s stereo/)).toBeVisible()
  await expect(page.locator('#lib-hdr')).toHaveValue('TonemapToSdr')
  await expect(row(page, 'HDR files').locator('[data-setting-tag]')).toHaveText('Changes the picture')
  await pageTab(page, 'Audio & subtitles').click()
  await expect(page.locator('#lib-video-audio-codec')).toHaveValue('aac')
  await expect(page.locator('#lib-surround')).toHaveValue('downmix')
  await expect(page.locator('[data-audio-encoding-preset]')).toContainText('AAC · 96 kbps')
  await pageTab(page, 'Video').click()
  await presets.getByRole('button', { name: /Efficiency/ }).click()
  await expect(page.locator('#lib-hdr')).toHaveValue('Preserve')
  await pageTab(page, 'Audio & subtitles').click()
  await expect(page.locator('#lib-video-audio-codec')).toHaveValue('copy')
  await expect(page.locator('#lib-surround')).toHaveValue('keep')
  await expect(page.locator('[data-audio-encoding-preset]')).toHaveCount(0)
  await expect(row(page, 'Audio bitrate').locator('[data-setting-reason]')).toHaveText('Not used. Audio is left untouched.')
})

test('the presets can be seen into: each one lists what it sets, and says what it leaves alone', async ({ page }) => {
  await page.setViewportSize({ width: 1100, height: 720 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const table = page.locator('[data-preset-table]')
  await expect(table.locator('table')).toBeHidden()
  const open = table.getByRole('button', { name: 'What each preset sets', exact: true })
  await open.click()
  const popover = table.getByRole('dialog', { name: 'What each preset sets', exact: true })
  await expect(popover).toBeInViewport({ ratio: 1 })
  // Too wide to start at its button here, so it moves back only as far as the window's edge needs.
  const box = (await popover.boundingBox())!
  expect(box.x).toBeLessThan((await open.boundingBox())!.x)
  expect(Math.round(box.x + box.width)).toBe(page.viewportSize()!.width - 16)
  await expect(table.getByRole('columnheader')).toHaveText(['Compatibility', 'Balanced', 'Efficiency', "Scott's"])
  await expect(table.getByRole('row', { name: /^Video codec/ }).getByRole('cell')).toHaveText(['H.264', 'HEVC (H.265)', 'AV1', 'HEVC (H.265)'])
  await expect(table.getByRole('row', { name: /^HDR files/ }).getByRole('cell')).toHaveText(['Exclude (skip HDR)', 'Exclude (skip HDR)', 'Preserve HDR', 'Tonemap to SDR'])
  await expect(table.getByRole('row', { name: /^Audio in the new file/ }).getByRole('cell')).toHaveText(['Re-encode to AAC', 'Re-encode to AAC', 'Leave audio untouched', 'Re-encode to AAC'])
  await expect(table.getByRole('row', { name: /^Audio bitrate/ }).getByRole('cell')).toHaveText(['160 kbps', '160 kbps', '—', '96 kbps'])
  await expect(table.getByRole('row', { name: /^Surround sound/ }).getByRole('cell')).toHaveText(['Keep surround', 'Keep surround', 'Keep surround', 'Mix down to stereo'])
  await expect(table).toContainText('Everything else is left as it is: the quality target, the picture settings, languages, checks and the schedule.')
  const accessibility = await new AxeBuilder({ page }).include('[data-preset-table]').analyze()
  expect(accessibility.violations).toEqual([])
})

test('a value changed from its preset says so, says what the preset uses, and can be reset on its own', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const state = page.locator('[data-preset-state]')
  const codec = row(page, 'Video codec')
  await expect(state).toHaveText('Balanced preset')
  await expect(codec.locator('[data-setting-origin="preset"]')).toHaveText('From Balanced')
  await expect(page.locator('#lib-codec')).toHaveValue('hevc')
  await expect(page.locator('#lib-codec option')).toHaveText(['H.264', 'HEVC (H.265)', 'AV1'])
  await expect(page.getByText('Profile default')).toHaveCount(0)

  await page.locator('#lib-codec').selectOption('av1')
  await page.locator('#lib-crf').fill('20')
  await expect(state).toHaveText('Balanced preset · 2 changes')
  await expect(codec.locator('[data-setting-origin="changed"]')).toContainText('Changed by you')
  await expect(codec.locator('[data-setting-origin="changed"]')).toContainText('Balanced uses HEVC (H.265)')
  await codec.getByRole('button', { name: 'Reset', exact: true }).click()
  await expect(page.locator('#lib-codec')).toHaveValue('hevc')
  await expect(state).toHaveText('Balanced preset · 1 change')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ targetVideoCodec: null, qualityCrf: 20, ruleProfile: 'ConservativeHevc' })

  // Choosing a preset again is a deliberate choice of that preset: the change on top of it goes.
  await page.getByRole('group', { name: 'Preset' }).getByRole('button', { name: /Compatibility/ }).click()
  await expect(state).toHaveText('Compatibility preset')
  await expect(page.locator('[data-crf-value]')).toHaveText('20')
  await expect(row(page, 'Quality number (CRF)').locator('[data-setting-origin="preset"]')).toHaveText('From Compatibility')
})

test('the checks page lists the checks that are always on, then every optional one for this media type', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/checks')
  await expect(page.locator('[data-core-checks] li')).toHaveText([
    'It opens and plays from start to end without errors.',
    'It is the same length as the original, within the tolerance below.',
    'It still has its picture, with the same colour information, and nothing is cut off at the end.',
  ])
  await expect(page.locator('#lib-duration-tolerance')).toBeVisible()
  await expect(page.getByRole('checkbox', { name: 'All audio tracks must be kept' })).toBeChecked()
  await expect(row(page, 'Picture quality').locator('[data-check-value]')).toHaveText('Not checked')
  await row(page, 'Picture quality').getByRole('button', { name: 'Video', exact: true }).click()
  await expect(page).toHaveURL(/\/configure\/video$/)
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Media type', { exact: true }).selectOption('Music')
  await pageTab(page, 'Checks').click()
  await expect(page.getByRole('checkbox', { name: 'All subtitle tracks must be kept' })).toHaveCount(0)
  await expect(page.getByRole('checkbox', { name: 'Loudness must stay the same' })).toBeVisible()
  await expect(row(page, 'Picture quality')).toHaveCount(0)
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Media type', { exact: true }).selectOption('Photo')
  await pageTab(page, 'Checks').click()
  await expect(page.locator('[data-core-checks] li')).toHaveText(['It opens without errors and is in the format you asked for.'])
  await expect(page.getByRole('checkbox', { name: 'All audio tracks must be kept' })).toHaveCount(0)
  await expect(page.getByRole('checkbox', { name: 'Keep camera details and colour' })).toBeVisible()
  await expect(page.locator('#lib-image-ssim')).toBeVisible()
  await expect(page.locator('#lib-duration-tolerance')).toHaveCount(0)
})

test('the smallest file size is offered where it is used, with the size a blank box means', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/files')
  await expect(page.locator('#lib-minsize')).toHaveAttribute('placeholder', '200')
  await page.getByLabel('Media type', { exact: true }).selectOption('Other')
  await expect(page.locator('#lib-minsize')).toBeVisible()
  for (const mediaType of ['Music', 'Photo']) {
    await page.getByLabel('Media type', { exact: true }).selectOption(mediaType)
    await expect(page.locator('#lib-minsize')).toHaveCount(0)
    await expect(page.locator('#lib-exclude')).toBeVisible()
  }
})

test('clearing the smallest file size saves none, so the size the blank box shows applies', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Film', minFileSizeBytes: 500 * 1024 * 1024 })
  await page.goto('/#/libraries/1/configure/files')
  await expect(page.locator('#lib-minsize')).toHaveValue('500')
  await page.locator('#lib-minsize').fill('')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ minFileSizeBytes: null })
})

test('every control has one home, on the page for its topic, for every media kind', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/files')
  await expect(page.locator('#lib-minsize')).toBeVisible()
  await expect(page.locator('#lib-priority')).toHaveCount(0)
  await pageTab(page, 'Video').click()
  // Shrinking tall video and skipping it are one row, because people confuse them.
  await expect(row(page, 'Tall video').locator('#lib-downscale')).toBeVisible()
  await expect(row(page, 'Tall video').locator('#lib-maxheight')).toBeVisible()
  await pageTab(page, 'Schedule & replace').click()
  await expect(page.locator('#lib-priority')).toHaveJSProperty('tagName', 'SELECT')
  await expect(filesChoice(page, 'elsewhere')).toBeVisible()
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Media type', { exact: true }).selectOption('Music')
  await pageTab(page, 'Audio').click()
  await expect(page.locator('#lib-audio-codec')).toBeVisible()
  await expect(page.locator('#lib-audio-bitrate')).toHaveCount(0)
  await page.locator('[data-audio-encoding-preset]').getByRole('button', { name: 'Custom', exact: true }).click()
  await expect(page.locator('#lib-audio-bitrate')).toBeVisible()
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Media type', { exact: true }).selectOption('Photo')
  await pageTab(page, 'Images').click()
  await expect(page.getByLabel('New format', { exact: true }).locator('option')).toHaveText(['JPEG', 'WebP'])
  await expect(page.locator('#lib-image-downscale')).toBeVisible()
  await expect(page.locator('#lib-image-quality')).toBeVisible()
})

test('the Opus surround-layout conversion shows only for Opus, is on by default and can be turned off', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', audioTargetCodec: 'opus' })
  await page.goto('/#/libraries/1/configure/audio')
  const toggle = page.getByRole('checkbox', { name: 'Keep surround speakers in the right place', exact: true })
  await expect(toggle).toBeChecked()

  await toggle.uncheck()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ normalizeOpusChannelLayout: false })

  await toggle.check()
  const resaved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await resaved).postDataJSON()).toMatchObject({ normalizeOpusChannelLayout: true })

  // It only means something for Opus, so another codec leaves it out, and keeps the saved value.
  await page.getByLabel('Audio codec', { exact: true }).selectOption('mp3')
  await expect(toggle).toHaveCount(0)
  const kept = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await kept).postDataJSON()).toMatchObject({ audioTargetCodec: 'mp3', normalizeOpusChannelLayout: true })
})

test('audio encoding presets change the codec budget while leaving the quality check unchanged', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', audioQualityGateEnabled: true, maximumAudioQualityDistance: 0.005 })
  await page.goto('/#/libraries/1/configure/audio')
  const control = page.locator('[data-audio-encoding-preset]')
  await control.getByRole('button', { name: 'High', exact: true }).click()
  await expect(control).toContainText('192 kbps')
  await page.getByLabel('Audio codec', { exact: true }).selectOption('opus')
  await expect(control).toContainText('160 kbps')
  await page.getByLabel('Audio codec', { exact: true }).selectOption('mp3')
  await expect(control).toContainText('256 kbps')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ audioTargetCodec: 'mp3', audioBitrateKbps: 256, audioQualityGateEnabled: true, maximumAudioQualityDistance: 0.005 })
})

test('existing audio budgets stay unchanged when a library is opened or its format changes', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', audioBitrateKbps: 173 })
  await page.goto('/#/libraries/1/configure/audio')
  await expect(page.locator('[data-audio-encoding-preset]')).toContainText('173 kbps')
  await page.getByLabel('Audio codec', { exact: true }).selectOption('mp3')
  await expect(page.locator('[data-audio-encoding-preset]')).toContainText('173 kbps')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ audioBitrateKbps: 173 })
})

test('video soundtrack presets follow the codec and step aside when audio is left untouched', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/audio')
  const codec = page.getByLabel('Audio in the new file', { exact: true })
  // Balanced converts to AAC, so the row shows what the preset does instead of "Profile default".
  await expect(codec).toHaveValue('aac')
  await expect(codec.locator('option')).toHaveText(['Leave audio untouched', 'Re-encode to AAC', 'Re-encode to Opus', 'Re-encode to MP3'])
  await expect(row(page, 'Audio in the new file').locator('[data-setting-origin="preset"]')).toHaveText('From Balanced')
  await codec.selectOption('mp3')
  const control = page.locator('[data-audio-encoding-preset]')
  await control.getByRole('button', { name: 'Very high', exact: true }).click()
  await expect(control).toContainText('320 kbps')
  await codec.selectOption('opus')
  await expect(control).toContainText('192 kbps')
  await codec.selectOption('copy')
  await expect(control).toHaveCount(0)
  await expect(page.locator('#lib-surround')).toBeDisabled()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ videoAudioCodec: 'copy', videoAudioBitrateKbps: 192 })
})

test('optional check thresholds follow their switches on the same page', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/checks')
  const loudness = page.getByRole('checkbox', { name: 'Loudness must stay the same' })
  await expect(page.locator('#lib-loudness-drift')).toHaveCount(0)
  await loudness.check()
  await expect(page.locator('#lib-loudness-drift')).toBeVisible()
  await loudness.uncheck()
  await expect(page.locator('#lib-loudness-drift')).toHaveCount(0)
})

test('must be smaller and by how much are one row; the maximum saving stays last, ordered, and saved', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/checks')
  const smaller = row(page, 'Require output to be smaller than the original')
  const minimum = smaller.getByLabel('by at least', { exact: true })
  await expect(minimum).toHaveValue('')
  await minimum.fill('0')
  await expect(page.locator('#lib-verification-error')).toHaveText('Minimum useful saving must be above 0% and no more than 99%.')
  await minimum.fill('10')
  const maximum = page.getByLabel('Maximum allowed saving', { exact: true })
  await expect(page.locator('[data-setting-row]').last()).toHaveAttribute('data-setting-row', 'Maximum allowed saving')
  await expect(maximum).toHaveValue('')
  await maximum.fill('5')
  await expect(page.locator('#lib-verification-error')).toHaveText('Minimum useful saving cannot exceed maximum allowed saving.')
  await maximum.fill('65')
  await maximum.evaluate(element => element.scrollIntoView({ block: 'center' }))
  const inputBounds = await maximum.boundingBox()
  const actionsBounds = await page.locator('[data-library-actions]').boundingBox()
  expect(inputBounds && actionsBounds && inputBounds.y + inputBounds.height < actionsBounds.y).toBe(true)
  await page.setViewportSize({ width: 390, height: 844 })
  await maximum.evaluate(element => element.scrollIntoView({ block: 'center' }))
  const mobileInput = await maximum.boundingBox()
  const mobileActions = await page.locator('[data-library-actions]').boundingBox()
  expect(mobileInput && mobileActions && mobileInput.y + mobileInput.height < mobileActions.y).toBe(true)
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ minimumSizeSavingPercent: 10, maximumSizeSavingPercent: 65 })

  // Switched off, both numbers stay in view, disabled, and the maximum says why.
  await smaller.getByRole('checkbox', { name: 'Require output to be smaller than the original' }).uncheck()
  await expect(minimum).toBeDisabled()
  await expect(maximum).toBeDisabled()
  await expect(row(page, 'Maximum allowed saving').locator('[data-setting-reason]')).toHaveText('Only used when the file must be smaller.')
})

test('invalid settings stay discoverable after navigating away from their field', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/audio')
  await page.getByLabel('Keep subtitle languages', { exact: true }).fill('english')
  await pageTab(page, 'Schedule & replace').click()
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  await page.getByRole('button', { name: 'Use comma-separated 2- or 3-letter language codes only.' }).click()
  await expect(page.getByLabel('Keep subtitle languages', { exact: true })).toHaveValue('english')
  await page.getByLabel('Keep subtitle languages', { exact: true }).fill('eng')
  await expect(row(page, 'Keep subtitle languages').locator('[data-setting-tag]')).toHaveText('Removes tracks')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeEnabled()
})

test('the same-codec size limit can be under 1 GB and a saved fraction stays as it was', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Film' })
  await page.goto('/#/libraries/1/configure/files')
  await page.getByRole('checkbox', { name: /Also shrink big files already in this format/ }).check()
  const size = page.getByRole('spinbutton', { name: 'Re-encode when larger than', exact: true })
  await size.fill('0.5')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ reencodeSameCodecAboveBytes: 536_870_912 })
  await page.reload()
  await expect(size).toHaveValue('0.5')
})

test('reopening a same-codec size limit does not round it or count as an edit', async ({ page }) => {
  // 0.3 GB is what the editor saves for "0.3", and it does not divide back to exactly 0.3.
  await mockLibraries(page, { ...library, mediaType: 'Film', reencodeSameCodecAboveBytes: Math.round(0.3 * 1024 ** 3) })
  await page.goto('/#/libraries/1/configure/files')
  await expect(page.getByRole('spinbutton', { name: 'Re-encode when larger than', exact: true })).toHaveValue('0.3')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
})

for (const [typed, bytes] of [['0.123', 132_070_244], ['0.001', 1_073_742]] as const) {
  test(`a same-codec limit of ${typed} GB survives saving something else`, async ({ page }) => {
    await mockLibraries(page, { ...library, mediaType: 'Film', reencodeSameCodecAboveBytes: bytes })
    await page.goto('/#/libraries/1/configure/files')
    await expect(page.getByRole('spinbutton', { name: 'Re-encode when larger than', exact: true })).toHaveValue(typed)
    await page.getByRole('checkbox', { name: SKIP_EFFICIENT }).uncheck()
    const saved = savedRequest(page)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    expect((await saved).postDataJSON()).toMatchObject({ reencodeSameCodecAboveBytes: bytes, skipEfficientSources: false })
  })
}

test('the quality number says what a hardware encoder really uses, for a preset value and a changed one', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Film' }, false, { hardwareQualityHeadroom: 4 })
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('[data-crf-value]')).toHaveText('24')
  await expect(page.getByText(/Software encoders start at this number\. Hardware encoders .* start at 20, 4 lower.*Adaptive VMAF and quality retries can move it/)).toBeVisible()
  await page.getByRole('slider', { name: 'Quality number (CRF)', exact: true }).fill('28')
  await expect(page.getByText(/start at 24, 4 lower/)).toBeVisible()
  await row(page, 'Quality number (CRF)').getByRole('button', { name: 'Reset', exact: true }).click()
  await expect(page.getByText(/start at 20, 4 lower/)).toBeVisible()
})

test('encoder effort uses portable choices and a changed value shows on the overview', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const effort = page.getByLabel('Encoder effort', { exact: true })
  await expect(effort.locator('option')).toHaveText(['Encoder default', 'Fast', 'Balanced', 'Efficient'])
  await effort.selectOption('efficient')
  await page.locator('#lib-codec').selectOption('av1')
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Films', exact: true }).click()
  await expect(page).toHaveURL(/#\/libraries\/1\/configure$/)
  await expect(page.locator('[data-summary-line="video"] [data-summary-detail]')).toHaveText('Balanced preset · 1 change')
  await expect(page.locator('[data-summary-line="video"]')).toContainText('Re-encodes video to AV1.')
})

test('legacy effort values are preserved until deliberately changed', async ({ page }) => {
  await mockLibraries(page, { ...library, encoderPreset: 'veryslow' })
  await page.goto('/#/libraries/1/configure/video')
  const effort = page.getByLabel('Encoder effort', { exact: true })
  await expect(effort).toHaveValue('veryslow')
  await expect(effort.getByText('Legacy exact value: veryslow')).toHaveCount(1)
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Name', { exact: true }).fill('Films archive')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeEnabled()
})

test('deep links reload the same page and the breadcrumb is library then page', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  await page.reload()
  const crumbs = page.getByRole('navigation', { name: 'Breadcrumb' })
  await expect(crumbs.getByRole('link')).toHaveText(['Libraries', 'Films'])
  await expect(crumbs.locator('[aria-current=page]')).toHaveText('Video')
  await expect(page.locator('#lib-hdr')).toBeVisible()
  await expect(page.locator('#lib-preset')).toBeVisible()
})

test('leaving the library warns about unsaved work while moving between its pages does not', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/files')
  await page.getByLabel('Name', { exact: true }).fill('Keep this draft')
  await pageTab(page, 'Video').click()
  page.once('dialog', dialog => dialog.dismiss())
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Libraries', exact: true }).click()
  await expect(page).toHaveURL(/\/configure\/video$/)
  await pageTab(page, 'Which files').click()
  await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Keep this draft')
  page.once('dialog', dialog => dialog.accept())
  await page.getByRole('button', { name: 'Cancel', exact: true }).click()
  await expect(page).toHaveURL(/#\/libraries$/)
})

test('every page fits a phone without horizontal overflow', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 })
  await mockLibraries(page, { ...library, mediaType: 'Other' })
  for (const name of ['', '/files', '/video', '/audio', '/images', '/checks', '/schedule']) {
    await page.goto('/#/libraries/1/configure' + name)
    await page.locator('[data-library-workflow]').waitFor()
    const fit = await page.locator('main').evaluate(main => ({ scrollWidth: main.scrollWidth, clientWidth: main.clientWidth }))
    expect(fit.scrollWidth, name).toBeLessThanOrEqual(fit.clientWidth)
  }
})

test('a longer explanation opens from the keyboard and can be read whole on a translated landscape phone', async ({ page }) => {
  await page.setViewportSize({ width: 812, height: 375 })
  await page.emulateMedia({ reducedMotion: 'reduce', colorScheme: 'dark' })
  await page.addInitScript(() => localStorage.setItem('optimisarr:locale', 'de'))
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  await page.locator('html').evaluate(element => { element.style.fontSize = '125%' })
  // Pages load on first visit, so wait for the rows before counting anything on them.
  const openers = page.locator('[data-setting-row]').getByRole('button', { name: 'Mehr dazu', exact: true })
  await expect(openers.first()).toBeAttached()
  // No explanation on this page hides in a hover bubble.
  await expect(page.locator('main [data-library-workflow] [role="tooltip"]')).toHaveCount(0)
  expect(await openers.count()).toBeGreaterThan(10)
  for (const opener of await openers.all()) {
    expect((await opener.boundingBox())!.height).toBeGreaterThanOrEqual(44)
    await opener.focus()
    await page.keyboard.press('Enter')
    const popover = page.locator('.more-popover:popover-open')
    await expect(popover).toHaveCount(1)
    await expect(popover).toBeInViewport({ ratio: 1 })
    // Neither side of the button has room for a long text, so it may cover the button to be read whole.
    const shown = await popover.evaluate(panel => ({ cut: panel.scrollHeight - panel.clientHeight, height: panel.clientHeight }))
    if (shown.cut > 0) expect(shown.height).toBeGreaterThanOrEqual(375 - 2 * 16 - 1)
    await page.keyboard.press('Escape')
    await expect(opener).toBeFocused()
  }
  expect(await page.locator('main').evaluate(main => main.scrollWidth <= main.clientWidth)).toBe(true)
})

test('library actions stay out of the way in a short landscape viewport', async ({ page }) => {
  await page.setViewportSize({ width: 812, height: 375 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/files')
  await page.getByLabel('Name', { exact: true }).click()
  await page.getByLabel('Name', { exact: true }).fill('Films archive')
  await expect(page.locator('[data-library-actions]')).toHaveCSS('position', 'static')
  await expect(page.getByLabel('Name', { exact: true })).toBeInViewport()
})

test('new library drafts keep required folder validation across pages, and can read their own summary first', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/new')
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Which files')
  await page.getByLabel('Name', { exact: true }).fill('New films')
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'New films', exact: true }).click()
  await expect(page).toHaveURL(/\/new\/overview$/)
  await expect(page.locator('[data-summary-line="schedule"]')).toContainText('You queue files yourself.')
  await pageTab(page, 'Video').click()
  await expect(page.getByRole('group', { name: 'Preset' }).getByRole('button', { name: /Balanced/ })).toBeVisible()
  // The folder remains required; changing pages must not bypass validation.
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
})

test('saving prevents duplicate requests and edits that would be lost while awaiting the server', async ({ page }) => {
  await mockLibraries(page)
  let finishSave: () => void = () => {}
  const held = new Promise<void>(resolve => { finishSave = resolve })
  await page.route('**/api/libraries/1', async route => {
    await held
    return json(route, { ...library, ...route.request().postDataJSON() })
  })
  await page.goto('/#/libraries/1/configure/files')
  await page.getByLabel('Name', { exact: true }).fill('Saved films')
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  await expect(page.getByRole('button', { name: 'Saving…', exact: true })).toBeDisabled()
  await expect(page.getByLabel('Name', { exact: true })).toBeDisabled()
  await pageTab(page, 'Video').click()
  await expect(page.getByRole('group', { name: 'Preset' }).getByRole('button', { name: /Balanced/ })).toBeDisabled()
  finishSave()
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeVisible()
})

test('a page that stops applying after a media type change shows one that does', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#lib-codec')).toBeVisible()
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Media type', { exact: true }).selectOption('Photo')
  await page.goBack()
  await expect(page.locator('#lib-codec')).toHaveCount(0)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Images')
})

for (const colorScheme of ['light', 'dark'] as const) {
  test(`every page keeps the shared width and themed surfaces in ${colorScheme} mode`, async ({ page }) => {
    await page.setViewportSize({ width: 1600, height: 1000 })
    await page.emulateMedia({ colorScheme, reducedMotion: 'reduce' })
    await mockLibraries(page, { ...library, mediaType: 'Other' })
    let referenceWidth = 0
    for (const name of ['', '/files', '/video', '/audio', '/images', '/checks', '/schedule']) {
      await page.goto('/#/libraries/1/configure' + name)
      const workflow = page.locator('[data-library-workflow]')
      await expect(workflow).toBeVisible()
      const width = (await workflow.boundingBox())!.width
      if (!referenceWidth) referenceWidth = width
      expect(width, name).toBe(referenceWidth)
      const availableWidth = await page.locator('main').evaluate(main => {
        const style = getComputedStyle(main)
        return main.clientWidth - Number.parseFloat(style.paddingLeft) - Number.parseFloat(style.paddingRight)
      })
      expect(width).toBe(availableWidth)
      const card = workflow.locator('[data-config-section]').first()
      await page.mouse.move(0, 0)
      const surface = await card.evaluate(element => ({
        fill: getComputedStyle(element).backgroundColor,
        panel: getComputedStyle(element).getPropertyValue('--panel').trim(),
        shadow: getComputedStyle(element).boxShadow,
      }))
      const panelRgb = surface.panel.slice(1).match(/.{2}/g)!.map(channel => parseInt(channel, 16)).join(', ')
      expect(surface.fill).toBe(`rgb(${panelRgb})`)
      expect(surface.shadow).not.toBe('none')
      for (const input of await workflow.locator('.input').all()) {
        if (await input.isVisible()) expect((await input.boundingBox())!.height).toBeGreaterThanOrEqual(44)
      }
      expect(await page.locator('main').evaluate(main => main.scrollWidth <= main.clientWidth), name).toBe(true)
    }
  })
}

test('library tab headings describe the displayed content and restore the page heading', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/files')
  await page.getByRole('button', { name: /Candidates \(/ }).click()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Candidates')
  await expect(page.getByRole('navigation', { name: 'Library settings pages' })).toHaveCount(0)
  await page.getByRole('button', { name: /Excluded \(/ }).click()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Excluded')
  await page.getByRole('navigation', { name: 'Configure' }).getByRole('button', { name: 'Settings', exact: true }).click()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Which files')
})

test('the page list lights the page being read and keeps the accent fill for Save', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/checks')
  const current = pageTab(page, 'Checks')
  await expect(current).toHaveAttribute('aria-current', 'page')
  const fill = await page.evaluate(() => {
    const probe = document.createElement('span')
    probe.className = 'bg-accent-fill'
    document.body.append(probe)
    const value = getComputedStyle(probe).backgroundColor
    probe.remove()
    return value
  })
  const lit = await page.evaluate(() => {
    const probe = document.createElement('span')
    probe.className = 'bg-accent-soft'
    document.body.append(probe)
    const value = getComputedStyle(probe).backgroundColor
    probe.remove()
    return value
  })
  // The page being read is a lit fill in semibold ink; the accent fill means "the action that
  // advances the work", so a navigation entry never wears it, and no coloured edge marks it.
  await expect(current).not.toHaveCSS('background-color', fill)
  await expect(current).toHaveCSS('background-color', lit)
  await expect(current).toHaveCSS('font-weight', '600')
  await expect(current).toHaveCSS('border-left-width', '0px')
  await expect(pageTab(page, 'Video')).toHaveCSS('background-color', 'rgba(0, 0, 0, 0)')
  await pageTab(page, 'Video').click()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Video')
  await expect(pageTab(page, 'Video')).toHaveAttribute('aria-current', 'page')
  await expect(pageTab(page, 'Checks')).not.toHaveAttribute('aria-current', 'page')
})

test('one sticky rail beside the form lists the stages, and the Video sections sit under Video', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const rail = page.getByRole('navigation', { name: 'Library settings pages' })
  const form = page.locator('[data-library-workflow] fieldset[data-library-page]')
  await expect(rail.getByRole('button')).toHaveText(['Overview', 'Which files', 'Video', 'Audio & subtitles', 'Checks', 'Schedule & replace'])
  await expect(rail).toHaveCSS('position', 'sticky')
  const [railBox, formBox] = [(await rail.boundingBox())!, (await form.boundingBox())!]
  expect(railBox.x + railBox.width).toBeLessThan(formBox.x)
  expect(Math.abs(railBox.y - formBox.y)).toBeLessThanOrEqual(2)

  // The sections of the page being read are links in the same rail, not a second rail in the form.
  const sections = rail.getByRole('navigation', { name: 'On this page' })
  await expect(page.getByRole('navigation', { name: 'On this page' })).toHaveCount(1)
  await expect(form.locator('nav')).toHaveCount(0)
  await expect(sections.getByRole('link')).toHaveText(['What to do', 'Format', 'Quality', 'Picture', 'Encoder', 'AI super-resolution (experimental)'])
  const videoStage = (await pageTab(page, 'Video').boundingBox())!
  const sectionsBox = (await sections.boundingBox())!
  const audioStage = (await pageTab(page, 'Audio & subtitles').boundingBox())!
  expect(sectionsBox.y).toBeGreaterThanOrEqual(videoStage.y + videoStage.height)
  expect(sectionsBox.y + sectionsBox.height).toBeLessThanOrEqual(audioStage.y)

  // A section link carries a real hash route, scrolls the form to it, moves keyboard focus to its heading, and leaves the page's own address alone on left-click.
  const encoderLink = sections.getByRole('link', { name: 'Encoder', exact: true })
  await expect(encoderLink).toHaveAttribute('href', '#/libraries/1/configure/video#library-encoder')
  await encoderLink.click()
  await expect(page).toHaveURL(/#\/libraries\/1\/configure\/video$/)
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Video')
  await expect(page.locator('#library-encoder-heading')).toBeFocused()
  await expect.poll(async () => (await page.locator('#library-encoder').boundingBox())!.y).toBeLessThan(200)
  await expect(rail).toBeInViewport()
  await expect(pageTab(page, 'Video')).toHaveAttribute('aria-current', 'page')

  // Other stages carry no section links.
  await pageTab(page, 'Checks').click()
  await expect(page.getByRole('navigation', { name: 'On this page' })).toHaveCount(0)
})

test('below a desktop width the stages wrap above the form as finger-sized pills', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 812 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const rail = page.getByRole('navigation', { name: 'Library settings pages' })
  const form = page.locator('[data-library-workflow] fieldset[data-library-page]')
  await expect(rail).toHaveCSS('position', 'static')
  const [railBox, formBox] = [(await rail.boundingBox())!, (await form.boundingBox())!]
  expect(railBox.y + railBox.height).toBeLessThanOrEqual(formBox.y)
  await expect(page.getByRole('navigation', { name: 'On this page' })).toBeHidden()
  for (const stage of await rail.getByRole('button').all()) {
    expect((await stage.boundingBox())!.height).toBeGreaterThanOrEqual(44)
  }
  expect(await page.locator('main').evaluate(main => main.scrollWidth <= main.clientWidth)).toBe(true)
})

test('on an ultrawide screen each summary sentence keeps a readable measure with Edit beside it', async ({ page }) => {
  await page.setViewportSize({ width: 2560, height: 1440 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure')
  const lines = page.locator('[data-summary-line]')
  await expect(lines.first()).toBeVisible()
  const measure = await page.locator('[data-summary-line] p').first().evaluate(element => {
    const probe = document.createElement('span')
    probe.style.cssText = 'position:absolute;visibility:hidden;width:72ch'
    element.append(probe)
    const width = probe.getBoundingClientRect().width
    probe.remove()
    return width
  })
  for (const line of await lines.all()) {
    const text = (await line.locator(':scope > div').first().boundingBox())!
    const edit = (await line.getByRole('button', { name: /^Edit / }).boundingBox())!
    expect(text.width).toBeLessThanOrEqual(measure + 1)
    expect(edit.x - (text.x + text.width)).toBeLessThanOrEqual(24)
  }
  const duplicates = page.locator('section').filter({ has: page.getByRole('heading', { name: 'Find duplicates', exact: true }) })
  const hint = (await duplicates.locator(':scope > div').first().boundingBox())!
  const open = (await duplicates.getByRole('button', { name: 'Find duplicates' }).boundingBox())!
  expect(hint.width).toBeLessThanOrEqual(measure + 1)
  expect(open.x - (hint.x + hint.width)).toBeLessThanOrEqual(24)
})

test('on an ultrawide screen a setting keeps a readable sentence with its control beside it', async ({ page }) => {
  await page.setViewportSize({ width: 2560, height: 1440 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/checks')
  const rows = page.locator('[data-setting-row]')
  await expect(rows.first()).toBeVisible()
  const checked = await rows.evaluateAll(elements => elements.filter(row => row.checkVisibility()).map(row => {
    const text = row.querySelector<HTMLElement>('.setting-text')!
    const control = row.querySelector<HTMLElement>('.setting-control')!
    const probe = document.createElement('span')
    probe.style.cssText = 'position:absolute;visibility:hidden;width:72ch'
    text.append(probe)
    const measure = probe.getBoundingClientRect().width
    probe.remove()
    const [textBox, controlBox, rowBox] = [text, control, row].map(element => element.getBoundingClientRect())
    return { label: row.dataset.settingRow, measure, text: textBox.width, gap: controlBox.left - textBox.right, row: rowBox.width, overflow: controlBox.right - rowBox.right }
  }))
  expect(checked.length).toBeGreaterThan(2)
  for (const row of checked) {
    expect(row.text, row.label).toBeLessThanOrEqual(row.measure + 1)
    expect(row.overflow, row.label).toBeLessThanOrEqual(1)
    // A control beside its sentence sits a column-gap away; a stacked one sits under it.
    if (row.gap > 0) expect(row.gap, row.label).toBeLessThanOrEqual(40)
  }
  // The row itself still spans the card, so its divider and changed highlight reach the edge.
  const card = (await page.locator('#library-core-checks').boundingBox())!
  expect(checked[0].row).toBeGreaterThan(card.width - 120)
})

test('unsaved changes pin the save bar to the bottom of a desktop window; saved, it stays in place', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/files')
  const actions = page.locator('[data-library-actions]')
  await expect(actions).toHaveCSS('position', 'static')
  await page.getByLabel('Name', { exact: true }).fill('Films archive')
  await expect(actions).toHaveClass(/\bsticky-actions\b/)
  await expect(actions).toHaveCSS('position', 'sticky')
  await expect(actions).toHaveCSS('bottom', '1px')
  await expect(actions).toBeInViewport()
  const [actionsBox, mainBox] = [(await actions.boundingBox())!, (await page.locator('main').boundingBox())!]
  expect(actionsBox.y + actionsBox.height).toBeLessThanOrEqual(mainBox.y + mainBox.height + 1)
  await page.getByLabel('Name', { exact: true }).fill('Films')
  await expect(actions).toHaveCSS('position', 'static')
})

test('a short desktop viewport keeps every rail stage reachable by scrolling the rail independently', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 500 })
  await mockLibraries(page, { ...library, mediaType: 'Other' })
  await page.goto('/#/libraries/1/configure/video')
  const schedule = pageTab(page, 'Schedule & replace')
  await schedule.scrollIntoViewIfNeeded()
  await expect(schedule).toBeInViewport()
  await schedule.click()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Schedule & replace')
})

test('a sticky dirty save bar explains why Save is disabled and jumps to the invalid setting', async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/audio')
  await page.getByLabel('Keep audio languages', { exact: true }).fill('not-a-code!')
  await pageTab(page, 'Video').click()
  const actions = page.locator('[data-library-actions]')
  await expect(actions).toHaveCSS('position', 'sticky')
  await expect(actions.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  const blocker = actions.locator('[data-save-blocker]')
  await expect(blocker).toBeVisible()
  await blocker.getByRole('button').first().click()
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Audio & subtitles')
})

// Photos ask the same questions as sound: what is converted, and how close it must stay.
const photo = { ...library, mediaType: 'Photo', reencodeLossyImages: true, imageQualityGateEnabled: false }
const photoPage = (page: Page) => {
  const check = page.locator('#library-image-quality')
  return {
    check,
    format: page.locator('#lib-image-format'),
    quality: page.locator('#lib-image-quality'),
    size: page.locator('#lib-image-downscale'),
    source: (label: string) => page.locator('#library-images').getByRole('radio', { name: new RegExp(`^${label}`) }),
    nothing: page.locator('[data-no-images-converted]'),
    choice: (label: string) => check.getByRole('radio', { name: new RegExp(`^${label}`) }),
    slider: check.getByRole('slider', { name: 'How close must it look?', exact: true }),
    stop: (label: string) => check.getByRole('button', { name: label, exact: true }),
    hints: check.locator('[data-limit-hint]'),
    older: page.locator('[data-older-image-check]'),
  }
}

test('a photo library says when its settings convert nothing', async ({ page }) => {
  await mockLibraries(page, { ...photo, reencodeLossyImages: false })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  await expect(images.source('Only if nothing is lost')).toBeChecked()
  await expect(images.nothing).toHaveText('Nothing will be converted with these settings. Choose WebP, or allow a little quality to be lost.')
  await expect(images.older).toHaveCount(0)
  await pageTab(page, 'Overview').click()
  await expect(page.getByText('Converts nothing, because JPEG always loses a little and this library does not allow that.')).toBeVisible()
  await pageTab(page, 'Images').click()
  await images.format.selectOption('webp')
  await expect(images.nothing).toHaveCount(0)
  await expect(images.check.or(page.locator('#library-images')).getByText('PNG, BMP and GIF images become WebP without any loss. Photos that are already compressed')).toBeVisible()
  await expect(images.quality).toBeDisabled()
  await images.source('Also when a little quality is lost').check()
  await expect(images.quality).toBeEnabled()
  await images.format.selectOption('jpeg')
  await expect(images.nothing).toHaveCount(0)
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ targetImageFormat: null, reencodeLossyImages: true })
})

test('the photo check says what each stop means and what it takes in the format in use', async ({ page }) => {
  await mockLibraries(page, { ...photo, minimumImageSsim: 0.97 })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  await expect(images.check).toContainText('It does for photos what VMAF does for video.')
  await expect(images.choice('Nothing')).toBeChecked()
  await expect(images.slider).toHaveCount(0)
  await images.choice('Refuse images that look too different').check()
  // Turning it on starts at the suggested score, so the library can be saved as it is.
  await expect(images.slider).toHaveAttribute('aria-valuetext', 'Very good · Score 80')
  await expect(images.hints).toHaveText(['Most people see no difference with the two side by side.',
    'This library uses quality 80, and JPEG usually needs about 99 to get this close, so many images may be refused.'])
  await images.stop('Excellent').click()
  await expect(images.hints.last()).toHaveText("JPEG often can't get this close, so many images would be refused. Choose a stop further right, or another format.")
  await images.stop('Good').click()
  await images.quality.fill('90')
  await expect(images.hints).toHaveText(['Flaws are barely noticeable with the two side by side.', 'With JPEG, about quality 90 is usually enough.'])
  await images.choice('Choose the quality for me').check()
  await images.stop('Very good').click()
  await expect(images.hints.last()).toHaveText('With JPEG, about quality 99 is usually enough.')
  await images.format.selectOption('webp')
  await expect(images.hints.last()).toHaveText('With WebP, about quality 95 is usually enough.')
  await images.stop('Custom').click()
  await images.check.getByRole('spinbutton', { name: 'Custom', exact: true }).fill('74')
  const accessibility = await new AxeBuilder({ page }).include('#library-image-quality').include('#library-images').analyze()
  expect(accessibility.violations).toEqual([])
  await pageTab(page, 'Checks').click()
  await expect(row(page, 'Image quality').locator('[data-check-value]')).toHaveText('Choose the quality for me')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ imagePerceptualReportingEnabled: true, imagePerceptualGateEnabled: true,
    adaptiveImageQuality: true, minimumImagePerceptualScore: 74, minimumImageSsim: 0.97, targetImageFormat: 'webp' })
})

test('a saved photo score between two stops is kept exactly', async ({ page }) => {
  await mockLibraries(page, { ...photo, imagePerceptualGateEnabled: true, imagePerceptualReportingEnabled: true, minimumImagePerceptualScore: 90 })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  await expect(images.stop('Custom')).toHaveAttribute('aria-pressed', 'true')
  await images.size.selectOption('4k')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ minimumImagePerceptualScore: 90 })
})

test('turning the photo check on keeps the limit that was saved with it', async ({ page }) => {
  await mockLibraries(page, { ...photo, imagePerceptualGateEnabled: false, minimumImagePerceptualScore: 62 })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  for (const choice of ['Refuse images that look too different', 'Nothing', 'Choose the quality for me']) await images.choice(choice).check()
  await expect(images.stop('Custom')).toHaveAttribute('aria-pressed', 'true')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ adaptiveImageQuality: true, minimumImagePerceptualScore: 62 })
})

test('images saved without loss score 100, unless they are resized or cannot be measured', async ({ page }) => {
  await mockLibraries(page, { ...photo, reencodeLossyImages: false, targetImageFormat: 'webp', imageQualityGateEnabled: true, minimumImageSsim: 0.95 })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  await images.choice('Refuse images that look too different').check()
  await expect(images.hints.last()).toHaveText('These images are saved without any loss, so they score 100.')
  await expect(images.check.locator('[data-unmeasured-refused]')).toHaveText('BMP and GIF images, and any image over 26 megapixels, cannot be measured. They are refused too, and the originals stay.')
  await expect(images.older).toHaveCount(0)
  await images.size.selectOption('4k')
  await expect(images.check).not.toContainText('score 100')
  await expect(page.locator('[data-resized-refused]')).toBeVisible()
  await expect(images.older).toBeVisible()
})

test('a quality number the server would refuse is stopped on the page, even after it stops mattering', async ({ page }) => {
  await mockLibraries(page, { ...photo, targetImageFormat: 'webp' })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  const problem = 'Enter a quality number from 1 to 100, or leave it blank.'
  await images.quality.fill('150')
  await expect(page.locator('#lib-verification-error')).toHaveText(problem)
  await images.source('Only if nothing is lost').check()
  // The box would be off with this choice, but a wrong number must stay within reach.
  await expect(images.quality).toBeEnabled()
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  await images.quality.fill('')
  await expect(images.quality).toBeDisabled()
  await expect(page.locator('#lib-verification-error')).toHaveCount(0)
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeEnabled()
})

test('resized photos cannot be compared, and the page says what that means', async ({ page }) => {
  await mockLibraries(page, photo)
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  await images.choice('Choose the quality for me').check()
  await images.size.selectOption('1080p')
  const problem = 'Optimisarr cannot choose the quality of images it also resizes. Keep the original size, or choose another picture check.'
  await expect(page.locator('#lib-verification-error')).toHaveText(problem)
  await pageTab(page, 'Checks').click()
  await page.getByRole('alert').getByRole('button', { name: problem }).click()
  await expect(page).toHaveURL(/\/configure\/images$/)
  await images.choice('Refuse images that look too different').check()
  await expect(page.locator('[data-resized-refused]')).toHaveText('A resized image cannot be compared with its original, so every image that gets resized would be refused.')
  await expect(images.choice('Choose the quality for me')).toBeDisabled()
  await images.size.selectOption('none')
  await expect(page.locator('[data-resized-refused]')).toHaveCount(0)
  await images.choice('Choose the quality for me').check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ adaptiveImageQuality: true, adaptiveAudioQuality: false,
    imagePerceptualReportingEnabled: true, imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 80 })
})

test('the photo page warns when the older picture check would refuse ordinary photos, and leads to it', async ({ page }) => {
  await mockLibraries(page, { ...photo, imageQualityGateEnabled: true, minimumImageSsim: 0.95 })
  await page.goto('/#/libraries/1/configure/images')
  const images = photoPage(page)
  await expect(images.older).toContainText('It can refuse many photos saved as JPEG at quality 80. Raise the quality to about 95, or turn that check off.')
  await images.quality.fill('95')
  await expect(images.older).toHaveCount(0)
  // Choosing the quality has to meet both limits, so the stricter of the two numbers counts.
  await images.choice('Choose the quality for me').check()
  await expect(images.older).toContainText('images must pass both. With JPEG that usually takes quality 99.')
  await images.stop('Good').click()
  await expect(images.older).toContainText('With JPEG that usually takes quality 95.')
  await images.stop('Excellent').click()
  await expect(images.older).toHaveCount(0)
  await expect(images.hints.last()).toContainText("JPEG often can't get this close")
  await images.choice('Nothing').check()
  await images.size.selectOption('4k')
  await expect(images.older).toContainText('it can refuse images just because they were resized')
  await images.older.getByRole('button', { name: 'Show that check', exact: true }).click()
  await expect(page).toHaveURL(/\/configure\/checks/)
  const check = page.getByRole('checkbox', { name: 'Older picture check (SSIM)', exact: true })
  await expect(check).toBeInViewport()
  // The keyboard goes along, so the next Tab is inside that check.
  await expect(page.locator('#library-image-older-check')).toBeFocused()
  await page.keyboard.press('Tab')
  await expect(page.locator('#library-image-older-check :focus')).toHaveCount(1)
  await check.uncheck()
  await pageTab(page, 'Images').click()
  await expect(images.older).toHaveCount(0)
})

for (const width of [375, 1440]) {
  for (const theme of ['dark', 'light']) {
    test(`the photo page fits at ${width}px in ${theme}`, async ({ page }) => {
      await page.setViewportSize({ width, height: 1100 })
      await page.addInitScript((selected) => localStorage.setItem('optimisarr.theme', selected), theme)
      await mockLibraries(page, { ...photo, imageQualityGateEnabled: true, minimumImageSsim: 0.95 })
      await page.goto('/#/libraries/1/configure/images')
      const images = photoPage(page)
      await images.choice('Refuse images that look too different').check()
      for (const stop of ['Excellent', 'Very good', 'Good', 'Fair', 'Custom']) {
        await images.stop(stop).click()
        const dot = (await images.stop(stop).locator('span').first().boundingBox())!
        expect(Math.abs(await handleCentre(page, images.slider) - (dot.x + dot.width / 2)), stop).toBeLessThanOrEqual(1)
      }
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true)
      await test.info().attach('Photo page', { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' })
    })
  }
}

// Sound checks are one question with four answers, for soundtracks and for music.
const soundCheck = (page: Page, kind: 'audio' | 'soundtrack') => {
  const section = page.locator(`#library-${kind}-quality`)
  return {
    section,
    choice: (label: string) => section.getByRole('radio', { name: new RegExp(`^${label}`) }),
    slider: section.getByRole('slider', { name: 'How close must it sound?', exact: true }),
    stop: (label: string) => section.getByRole('button', { name: label, exact: true }),
    custom: section.getByRole('spinbutton', { name: 'Custom', exact: true }),
    hint: section.locator('[data-limit-hint]'),
    badge: section.locator('[data-limit-value]'),
  }
}

test('audio quality is off until chosen, can show its result only, and persists across pages', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music' })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'audio')
  await expect(check.section.getByRole('radio')).toHaveCount(4)
  await expect(check.choice('Nothing')).toBeChecked()
  await check.choice('Show me the result').check()
  await expect(check.slider).toHaveCount(0)
  await pageTab(page, 'Checks').click()
  await expect(row(page, 'Audio quality').locator('[data-check-value]')).toHaveText('Show me the result')
  await row(page, 'Audio quality').getByRole('button', { name: 'Audio', exact: true }).click()
  await expect(check.choice('Show me the result')).toBeChecked()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ audioQualityReportingEnabled: true, audioQualityGateEnabled: false, adaptiveAudioQuality: false })
})

test('video libraries do not offer standalone audio quality', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/audio')
  await expect(page.locator('#library-soundtrack-quality')).toBeVisible()
  await expect(page.locator('#library-audio-quality')).toHaveCount(0)
  await pageTab(page, 'Checks').click()
  await expect(row(page, 'Audio quality')).toHaveCount(0)
  await expect(row(page, 'Soundtrack quality').locator('[data-check-value]')).toHaveText('Nothing')
})

test('the sound limit says what each stop needs in the codec in use, and warns when files would be refused', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'aac', videoAudioBitrateKbps: 160 })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  await expect(check.section).toContainText('It does for sound what VMAF does for the picture.')
  await check.choice('Choose the bitrate for me').check()
  // Turning it on starts at the suggested limit, so the library can be saved as it is.
  await expect(check.slider).toHaveAttribute('aria-valuetext', 'Close · Limit 0.002')
  await expect(check.stop('Close')).toHaveAttribute('aria-pressed', 'true')
  await expect(check.section.getByText('Suggested', { exact: true })).toBeVisible()
  await expect(check.hint).toHaveText('With AAC, about 128 kbps is usually enough.')
  await expect(check.section).toContainText('Further left is stricter, and usually makes bigger files.')
  for (const [stop, badge, hint] of [
    ['Strictest', 'Limit 0.0005', "AAC often can't get this close, so many files would be refused. Choose a stop further right, or another format."],
    ['Very close', 'Limit 0.0015', 'With AAC, about 192 kbps is usually enough.'],
    ['Relaxed', 'Limit 0.004', 'With AAC, about 96 kbps is usually enough.'],
    ['Faults only', 'Limit 0.01', 'Bitrates may go as low as AAC allows, so files may sound worse. Choose a stop further left to keep more quality.'],
  ]) {
    await check.stop(stop).click()
    await expect(check.badge).toHaveText(badge)
    await expect(check.hint).toHaveText(hint)
    await expect(check.section.getByText('Suggested', { exact: true })).toHaveCount(0)
  }
  await check.slider.focus()
  await page.keyboard.press('Home')
  await expect(check.hint).toHaveAttribute('data-limit-hint', 'warn')
  await page.locator('#lib-video-audio-codec').selectOption('opus')
  await expect(check.hint).toHaveText('With Opus, about 128 kbps is usually enough.')
  await expect(check.hint).toHaveAttribute('data-limit-hint', '')

  // When the library's own bitrate is used, the limit has to be one that bitrate can meet.
  await check.choice('Refuse files that sound too different').check()
  await expect(check.section).toContainText('Further left is stricter, so more files may be refused.')
  await page.locator('#lib-video-audio-codec').selectOption('aac')
  await check.stop('Very close').click()
  await expect(check.hint).toHaveText('This library uses 160 kbps, and AAC usually needs about 192 kbps to get this close, so files may be refused.')
  await expect(check.hint).toHaveAttribute('data-limit-hint', 'warn')
  await check.stop('Faults only').click()
  await expect(check.hint).toHaveText('Even AAC at 64 kbps passes. Use this to catch a file that went wrong.')
  const accessibility = await new AxeBuilder({ page }).include('#library-soundtrack-quality').analyze()
  expect(accessibility.violations).toEqual([])
})

for (const width of [375, 1440]) {
  for (const theme of ['dark', 'light']) {
    test(`a sound limit comes from the stops or a number of your own, at ${width}px in ${theme}`, async ({ page }) => {
      await page.setViewportSize({ width, height: 1100 })
      await page.addInitScript(selected => localStorage.setItem('optimisarr.theme', selected), theme)
      await mockLibraries(page, { ...library, mediaType: 'Music' })
      await page.goto('/#/libraries/1/configure/audio')
      const check = soundCheck(page, 'audio')
      await check.choice('Refuse files that sound too different').check()
      await expect(check.stop('Close')).toHaveAttribute('aria-pressed', 'true')
      await expect(check.custom).toHaveCount(0)
      for (const stop of ['Strictest', 'Very close', 'Close', 'Relaxed', 'Faults only', 'Custom']) {
        await check.stop(stop).click()
        const dot = (await check.stop(stop).locator('span').first().boundingBox())!
        expect(Math.abs(await handleCentre(page, check.slider) - (dot.x + dot.width / 2)), stop).toBeLessThanOrEqual(1)
      }
      await expect(check.custom).toHaveValue('0.01')
      await check.custom.fill('0.005')
      await pageTab(page, 'Checks').click()
      await pageTab(page, 'Audio').click()
      await expect(check.custom).toHaveValue('0.005')
      await check.section.scrollIntoViewIfNeeded()
      expect(await check.section.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true)
      await test.info().attach('Sound limit', { body: await check.section.screenshot(), contentType: 'image/png' })
      await check.custom.fill('')
      await expect(page.locator('#lib-verification-error')).toHaveText('Enter a limit between 0 and 1 for the audio quality check.')
      await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
      await check.custom.fill('0.003')
      const saved = savedRequest(page)
      await page.getByRole('button', { name: 'Save', exact: true }).click()
      expect((await saved).postDataJSON()).toMatchObject({ audioQualityGateEnabled: true, audioQualityReportingEnabled: true, maximumAudioQualityDistance: 0.003 })
    })
  }
}

test('the soundtrack check says that kept surround sound would be refused', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'aac', downmixToStereo: false })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  const warning = check.section.getByText('films with surround sound would be refused')
  await check.choice('Show me the result').check()
  await expect(warning).toHaveCount(0)
  await check.choice('Refuse files that sound too different').check()
  await expect(warning).toBeVisible()
  await page.locator('#lib-surround').selectOption('downmix')
  await expect(warning).toHaveCount(0)
  await page.locator('#lib-surround').selectOption('keep')
  await expect(warning).toBeVisible()
  await page.locator('#lib-video-audio-codec').selectOption('copy')
  await expect(warning).toHaveCount(0)
})

test('the soundtrack check says when copied soundtracks leave it nothing to do', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'copy' })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  const nothing = check.section.getByText('This library leaves soundtracks untouched, so there is nothing to check.')
  await expect(nothing).toHaveCount(0)
  for (const choice of ['Show me the result', 'Refuse files that sound too different']) {
    await check.choice(choice).check()
    await expect(nothing).toBeVisible()
  }
  await page.locator('#lib-video-audio-codec').selectOption('aac')
  await expect(nothing).toHaveCount(0)
})

test('the music check says which files it cannot measure', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', downmixToStereo: false })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'audio')
  await check.choice('Refuse files that sound too different').check()
  const refused = check.section.locator('[data-music-refused]')
  await expect(refused).toHaveText('Only mono and stereo files with one track can be measured. Others would be refused, and the originals stay.')
  await page.locator('#lib-surround').selectOption('downmix')
  await expect(refused).toContainText('Mono and surround files would be refused')
})

test('a bitrate the search cannot start from is named with one that works', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'mp3', videoAudioBitrateKbps: 100 })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  await check.choice('Choose the bitrate for me').check()
  await expect(check.hint).toHaveText('Choosing the bitrate for you does not work with MP3 at 100 kbps. Set the audio bitrate to 96 kbps instead.')
  await expect(check.hint).toHaveAttribute('data-limit-hint', 'warn')
  await page.locator('#lib-video-audio-bitrate').fill('96')
  await expect(check.hint).toHaveText('With MP3, about 128 kbps is usually enough.')
  // Nothing below 128 kbps was measured for MP3, so 96 is not called too low.
  await check.choice('Refuse files that sound too different').check()
  await expect(check.hint).toHaveAttribute('data-limit-hint', '')
})

for (const width of [375, 390]) {
  test(`no name under the audio sliders is cut inside a word at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 })
    await mockLibraries(page, { ...library, videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, soundtrackQualityGateEnabled: true, maximumSoundtrackQualityDistance: 0.002 })
    await page.goto('/#/libraries/1/configure/audio')
    const names = page.locator('#library-audio, #library-soundtrack-quality').locator('button[aria-pressed] > span:last-child')
    await expect(names).toHaveCount(12)
    expect(await names.evaluateAll((spans) => spans.flatMap((span) => {
      const text = span.firstChild!
      return [...(text.textContent ?? '').matchAll(/\S+/g)].filter((word) => {
        const range = document.createRange()
        range.setStart(text, word.index)
        range.setEnd(text, word.index + word[0].length)
        return range.getClientRects().length > 1
      }).map((word) => word[0])
    }))).toEqual([])
  })
}

test('a long name under a slider may be hyphenated in the language of the page', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 800 })
  await page.addInitScript(() => localStorage.setItem('optimisarr:locale', 'de'))
  await mockLibraries(page, { ...library, videoAudioCodec: 'aac', videoAudioBitrateKbps: 160 })
  await page.goto('/#/libraries/1/configure/audio')
  await expect(page.getByRole('button', { name: 'Ausgewogen', exact: true }).locator('span:last-child')).toHaveCSS('hyphens', 'auto')
  await expect(page.locator('html')).toHaveAttribute('lang', 'de')
})

// Limits the page offered before, and any number of the operator's own, are never rounded to a stop.
for (const [limit, hint] of [
  [0, "AAC often can't get this close, so many files would be refused. Choose a stop further right, or another format."],
  [0.001, "AAC often can't get this close, so many files would be refused. Choose a stop further right, or another format."],
  [0.1, 'Above about 0.012, people can often hear a difference.'],
] as const) {
  test(`a saved sound limit of ${limit} is kept exactly and explained`, async ({ page }) => {
    await mockLibraries(page, { ...library, videoAudioCodec: 'aac', videoAudioBitrateKbps: 160, soundtrackQualityGateEnabled: true,
      soundtrackQualityReportingEnabled: true, adaptiveSoundtrackQuality: true, maximumSoundtrackQualityDistance: limit })
    await page.goto('/#/libraries/1/configure/audio')
    const check = soundCheck(page, 'soundtrack')
    await expect(check.stop('Custom')).toHaveAttribute('aria-pressed', 'true')
    await expect(check.custom).toHaveValue(String(limit))
    await expect(check.hint).toHaveText(hint)
    await expect(check.hint).toHaveAttribute('data-limit-hint', 'warn')
    await page.locator('#lib-surround').selectOption('downmix')
    const saved = savedRequest(page)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    expect((await saved).postDataJSON()).toMatchObject({ maximumSoundtrackQualityDistance: limit })
  })
}

test('trimming silence is off by default, shows its two numbers when on, and saves them', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music' })
  await page.goto('/#/libraries/1/configure/audio')
  const trim = page.getByRole('checkbox', { name: 'Trim silence at the start and end', exact: true })
  await expect(trim).not.toBeChecked()
  await expect(page.locator('#lib-silence-threshold')).toHaveCount(0)

  await trim.check()
  await expect(page.locator('#lib-silence-threshold')).toHaveValue('-60')
  await expect(page.locator('#lib-silence-minimum')).toHaveValue('2')
  await page.locator('#lib-silence-minimum').fill('1.5')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ trimAudioSilence: true, audioSilenceThresholdDb: -60, audioSilenceMinimumSeconds: 1.5 })
})

test('trimming files that are not converted appears only while trimming is on, and saves', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music' })
  await page.goto('/#/libraries/1/configure/audio')
  const trimOnly = page.getByRole('checkbox', { name: "Also trim files that aren't converted", exact: true })
  await expect(trimOnly).toHaveCount(0)

  await page.getByRole('checkbox', { name: 'Trim silence at the start and end', exact: true }).check()
  await expect(trimOnly).not.toBeChecked()
  await trimOnly.check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ trimAudioSilence: true, trimSilenceWithoutConverting: true })
})

test('trimming silence with the audio check on says why it cannot be saved', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', audioQualityReportingEnabled: true })
  await page.goto('/#/libraries/1/configure/audio')
  await page.getByRole('checkbox', { name: 'Trim silence at the start and end', exact: true }).check()

  const problem = 'Trimming silence cannot be combined with audio quality measurement yet. Turn one of them off.'
  await expect(page.locator('#lib-verification-error')).toHaveText(problem)
  // The message under Save leads to the page with both settings, from any other page.
  await pageTab(page, 'Checks').click()
  await expect(page.locator('#lib-verification-error')).toHaveCount(0)
  await page.getByRole('alert').getByRole('button', { name: problem }).click()
  await expect(page).toHaveURL(/\/configure\/audio$/)
})

test('a silence number out of range is explained on the page that has it', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', trimAudioSilence: true, audioSilenceThresholdDb: -60, audioSilenceMinimumSeconds: 2 })
  await page.goto('/#/libraries/1/configure/audio')
  await page.locator('#lib-silence-threshold').fill('-10')
  await expect(page.locator('#lib-verification-error')).toHaveText('Silence is quieter than a threshold between -90 and -30 dB, lasting between 0.5 and 30 seconds.')
})

test('a library saved with the audio check required but not reported keeps exactly that until the choice is changed', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music', audioQualityGateEnabled: true, audioQualityReportingEnabled: false, maximumAudioQualityDistance: 0.005 })
  await page.goto('/#/libraries/1/configure/audio')
  await expect(soundCheck(page, 'audio').choice('Refuse files that sound too different')).toBeChecked()
  await expect(soundCheck(page, 'audio').custom).toHaveValue('0.005')
  await page.getByRole('checkbox', { name: 'Re-encode lossy audio too', exact: true }).check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ audioQualityGateEnabled: true, audioQualityReportingEnabled: false, maximumAudioQualityDistance: 0.005 })
})

for (const [codec, budgets] of [['aac', [96, 128, 192, 256]], ['opus', [96, 128, 160, 192]], ['mp3', [128, 192, 256, 320]]] as const) {
  for (const [index, label] of ['Space saver', 'Balanced', 'High', 'Very high'].entries()) {
    test(`${codec} ${label} saves its encoding budget with the audio check off`, async ({ page }) => {
      await mockLibraries(page, { ...library, mediaType: 'Music', audioTargetCodec: codec })
      await page.goto('/#/libraries/1/configure/audio')
      const control = page.locator('[data-audio-encoding-preset]')
      await control.getByRole('button', { name: label, exact: true }).click()
      await expect(control).toContainText(`${budgets[index]} kbps`)
      const saved = savedRequest(page)
      await page.getByRole('button', { name: 'Save', exact: true }).click()
      expect((await saved).postDataJSON()).toMatchObject({ audioBitrateKbps: budgets[index], audioQualityGateEnabled: false, maximumAudioQualityDistance: null })
    })
  }
}

test('Custom audio bitrate and Default remain distinct across formats, with the number on the same page', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music' })
  await page.goto('/#/libraries/1/configure/audio')
  const control = page.locator('[data-audio-encoding-preset]')
  await expect(control.getByRole('button', { name: 'Default', exact: true })).toHaveAttribute('aria-pressed', 'true')
  await control.getByRole('button', { name: 'Custom', exact: true }).click()
  await expect(page).toHaveURL(/configure\/audio$/)
  await expect(page.locator('#lib-audio-bitrate')).toHaveValue('128')
  await page.locator('#lib-audio-bitrate').fill('173')
  await page.getByLabel('Audio codec', { exact: true }).selectOption('mp3')
  await expect(page.locator('#lib-audio-bitrate')).toHaveValue('173')
  await expect(control.getByRole('button', { name: 'Custom', exact: true })).toHaveAttribute('aria-pressed', 'true')
  await control.getByRole('button', { name: 'Default', exact: true }).click()
  await expect(page.locator('#lib-audio-bitrate')).toHaveCount(0)
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ audioTargetCodec: 'mp3', audioBitrateKbps: null, maximumAudioQualityDistance: null })
})

for (const mediaType of ['Music', 'Other']) {
  test(`${mediaType} Default shows the server profile's standalone budget and saves no override`, async ({ page }) => {
    await mockLibraries(page, { ...library, mediaType, ruleProfile: 'ScottsSettings' })
    await page.goto('/#/libraries/1/configure/audio')
    const control = page.locator('[data-audio-encoding-preset]').last()
    await expect(control.getByRole('button', { name: 'Default', exact: true })).toHaveAttribute('aria-pressed', 'true')
    await expect(control).toContainText('AAC · 96 kbps')
    await control.getByRole('button', { name: 'High', exact: true }).click()
    await control.getByRole('button', { name: 'Default', exact: true }).click()
    // The codec already shows the preset's own, so choosing it again stores no choice either.
    await page.locator('#lib-audio-codec').selectOption('mp3')
    await page.locator('#lib-audio-codec').selectOption('aac')
    await page.getByRole('checkbox', { name: 'Re-encode lossy audio too', exact: true }).check()
    const saved = savedRequest(page)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    expect((await saved).postDataJSON()).toMatchObject({ audioBitrateKbps: null, audioTargetCodec: null })
  })
}

test('choosing a video preset shows its soundtrack baseline as Default', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const presets = page.getByRole('group', { name: 'Preset' })
  await presets.getByRole('button', { name: /Scott's/ }).click()
  await pageTab(page, 'Audio & subtitles').click()
  const control = page.locator('[data-audio-encoding-preset]')
  await expect(control.getByRole('button', { name: 'Default', exact: true })).toHaveAttribute('aria-pressed', 'true')
  await expect(control).toContainText('AAC · 96 kbps')
  await pageTab(page, 'Video').click()
  await presets.getByRole('button', { name: /Balanced/ }).click()
  await pageTab(page, 'Audio & subtitles').click()
  await expect(control.getByRole('button', { name: 'Default', exact: true })).toHaveAttribute('aria-pressed', 'true')
  await expect(control).toContainText('AAC · 160 kbps')
})

for (const bitrate of [null, 128]) {
  test(`mixed library ${bitrate == null ? 'inherited' : 'saved'} audio budget stays clear after a preset change`, async ({ page }) => {
    await mockLibraries(page, { ...library, mediaType: 'Other', audioBitrateKbps: bitrate })
    await page.goto('/#/libraries/1/configure/audio')
    const control = page.locator('[data-audio-encoding-preset]').last()
    const note = control.getByText('Saved bitrate. Choose Default to follow the profile if it changes.', { exact: true })
    if (bitrate == null) await expect(note).toHaveCount(0)
    else await expect(note).toBeVisible()
    await pageTab(page, 'Video').click()
    await page.getByRole('group', { name: 'Preset' }).getByRole('button', { name: /Scott's/ }).click()
    await pageTab(page, 'Audio & subtitles').click()
    await expect(control).toContainText(`AAC · ${bitrate ?? 96} kbps`)
    await control.getByRole('button', { name: 'Default', exact: true }).click()
    await expect(control).toContainText('AAC · 96 kbps')
    await expect(note).toHaveCount(0)
  })
}

for (const width of [375, 1440]) {
  for (const theme of ['dark', 'light']) {
    test(`audio encoding presets fit at ${width}px in ${theme} and work by keyboard`, async ({ page }) => {
      await page.setViewportSize({ width, height: 1100 })
      await page.addInitScript(selected => localStorage.setItem('optimisarr.theme', selected), theme)
      await mockLibraries(page, { ...library, mediaType: 'Music' })
      await page.goto('/#/libraries/1/configure/audio')
      const control = page.locator('[data-audio-encoding-preset]')
      await control.getByRole('button', { name: 'Balanced', exact: true }).click()
      const slider = control.getByRole('slider', { name: 'Audio encoding quality', exact: true })
      await slider.focus()
      await slider.press('ArrowRight')
      await expect(slider).toHaveAttribute('aria-valuetext', 'High · AAC · 192 kbps')
      expect(await control.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true)
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true)
      for (const button of await control.getByRole('button').all()) {
        const bounds = (await button.boundingBox())!
        expect(bounds.height).toBeGreaterThanOrEqual(44)
        expect(bounds.width).toBeGreaterThanOrEqual(44)
      }
      await test.info().attach('Audio encoding presets', { body: await control.screenshot(), contentType: 'image/png' })
    })
  }
}

/** Where a slider's handle is drawn. The browser places it itself, so only its pixels say where it is. */
async function handleCentre(page: Page, slider: Locator): Promise<number> {
  await slider.scrollIntoViewIfNeeded()
  const box = (await slider.boundingBox())!
  const clip = { x: Math.floor(box.x), y: Math.floor(box.y), width: Math.ceil(box.width) + 1, height: Math.ceil(box.height) }
  const picture = (await page.screenshot({ clip, animations: 'disabled', scale: 'css' })).toString('base64')
  return clip.x + await slider.evaluate(async (input, base64) => {
    const bitmap = await createImageBitmap(new Blob([Uint8Array.from(atob(base64), c => c.charCodeAt(0))], { type: 'image/png' }))
    const canvas = new OffscreenCanvas(bitmap.width, bitmap.height).getContext('2d')!
    const fill = (colour: string) => { canvas.fillStyle = colour; canvas.fillRect(0, 0, 1, 1); return canvas.getImageData(0, 0, 1, 1).data }
    const accent = fill(getComputedStyle(input).getPropertyValue('--accent-fill'))
    canvas.drawImage(bitmap, 0, 0)
    const { data, width, height } = canvas.getImageData(0, 0, bitmap.width, bitmap.height)
    // Just above the track: Firefox colours the track up to the handle in the same accent.
    const row = Math.floor(height / 2) - 5
    const coloured = Array.from({ length: width }, (_, x) => x)
      .filter(x => [0, 1, 2].every(c => Math.abs(data[(row * width + x) * 4 + c] - accent[c]) < 12))
    return (coloured[0] + coloured.at(-1)! + 1) / 2
  }, picture)
}

for (const width of [375, 1440]) {
  test(`the audio bitrate handle sits over the dot of every stop at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 1100 })
    await page.addInitScript(() => localStorage.setItem('optimisarr.theme', 'dark'))
    await mockLibraries(page, { ...library, mediaType: 'Music' })
    await page.goto('/#/libraries/1/configure/audio')
    const control = page.locator('[data-audio-encoding-preset]')
    const slider = control.getByRole('slider', { name: 'Audio encoding quality', exact: true })
    for (const stop of ['Default', 'Space saver', 'Balanced', 'High', 'Very high', 'Custom']) {
      const button = control.getByRole('button', { name: stop, exact: true })
      await button.click()
      await expect(button).toHaveAttribute('aria-pressed', 'true')
      const dot = (await button.locator('span').first().boundingBox())!
      const handle = await handleCentre(page, slider)
      expect(Math.abs(handle - (dot.x + dot.width / 2)), `${stop}: how far the handle is from its dot`).toBeLessThanOrEqual(1)
    }
  })
}

for (const width of [375, 1440]) {
  test(`requiring soundtrack quality keeps its limit and leaves standalone audio alone at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 })
    await mockLibraries(page)
    await page.goto('/#/libraries/1/configure/audio')
    const check = soundCheck(page, 'soundtrack')
    await expect(check.choice('Nothing')).toBeChecked()
    await check.choice('Refuse files that sound too different').check()
    await check.stop('Custom').click()
    await check.custom.fill('0.005')
    await pageTab(page, 'Checks').click()
    await expect(row(page, 'Soundtrack quality').locator('[data-check-value]')).toHaveText('Refuse files that sound too different')
    const saved = savedRequest(page)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    expect((await saved).postDataJSON()).toMatchObject({ soundtrackQualityGateEnabled: true,
      maximumSoundtrackQualityDistance: 0.005, soundtrackQualityReportingEnabled: true, audioQualityGateEnabled: false })
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
  })
}

test('switching soundtrack quality off discards an invalid unsaved custom limit', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  await check.choice('Refuse files that sound too different').check()
  await check.stop('Custom').click()
  await check.custom.fill('2')
  await expect(page.locator('#lib-verification-error')).toHaveText('Enter a limit between 0 and 1 for the soundtrack quality check.')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  await check.choice('Nothing').check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ soundtrackQualityGateEnabled: false, maximumSoundtrackQualityDistance: null })
})

for (const [mediaType, configure, typed, problem, field] of [
  ['Music', 'audio', '2', 'Enter a limit between 0 and 1 for the audio quality check.', 'maximumAudioQualityDistance'],
  ['Photo', 'images', '150', 'Enter a score between 0 and 100 for the picture quality check.', 'minimumImagePerceptualScore'],
] as const) {
  for (const calmer of ['Nothing', 'Show me the result']) {
    test(`a ${mediaType} limit the server would refuse does not stop a save after choosing ${calmer}`, async ({ page }) => {
      await mockLibraries(page, { ...library, mediaType })
      await page.goto(`/#/libraries/1/configure/${configure}`)
      const check = page.locator(mediaType === 'Music' ? '#library-audio-quality' : '#library-image-quality')
      await check.getByRole('radio', { name: /^Refuse/ }).check()
      await check.getByRole('button', { name: 'Custom', exact: true }).click()
      await check.getByRole('spinbutton', { name: 'Custom', exact: true }).fill(typed)
      await expect(page.locator('#lib-verification-error')).toHaveText(problem)
      await check.getByRole('radio', { name: new RegExp(`^${calmer}`) }).check()
      await expect(page.locator('#lib-verification-error')).toHaveCount(0)
      const saved = savedRequest(page)
      await page.getByRole('button', { name: 'Save', exact: true }).click()
      expect((await saved).postDataJSON()).toMatchObject({ [field]: null })
    })
  }
}

test('a limit that is not in use but possible is still saved', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Photo', imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 85 })
  await page.goto('/#/libraries/1/configure/images')
  await photoPage(page).choice('Nothing').check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ imagePerceptualGateEnabled: false, minimumImagePerceptualScore: 85 })
})

test('choosing soundtrack bitrates for each file keeps the saved limit and names the codec a preset converts to', async ({ page }) => {
  // The server needs the codec named, even when it comes from the preset.
  await mockLibraries(page, { ...library, videoAudioCodec: null, soundtrackQualityGateEnabled: true, maximumSoundtrackQualityDistance: 0.005 })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  await expect(check.choice('Refuse files that sound too different')).toBeChecked()
  await check.choice('Choose the bitrate for me').check()
  await expect(check.custom).toHaveValue('0.005')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ adaptiveSoundtrackQuality: true, soundtrackQualityGateEnabled: true,
    maximumSoundtrackQualityDistance: 0.005, videoAudioCodec: 'aac' })
})

test('choosing soundtrack bitrates is unavailable, with the reason, while audio is left untouched', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'copy', soundtrackQualityGateEnabled: true, maximumSoundtrackQualityDistance: 0.005 })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  await expect(check.choice('Choose the bitrate for me')).toBeDisabled()
  await expect(check.choice('Refuse files that sound too different')).toBeEnabled()
  await expect(check.section).toContainText('Needs the audio to be converted to AAC, Opus or MP3. This library leaves audio untouched.')
})

test('leaving audio untouched after asking for a chosen bitrate says what to change instead of saving something else', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'aac', soundtrackQualityReportingEnabled: true, soundtrackQualityGateEnabled: true,
    adaptiveSoundtrackQuality: true, maximumSoundtrackQualityDistance: 0.002 })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'soundtrack')
  await expect(check.choice('Choose the bitrate for me')).toBeChecked()
  await page.locator('#lib-video-audio-codec').selectOption('copy')
  const problem = 'Optimisarr cannot choose the bitrate of audio it leaves untouched. Convert the audio, or choose another soundtrack check.'
  await expect(page.locator('#lib-verification-error')).toHaveText(problem)
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  await pageTab(page, 'Checks').click()
  await page.getByRole('alert').getByRole('button', { name: problem }).click()
  await expect(page).toHaveURL(/\/configure\/audio$/)

  // Converting again brings the choice back as it was.
  await page.locator('#lib-video-audio-codec').selectOption('opus')
  await expect(page.locator('#lib-verification-error')).toHaveCount(0)
  await expect(check.choice('Choose the bitrate for me')).toBeChecked()
  await page.locator('#lib-video-audio-codec').selectOption('copy')
  await check.choice('Refuse files that sound too different').check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ videoAudioCodec: 'copy', soundtrackQualityGateEnabled: true, adaptiveSoundtrackQuality: false })
})

test('a clean-up library is not held back by a soundtrack choice it does not show', async ({ page }) => {
  // Following the preset, audio is converted by an encoding profile and left untouched by a clean-up.
  await mockLibraries(page, { ...library, videoAudioCodec: null, soundtrackQualityGateEnabled: true, adaptiveSoundtrackQuality: true, maximumSoundtrackQualityDistance: 0.002 })
  await page.goto('/#/libraries/1/configure/video')
  await remuxMode(page).check()
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeEnabled()
})

test('a soundtrack limit typed wrong does not stop a library that no longer converts anything', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'aac', soundtrackQualityGateEnabled: true, maximumSoundtrackQualityDistance: 0.002 })
  await page.goto('/#/libraries/1/configure/audio')
  const check = page.locator('#library-soundtrack-quality')
  await check.getByRole('button', { name: 'Custom', exact: true }).click()
  await check.getByRole('spinbutton', { name: 'Custom', exact: true }).fill('2')
  await expect(page.locator('#lib-verification-error')).toBeVisible()
  await pageTab(page, 'Video').click()
  await remuxMode(page).check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  // The check and its last possible limit are kept for the day the library converts again.
  expect((await saved).postDataJSON()).toMatchObject({ ruleProfile: 'RemuxCleanup', soundtrackQualityGateEnabled: true, maximumSoundtrackQualityDistance: 0.002 })
})

for (const [name, stored, type, kept] of [
  ['image quality', { imageQuality: 85 }, async (page: Page) => page.locator('#lib-image-quality').fill('0'), { imageQuality: 85 }],
  ['a picture score', { imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 85 }, async (page: Page) => {
    await photoPage(page).check.getByRole('button', { name: 'Custom', exact: true }).click()
    await photoPage(page).check.getByRole('spinbutton', { name: 'Custom', exact: true }).fill('150')
  }, { imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 85 }],
  ['the older picture check', { imageQualityGateEnabled: true, minimumImageSsim: 0.9 }, async (page: Page) => {
    await pageTab(page, 'Checks').click()
    await page.locator('#lib-image-ssim').fill('2')
  }, { imageQualityGateEnabled: true, minimumImageSsim: 0.9 }],
] as const) {
  test(`${name} typed wrong does not stop a mixed library that changes to cleaning up tracks`, async ({ page }) => {
    await mockLibraries(page, { ...library, mediaType: 'Other', reencodeLossyImages: true, keepAudioLanguages: 'eng', ...stored })
    await page.goto('/#/libraries/1/configure/images')
    await type(page)
    await expect(page.locator('#lib-verification-error')).toBeVisible()
    await pageTab(page, 'Video').click()
    await page.getByRole('radio', { name: /Only remove unwanted audio/ }).check()
    const saved = savedRequest(page)
    await page.getByRole('button', { name: 'Save', exact: true }).click()
    expect((await saved).postDataJSON()).toMatchObject({ ruleProfile: 'TrackCleanup', ...kept })
  })
}

test('a number typed wrong before its check is switched off does not stop the save, and an empty box is not a zero', async ({ page }) => {
  await mockLibraries(page, { ...library, audioLoudnessGateEnabled: true, maxLoudnessDriftLufs: 1, audioClippingGateEnabled: true, maxTruePeakDbtp: -1 })
  await page.goto('/#/libraries/1/configure/checks')
  await page.locator('#lib-true-peak').fill('')
  await expect(page.locator('#lib-verification-error')).toBeVisible()
  await row(page, 'No new distortion on loud sounds').getByRole('checkbox').uncheck()
  await page.locator('#lib-loudness-drift').fill('-3')
  await expect(page.locator('#lib-verification-error')).toBeVisible()
  await row(page, 'Loudness must stay the same').getByRole('checkbox').uncheck()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ audioLoudnessGateEnabled: false, maxLoudnessDriftLufs: 1, audioClippingGateEnabled: false, maxTruePeakDbtp: -1 })
})

test('choosing a music bitrate for each file keeps its limit across pages, and stepping back keeps the check', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music' })
  await page.goto('/#/libraries/1/configure/audio')
  const check = soundCheck(page, 'audio')
  await check.choice('Choose the bitrate for me').check()
  await check.stop('Faults only').click()
  await pageTab(page, 'Checks').click()
  await expect(row(page, 'Audio quality').locator('[data-check-value]')).toHaveText('Choose the bitrate for me')
  await pageTab(page, 'Audio').click()
  await expect(check.stop('Faults only')).toHaveAttribute('aria-pressed', 'true')
  let saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ adaptiveAudioQuality: true, adaptiveImageQuality: false,
    audioQualityGateEnabled: true, maximumAudioQualityDistance: 0.01 })
  await check.choice('Refuse files that sound too different').check()
  saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ adaptiveAudioQuality: false,
    audioQualityGateEnabled: true, maximumAudioQualityDistance: 0.01 })
})

test('library settings stay calm: labelled media type, codec names in capitals, no hover bubbles', async ({ page }) => {
  await mockLibraries(page, { ...library, videoAudioCodec: 'aac', videoAudioBitrateKbps: 128 })
  await page.goto('/#/libraries/1/configure/audio')
  await expect(page.locator('header .badge').first()).toHaveText('Media type: TV')
  await expect(page.locator('option', { hasText: 'Re-encode to AAC' })).toHaveCount(1)
  await expect(page.getByText('Re-encode to aac', { exact: true })).toHaveCount(0)
  // General guidance opens under "More about this"; what the bitrate means per channel pair stays visible.
  await expect(page.locator('[data-audio-encoding-preset] p.text-ink-3', { hasText: 'mono/stereo baseline' })).toBeVisible()
  const bitrate = row(page, 'Audio bitrate')
  await expect(bitrate.getByText(/Starting points for the chosen codec/)).toBeHidden()
  await bitrate.getByRole('button', { name: 'More about this', exact: true }).click()
  await expect(bitrate.getByText(/Starting points for the chosen codec/)).toBeVisible()
})

test('more about a setting stays inside the window at 200% text size', async ({ page }) => {
  await page.setViewportSize({ width: 700, height: 900 })
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  await page.addStyleTag({ content: 'html { font-size: 200% !important; }' })
  const more = page.getByRole('button', { name: 'More about this', exact: true })
  for (const index of [0, 1, 2, 3]) {
    await more.nth(index).click()
    const popover = page.locator('.more-popover:popover-open')
    await expect(popover).toHaveCount(1)
    await expect.poll(async () => { const box = (await popover.boundingBox())!; return box.x >= 0 && box.x + box.width <= 700 }).toBe(true)
    await page.keyboard.press('Escape')
  }
})

for (const [width, height] of [[1280, 720], [375, 667]] as const) {
  test(`more about a setting opens in a raised popover that moves nothing at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height })
    await mockLibraries(page, { ...library, videoAudioCodec: 'aac', videoAudioBitrateKbps: 128 })
    await page.goto('/#/libraries/1/configure/audio')
    const bitrate = row(page, 'Audio bitrate')
    const open = bitrate.getByRole('button', { name: 'More about this', exact: true })
    const popover = page.getByRole('dialog', { name: 'Audio bitrate: More about this', exact: true })
    await open.scrollIntoViewIfNeeded()
    const before = await bitrate.boundingBox()
    await expect(popover).toBeHidden()

    await open.click()
    await expect(popover).toContainText('Starting points for the chosen codec')
    await expect(popover).toBeInViewport({ ratio: 1 })
    expect(await bitrate.boundingBox()).toEqual(before)
    const look = await popover.evaluate((element) => {
      const style = getComputedStyle(element)
      return { shadow: style.boxShadow, blur: style.backdropFilter }
    })
    expect(look.shadow).not.toBe('none')
    expect(look.blur).toContain('blur(')
    const box = (await popover.boundingBox())!
    const button = (await open.boundingBox())!
    if (width < 640) expect(height - box.y - box.height).toBeLessThanOrEqual(24)
    else expect(box.y >= button.y + button.height - 8 || box.y + box.height <= button.y + 8).toBe(true)

    await page.keyboard.press('Escape')
    await expect(popover).toBeHidden()
    await expect(open).toBeFocused()
    await open.press('Enter')
    await expect(popover).toBeVisible()
    await page.mouse.click(4, 4)
    await expect(popover).toBeHidden()
    await open.click()
    await popover.getByRole('button', { name: 'Close', exact: true }).click()
    await expect(popover).toBeHidden()
  })
}

test('a setting the encoder ignores stays in view, disabled, with the reason and where to change it', async ({ page }) => {
  await mockLibraries(page, library, false, { settings: { encoderMode: 'IntelQsv' } })
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#library-encoder')).toContainText('This server encodes with Intel Quick Sync. Settings it ignores are shown, with the reason.')
  for (const [label, control] of [['Maximum bitrate (kbps)', '#lib-maxbitrate'], ['Type of picture', '#lib-tune'], ['Minimum bitrate (kbps)', '#lib-minbitrate']]) {
    await expect(page.locator(control)).toBeDisabled()
    await expect(row(page, label).locator('[data-setting-reason]')).toContainText('Intel Quick Sync ignores this.')
  }
  await expect(page.getByRole('checkbox', { name: 'Extra care for dark and flat areas', exact: true })).toBeDisabled()
  await expect(page.locator('#lib-preset')).toBeEnabled()
  page.once('dialog', dialog => dialog.accept())
  await row(page, 'Type of picture').getByRole('button', { name: 'Settings → Encoding', exact: true }).click()
  await expect(page).toHaveURL(/#\/settings\/encoding$/)
})

test('with the encoder picked per job every tuning setting can be set, and the floor waits for a cap', async ({ page }) => {
  await mockLibraries(page, library, false, { settings: { encoderMode: 'Auto' } })
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#library-encoder')).toContainText('The encoder is picked for each job. Not every encoder uses every setting here.')
  await expect(page.locator('#lib-tune')).toBeEnabled()
  await expect(page.locator('#lib-minbitrate')).toBeDisabled()
  await expect(row(page, 'Minimum bitrate (kbps)').locator('[data-setting-reason]')).toHaveText('Set a maximum bitrate first. A floor only works below a cap.')
  await page.locator('#lib-maxbitrate').fill('8000')
  await expect(page.locator('#lib-minbitrate')).toBeEnabled()
  await page.locator('#lib-minbitrate').fill('1500')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ maxBitrateKbps: 8000, minBitrateKbps: 1500 })
})

test('the schedule is any time or between two times, and stays in view with the reason while automation is off', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/schedule')
  const when = page.getByLabel('When', { exact: true })
  await expect(when).toBeDisabled()
  await expect(when).toHaveValue('any')
  await expect(row(page, 'When').locator('[data-setting-reason]')).toHaveText('Only used when “Optimise automatically” is on. Files you queue yourself start at any time.')
  await page.getByRole('checkbox', { name: 'Optimise automatically', exact: true }).check()
  await expect(when).toBeEnabled()
  await expect(page.locator('#lib-auto-start')).toHaveCount(0)
  await when.selectOption('between')
  await expect(page.locator('#lib-auto-start')).toHaveValue('01:00')
  await expect(page.locator('#lib-auto-end')).toHaveValue('06:00')
  await page.locator('#lib-auto-end').fill('07:30')
  let saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ autoEnqueueEnabled: true, autoEnqueueWindowStart: '01:00', autoEnqueueWindowEnd: '07:30' })
  // Any time is saved the way it always was: two equal times.
  await when.selectOption('any')
  saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ autoEnqueueWindowStart: '00:00', autoEnqueueWindowEnd: '00:00' })
})

test('AI upscaling stays in view while the feature is off, disabled with where to turn it on, and keeps a saved choice', async ({ page }) => {
  const optedIn = { ...library, superResolutionEnabled: true }
  await mockLibraries(page, optedIn, false)
  await page.goto('/#/libraries/1/configure/video')
  const upscale = row(page, 'Super-resolution')
  await expect(upscale.getByRole('checkbox', { name: 'Super-resolution', exact: true })).toBeDisabled()
  await expect(upscale.locator('[data-setting-reason]')).toContainText('AI upscaling is switched off on this server.')
  await expect(upscale.getByRole('button', { name: 'Settings → AI super-resolution', exact: true })).toBeVisible()
  await expect(page.getByRole('radio', { name: /^Real-CUGAN/ })).toHaveCount(0)
  // Saving while it cannot be used keeps the library's earlier choice for when the feature returns.
  await pageTab(page, 'Which files').click()
  await page.getByLabel('Name', { exact: true }).fill('Anime')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ superResolutionEnabled: true })
})

test('with the feature on, a library has its own AI super-resolution section', async ({ page }) => {
  await mockLibraries(page, library, true)
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.getByRole('heading', { name: 'AI super-resolution (experimental)' })).toBeVisible()
  await page.getByRole('checkbox', { name: 'Super-resolution', exact: true }).check()
  await expect(row(page, 'Super-resolution').locator('[data-setting-tag]')).toHaveText('Changes the picture')
  // Opting in offers how upscaled results are checked, recommending the broken-frame check, and
  // says plainly that every upscaled result waits for review.
  const check = page.getByRole('radiogroup', { name: 'How upscaled video is checked' })
  await expect(check.getByRole('radio', { name: /^Catch broken pictures \(recommended\)/ })).toBeChecked()
  await expect(page.getByText(/Upscaled results always wait for you to review them/)).toBeVisible()
  await check.getByRole('radio', { name: /^Don’t compare pictures/ }).check()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ superResolutionEnabled: true, superResolutionQualityCheck: 'Off' })
})

test('a library chooses the model that suits its content, and only a model that offers a scale asks for one', async ({ page }) => {
  await mockLibraries(page, { ...library, superResolutionEnabled: true }, true)
  await page.goto('/#/libraries/1/configure/video')
  const model = (name: string) => page.getByRole('radio', { name: new RegExp(`^${name} For `) })
  const scale = page.locator('#library-sr-scale')
  await expect(model('Real-CUGAN')).toBeChecked()
  await expect(scale).toHaveCount(0)

  await model('Real-ESRGAN animevideov3').check()
  await expect(scale).toHaveValue('2')
  await scale.selectOption('3')

  await model('Real-ESRGAN x4plus').check()
  await expect(scale).toHaveCount(0)
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({
    superResolutionEngine: 'realesrgan', superResolutionModel: 'realesrgan-x4plus', superResolutionScale: 4,
  })
})

test('going back to Real-CUGAN clears the Real-ESRGAN choice', async ({ page }) => {
  await mockLibraries(page, {
    ...library, superResolutionEnabled: true,
    superResolutionEngine: 'realesrgan', superResolutionModel: 'realesr-animevideov3', superResolutionScale: 3,
  }, true)
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#library-sr-scale')).toHaveValue('3')

  await page.getByRole('radio', { name: /^Real-CUGAN/ }).check()

  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({
    superResolutionEnabled: true, superResolutionEngine: 'realcugan', superResolutionModel: null, superResolutionScale: null,
  })
})

test('a library can choose how strongly to reduce noise, is off until it does, and is tagged once it changes the picture', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const level = page.getByLabel('Reduce noise', { exact: true })
  await expect(level).toHaveValue('Off')
  await expect(row(page, 'Reduce noise')).toContainText('Cleans grain and tape noise. Strong can soften faces.')
  await expect(row(page, 'Reduce noise').locator('[data-setting-tag]')).toHaveCount(0)

  await level.selectOption('Light')
  await expect(row(page, 'Reduce noise').locator('[data-setting-tag]')).toHaveText('Changes the picture')

  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ noiseReduction: 'Light' })
})

test('a keyframe interval is the encoder default until a library sets whole seconds within the bounds', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const seconds = page.getByLabel('Keyframe interval', { exact: true })
  await expect(seconds).toHaveValue('')
  await expect(seconds).toHaveAttribute('placeholder', 'Encoder default')
  await expect(row(page, 'Keyframe interval')).toContainText('Longest gap between seek points. Longer is slightly smaller, slower to seek.')

  await seconds.fill('25')
  await expect(row(page, 'Keyframe interval').getByRole('alert')).toHaveText(
    'Keyframe interval must be a whole number of seconds from 1 to 20, or blank for the encoder default.')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()

  await seconds.fill('10')
  await expect(row(page, 'Keyframe interval').getByRole('alert')).toHaveCount(0)
  // It moves where a player can seek, not what the picture shows.
  await expect(row(page, 'Keyframe interval').locator('[data-setting-tag]')).toHaveCount(0)
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ keyframeIntervalSeconds: 10 })
})

test('clearing a keyframe interval saves the encoder default', async ({ page }) => {
  await mockLibraries(page, { ...library, keyframeIntervalSeconds: 10 })
  await page.goto('/#/libraries/1/configure/video')
  const seconds = page.getByLabel('Keyframe interval', { exact: true })
  await expect(seconds).toHaveValue('10')

  await seconds.fill('')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ keyframeIntervalSeconds: null })
})

test('interlaced and Dolby Vision files are left alone until a library asks, in plain choices', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/video')
  const interlaced = page.getByLabel('Interlaced video', { exact: true })
  const dolbyVision = page.getByLabel('Dolby Vision files', { exact: true })
  await expect(interlaced).toHaveValue('leave')
  await expect(interlaced.locator('option')).toHaveText(['Leave these files alone', 'Deinterlace, then encode'])
  await expect(dolbyVision).toHaveValue('skip')
  await expect(dolbyVision.locator('option')).toHaveText(['Skip them', 'Re-encode and lose Dolby Vision'])

  await interlaced.selectOption('deinterlace')
  await dolbyVision.selectOption('reencode')
  await expect(row(page, 'Dolby Vision files').locator('[data-setting-tag]')).toHaveText('Changes the picture')

  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ deinterlaceVideo: true, optimiseDolbyVision: true })
})

test('a new library keeps each file container, and an existing one shows what its preset uses', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/new/video')
  await expect(page.locator('#lib-container')).toHaveValue('source')
  await expect(page.locator('#lib-container option:checked')).toHaveText('Same as source (keeps file names)')
  await expect(row(page, 'Container').locator('[data-setting-tag]')).toHaveText('Renames some files')

  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#lib-container')).toHaveValue('mp4')
  await expect(row(page, 'Container').locator('[data-setting-tag]')).toHaveText('Renames files')
  await expect(row(page, 'Container').locator('[data-setting-origin="preset"]')).toHaveText('From Balanced')
  await expect(page.locator('#lib-container option')).toHaveText(['Same as source (keeps file names)', 'MP4', 'MKV'])
})

test('choosing a preset keeps same as source, because keeping file names is not a preset override', async ({ page }) => {
  await mockLibraries(page, { ...library, targetContainer: 'source' })
  await page.goto('/#/libraries/1/configure/video')
  await page.getByRole('group', { name: 'Preset' }).getByRole('button', { name: /Compatibility/ }).click()
  await expect(page.locator('[data-preset-state]')).toHaveText('Compatibility preset')

  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ ruleProfile: 'CompatibilityH264', targetContainer: 'source' })
})

test('a refused save folder holds Save back on every page of the editor and the callout names the problem', async ({ page }) => {
  await mockLibraries(page)
  await page.goto('/#/libraries/1/configure/schedule')
  await filesChoice(page, 'elsewhere').check()
  await page.getByRole('button', { name: 'Browse', exact: true }).click()
  const picker = page.getByRole('dialog', { name: 'Choose a folder' })
  await picker.getByRole('button', { name: 'media', exact: true }).click()
  await picker.getByRole('button', { name: 'films', exact: true }).click()
  await picker.getByRole('button', { name: 'Select folder', exact: true }).click()
  await expect(page.locator('[data-target-folder-state="insideLibrary"]')).toBeVisible()

  // The folder control is no longer on screen, but the refusal still stands.
  await page.goto('/#/libraries/1/configure/checks')

  const problem = page.getByRole('alert').getByRole('button', { name: 'The folder for optimised files can’t be used', exact: true })
  await expect(problem).toBeVisible()
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  await problem.click()
  await expect(page).toHaveURL(/configure\/schedule$/)
  await expect(page.locator('[data-target-folder-state="insideLibrary"]')).toBeVisible()
})

test('a saved library whose save folder can no longer be used is flagged on its card', async ({ page }) => {
  await mockLibraries(page, { ...library, moveOnComplete: true, targetFolder: '/media/films/optimised' })
  await page.goto('/#/libraries')
  const card = page.locator('[data-library-card="1"]')

  await expect(card.locator('[data-save-folder-refused]')).toHaveText('Save folder can’t be used')
  await expect(card.locator('[data-save-folder-hint]')).toContainText('Files from this library are not encoded until the folder is changed.')
})

test('a library saving to a usable folder is not flagged', async ({ page }) => {
  await mockLibraries(page, { ...library, moveOnComplete: true, targetFolder: '/optimised' })
  await page.goto('/#/libraries')

  await expect(page.locator('[data-library-card="1"]')).toBeVisible()
  await expect(page.locator('[data-save-folder-refused]')).toHaveCount(0)
})

test('a library saving to a folder that is only missing is not flagged, because its files still encode', async ({ page }) => {
  await mockLibraries(page, { ...library, moveOnComplete: true, targetFolder: '/unmounted/optimised' })
  await page.goto('/#/libraries')

  await expect(page.locator('[data-library-card="1"]')).toBeVisible()
  await expect(page.locator('[data-save-folder-refused]')).toHaveCount(0)
})

test('the overwrite switch says what On does as well as Off', async ({ page }) => {
  await mockLibraries(page, { ...library, moveOnComplete: true, targetFolder: '/optimised' })
  await page.goto('/#/libraries/1/configure/schedule')

  await expect(page.locator('main')).toContainText('On: the file already there is replaced for good. It does not go to Quarantine and cannot be put back.')
})

const remuxLibrary = { ...library, mediaType: 'TV', ruleProfile: 'RemuxCleanup', targetContainer: 'source', hdrHandling: null, maxHeight: null }
const remuxMode = (page: Page) => page.getByRole('radio', { name: /Just clean up containers/ })

test('a clean-up library keeps the two skip rules the server still applies, and the overview says them', async ({ page }) => {
  await mockLibraries(page, remuxLibrary)
  await page.goto('/#/libraries/1/configure/video')

  await expect(remuxMode(page)).toBeChecked()
  const skips = page.locator('#library-remux-skips')
  await expect(skips).toContainText('A clean-up without re-encoding still skips these.')
  await expect(skips.locator('#lib-hdr option')).toHaveText(['Exclude (skip HDR)', 'Preserve HDR'])
  await skips.locator('#lib-hdr').selectOption('Exclude')
  await skips.locator('#lib-maxheight').selectOption('1080')
  await pageTab(page, 'Overview').click()
  await expect(page.locator('[data-summary-line="files"]')).toContainText('Skips HDR files and video taller than 1080p.')

  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ ruleProfile: 'RemuxCleanup', hdrHandling: 'Exclude', maxHeight: 1080, targetVideoCodec: null })
})

test('choosing a clean-up clears a codec that would make it re-encode', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'TV', targetContainer: 'source' })
  await page.goto('/#/libraries/1/configure/video')
  await page.locator('#lib-codec').selectOption('av1')

  await remuxMode(page).check()
  await pageTab(page, 'Overview').click()

  await expect(page.locator('[data-summary-line="video"]')).toContainText('Cleans up each file\'s container without re-encoding.')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ ruleProfile: 'RemuxCleanup', targetVideoCodec: null })
})

test('a saved clean-up library with a codec left on it is shown as re-encoding, and choosing clean-up again clears it', async ({ page }) => {
  await mockLibraries(page, { ...remuxLibrary, targetVideoCodec: 'av1' })
  await page.goto('/#/libraries/1/configure')
  const video = page.locator('[data-summary-line="video"]')

  await expect(video).toContainText('a saved video codec (AV1) makes it re-encode video')
  await expect(video.locator('[data-summary-tag="warn"]').first()).toHaveText('Re-encodes video')
  await pageTab(page, 'Video').click()
  await remuxMode(page).click()
  await pageTab(page, 'Overview').click()

  await expect(video).not.toContainText('re-encode video')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ targetVideoCodec: null })
})

test('switching the picture check off and on again keeps custom floors and sampling', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'TV', vmafQualityGateEnabled: true, videoQualityStrategy: 'Fixed',
    minVmafHarmonicMean: 91, minVmafMin: 77, minVmafCatastrophicMin: 44, clipVmafEnabled: false, vmafFrameSubsample: 3 })
  await page.goto('/#/libraries/1/configure/video')
  const mode = page.locator('#lib-quality-mode')
  await expect(mode).toHaveValue('fixed-checked')

  await mode.selectOption('fixed-unchecked')
  await mode.selectOption('fixed-checked')

  await expect(page.locator('#lib-vmaf-harmonic')).toHaveValue('91')
  await expect(page.locator('#lib-vmaf-fifth')).toHaveValue('77')
  await expect(page.locator('#lib-vmaf-sampling')).toHaveValue('full-3')
  await mode.selectOption('fixed-unchecked')
  await mode.selectOption('target')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ videoQualityStrategy: 'AdaptiveVmaf', vmafQualityGateEnabled: true,
    minVmafHarmonicMean: 91, minVmafMin: 77, minVmafCatastrophicMin: 44, clipVmafEnabled: false, vmafFrameSubsample: 3 })
})

test('clearing the bitrate cap clears the floor that depended on it', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'TV', maxBitrateKbps: 8000, minBitrateKbps: 2000 })
  await page.goto('/#/libraries/1/configure/video')
  await expect(page.locator('#lib-minbitrate')).toHaveValue('2000')

  await page.locator('#lib-maxbitrate').fill('')

  await expect(page.locator('#lib-minbitrate')).toHaveValue('')
  await expect(page.locator('#lib-minbitrate')).toBeDisabled()
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ maxBitrateKbps: null, minBitrateKbps: null })
})

test('typing a start time equal to the end time keeps both time inputs', async ({ page }) => {
  await mockLibraries(page, { ...library, autoEnqueueEnabled: true, autoEnqueueWindowStart: '01:00', autoEnqueueWindowEnd: '06:00' })
  await page.goto('/#/libraries/1/configure/schedule')
  await expect(page.locator('#lib-window')).toHaveValue('between')

  await page.locator('#lib-auto-start').fill('06:00')

  await expect(page.locator('#lib-window')).toHaveValue('between')
  await expect(page.locator('#lib-auto-start')).toHaveValue('06:00')
  await expect(page.locator('#lib-auto-end')).toBeVisible()
  await page.locator('#lib-auto-start').fill('02:00')
  await expect(page.locator('#lib-auto-start')).toHaveValue('02:00')
})

test('a library saved with equal times opens as any time', async ({ page }) => {
  await mockLibraries(page, { ...library, autoEnqueueEnabled: true, autoEnqueueWindowStart: '03:00', autoEnqueueWindowEnd: '03:00' })
  await page.goto('/#/libraries/1/configure/schedule')

  await expect(page.locator('#lib-window')).toHaveValue('any')
  await expect(page.locator('#lib-auto-start')).toHaveCount(0)
})

test('a check that lives on another page links to its section there, not to the top of the page', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 600 })
  await mockLibraries(page, { ...library, mediaType: 'TV', vmafQualityGateEnabled: true, minVmafHarmonicMean: 93, minVmafMin: 80, minVmafCatastrophicMin: 50 })
  await page.goto('/#/libraries/1/configure/checks')

  await row(page, 'Picture quality').getByRole('button', { name: 'Video', exact: true }).click()

  await expect(page).toHaveURL(/configure\/video$/)
  await expect(page.locator('#library-quality')).toBeInViewport()
  await expect.poll(() => page.locator('main').evaluate((main) => main.scrollTop)).toBeGreaterThan(100)
})

test('a mixed library that only cleans up video still offers the surround choice for its audio files', async ({ page }) => {
  await mockLibraries(page, { ...remuxLibrary, mediaType: 'Other' })
  await page.goto('/#/libraries/1/configure/audio')

  await expect(page.locator('#library-music #lib-surround')).toBeVisible()
  await page.locator('#lib-surround').selectOption('downmix')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ downmixToStereo: true })
})

test('a mixed library that only cleans up tracks has no image checks, because it leaves images alone', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Other', ruleProfile: 'TrackCleanup', keepAudioLanguages: 'eng', imagePerceptualGateEnabled: true, minimumImagePerceptualScore: 80 })
  await page.goto('/#/libraries/1/configure/checks')
  await expect(page.locator('[data-core-checks]')).toBeVisible()
  await expect(pageTab(page, 'Images')).toHaveCount(0)
  for (const label of ['Image quality', 'Older picture check (SSIM)', 'Keep camera details and colour']) await expect(row(page, label)).toHaveCount(0)
})

test('when the server settings cannot be read, the overview warns that originals may be deleted', async ({ page }) => {
  await mockLibraries(page)
  await page.route('**/api/settings', (route) => route.fulfill({ status: 500, json: { error: 'unavailable' } }))
  await page.goto('/#/libraries/1/configure')
  const schedule = page.locator('[data-summary-line="schedule"]')

  await expect(schedule).toContainText('Optimisarr couldn’t check how long originals are kept. They may be deleted after a number of days.')
  await expect(schedule.locator('[data-summary-tag="warn"]')).toHaveText('May delete originals')
})

test('upscaling switched off for the whole server is not claimed in the overview', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'TV', superResolutionEnabled: true } as typeof library, false)
  await page.goto('/#/libraries/1/configure')

  await expect(page.locator('[data-summary-line="video"]')).not.toContainText('Upscales with AI')
})

test('music and photo libraries are tagged as renaming the files they convert', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Music' })
  await page.goto('/#/libraries/1/configure')

  await expect(page.locator('[data-summary-line="audio"]')).toContainText('A converted file gets a new extension, so its name changes.')
  await expect(page.locator('[data-summary-line="audio"] [data-summary-tag="warn"]')).toHaveText('Renames files')
})

test('opening every page of a customised library and saving sends back every setting unchanged', async ({ page }) => {
  const customised = {
    ...library, mediaType: 'TV', priority: 1, minFileSizeBytes: 209_715_200, maxHeight: 1080,
    reencodeSameCodecAboveBytes: 2_147_483_648, skipEfficientSources: false, targetVideoCodec: 'av1', targetContainer: 'mkv',
    hdrHandling: 'TonemapToSdr', optimiseDolbyVision: true, excludePaths: 'Extras\nSamples', qualityCrf: 22, encoderPreset: 'efficient',
    videoAudioCodec: 'opus', videoAudioBitrateKbps: 128, downmixToStereo: true, keepAudioLanguages: 'eng, jpn', keepSubtitleLanguages: 'eng',
    vmafQualityGateEnabled: true, videoQualityStrategy: 'Fixed', minVmafHarmonicMean: 91, minVmafMin: 77, minVmafCatastrophicMin: 44,
    clipVmafEnabled: false, vmafFrameSubsample: 3, durationTolerancePercent: 2, requireSubtitlesRetained: true, minimumSizeSavingPercent: 10,
    audioLoudnessGateEnabled: true, maxLoudnessDriftLufs: 2, audioClippingGateEnabled: true, maxTruePeakDbtp: -1,
    autoEnqueueEnabled: true, autoEnqueueWindowStart: '01:00', autoEnqueueWindowEnd: '06:00', autoReplace: true,
  }
  await mockLibraries(page, customised as typeof library)
  await page.goto('/#/libraries/1/configure')
  for (const name of ['Which files', 'Video', 'Audio & subtitles', 'Checks', 'Schedule & replace', 'Overview']) {
    await pageTab(page, name).click()
    await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
  }

  // One edit, to have something to save. Everything else must come back as it was loaded.
  await pageTab(page, 'Which files').click()
  await page.locator('#lib-name').fill('Films renamed')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  const body = (await saved).postDataJSON() as Record<string, unknown>

  expect(body.name).toBe('Films renamed')
  const { id: _id, name: _name, fileCount: _fileCount, lastAutoEnqueueAt: _last, ...expected } = customised
  for (const [key, value] of Object.entries(expected)) expect(body[key], key).toEqual(value)
})

test('Browse falls back to the default root when an existing library path no longer exists', async ({ page }) => {
  await mockLibraries(page, { ...library, path: '/missing/old-films' })
  await page.route('**/api/fs/browse**', async (route: Route) => {
    const folder = new URL(route.request().url()).searchParams.get('path')
    if (folder === '/missing/old-films') {
      return route.fulfill({
        status: 400,
        contentType: 'application/json',
        body: JSON.stringify({
          code: 'filesystem.notDirectory',
          error: 'Not a directory: /missing/old-films',
          args: { path: '/missing/old-films' },
        }),
      })
    }
    if (!folder || folder === '/') {
      return json(route, { path: '/', parent: null, directories: [{ name: 'media', path: '/media' }] })
    }
    if (folder === '/media') {
      return json(route, { path: '/media', parent: '/', directories: [{ name: 'films', path: '/media/films' }] })
    }
    return json(route, { path: folder, parent: '/media', directories: [] })
  })

  await page.goto('/#/libraries/1/configure/files')
  await page.getByRole('button', { name: 'Browse', exact: true }).click()

  const picker = page.getByRole('dialog', { name: 'Choose a folder' })
  await expect(picker.getByRole('alert')).toContainText('Not a directory: /missing/old-films')
  await expect(picker.getByRole('alert')).toContainText('Showing the default folder instead.')
  await picker.getByRole('button', { name: 'media', exact: true }).click()
  await picker.getByRole('button', { name: 'films', exact: true }).click()
  await picker.getByRole('button', { name: 'Select folder', exact: true }).click()

  await expect(page.locator('#lib-path')).toHaveValue('/media/films')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ path: '/media/films' })
})

test('Browse stays where it is when a subfolder cannot be opened, and says why', async ({ page }) => {
  await mockLibraries(page, { ...library, path: '/media' })
  await page.route('**/api/fs/browse**', async (route: Route) => {
    const folder = new URL(route.request().url()).searchParams.get('path')
    if (folder === '/media/locked') {
      return route.fulfill({
        status: 403,
        contentType: 'application/json',
        body: JSON.stringify({ code: 'filesystem.accessDenied', error: 'Access denied', args: { path: '/media/locked' } }),
      })
    }
    return json(route, { path: '/media', parent: '/', directories: [{ name: 'locked', path: '/media/locked' }] })
  })

  await page.goto('/#/libraries/1/configure/files')
  await page.getByRole('button', { name: 'Browse', exact: true }).click()
  const picker = page.getByRole('dialog', { name: 'Choose a folder' })
  await picker.getByRole('button', { name: 'locked', exact: true }).click()

  await expect(picker.getByRole('alert')).toHaveText('Access denied: /media/locked')
  await expect(picker.locator('code')).toHaveText('/media')
  await expect(picker.getByRole('button', { name: 'Select folder', exact: true })).toBeEnabled()
  const accessibility = await new AxeBuilder({ page }).include('dialog').analyze()
  expect(accessibility.violations).toEqual([])
})

test('Browse shows a server failure as it is instead of opening the default folder', async ({ page }) => {
  await mockLibraries(page, { ...library, path: '/media/films' })
  let defaultRequested = false
  await page.route('**/api/fs/browse**', async (route: Route) => {
    const folder = new URL(route.request().url()).searchParams.get('path')
    if (!folder) defaultRequested = true
    return route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: 'Internal error' }) })
  })

  await page.goto('/#/libraries/1/configure/files')
  await page.getByRole('button', { name: 'Browse', exact: true }).click()
  const picker = page.getByRole('dialog', { name: 'Choose a folder' })

  await expect(picker.getByRole('alert')).toHaveText('Internal error')
  await expect(picker.getByRole('button', { name: 'Select folder', exact: true })).toBeDisabled()
  expect(defaultRequested).toBe(false)
})

const cleanupLibrary = { ...library, mediaType: 'Film', ruleProfile: 'TrackCleanup', keepAudioLanguages: 'eng' }
const trackSavingPercent = (page: Page) => page.getByRole('spinbutton', { name: 'Minimum share of the file, in percent', exact: true })
const trackSavingSize = (page: Page) => page.getByRole('spinbutton', { name: 'Minimum size, in GB', exact: true })

test('a track cleanup library has no minimum saving until one is set, then saves both parts', async ({ page }) => {
  await mockLibraries(page, cleanupLibrary)
  await page.goto('/#/libraries/1/configure/files')
  const row = page.locator('[data-setting-row="Minimum saving"]')
  await expect(row).toContainText('Leave both blank to clean up every file.')
  await expect(trackSavingPercent(page)).toHaveValue('')
  await expect(trackSavingSize(page)).toHaveValue('')

  await trackSavingPercent(page).fill('5')
  await trackSavingSize(page).fill('1')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ minimumTrackRemovalSavingPercent: 5, minimumTrackRemovalSavingBytes: 1_073_741_824 })
  await page.reload()
  await expect(trackSavingPercent(page)).toHaveValue('5')
  await expect(trackSavingSize(page)).toHaveValue('1')
  await expect(page.getByRole('button', { name: 'Save', exact: true })).toBeDisabled()
})

test('clearing a minimum saving saves none', async ({ page }) => {
  await mockLibraries(page, { ...cleanupLibrary, minimumTrackRemovalSavingPercent: 5, minimumTrackRemovalSavingBytes: 1_073_741_824 })
  await page.goto('/#/libraries/1/configure/files')
  await trackSavingPercent(page).fill('')
  await trackSavingSize(page).fill('')
  const saved = savedRequest(page)
  await page.getByRole('button', { name: 'Save', exact: true }).click()
  expect((await saved).postDataJSON()).toMatchObject({ minimumTrackRemovalSavingPercent: null, minimumTrackRemovalSavingBytes: null })
})

test('a remux clean-up offers the minimum for files already in its container', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Film', ruleProfile: 'RemuxCleanup' })
  await page.goto('/#/libraries/1/configure/files')
  await expect(page.locator('[data-setting-row="Minimum saving"]')).toContainText('For a file already in the target container')
})

test('a library that re-encodes does not offer the minimum saving', async ({ page }) => {
  await mockLibraries(page, { ...library, mediaType: 'Film' })
  await page.goto('/#/libraries/1/configure/files')
  await expect(page.locator('[data-setting-row="Skip files that have more than one name (hardlinks)"]')).toBeVisible()
  await expect(page.locator('[data-setting-row="Minimum saving"]')).toHaveCount(0)
})

test('the minimum saving fits a phone without horizontal overflow', async ({ page }) => {
  await page.setViewportSize({ width: 375, height: 667 })
  await mockLibraries(page, { ...cleanupLibrary, minimumTrackRemovalSavingPercent: 5 })
  await page.goto('/#/libraries/1/configure/files')
  await expect(trackSavingPercent(page)).toBeVisible()
  await expect(trackSavingSize(page)).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= document.documentElement.clientWidth)).toBe(true)
  const accessibility = await new AxeBuilder({ page }).include('[data-setting-row="Minimum saving"]').analyze()
  expect(accessibility.violations).toEqual([])
})

test('a library with originals still in Quarantine is kept, and the page says what to do first', async ({ page }) => {
  await mockLibraries(page)
  await page.route('**/api/libraries/1', async (route) => {
    if (route.request().method() !== 'DELETE') return route.fallback()
    await route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({
      code: 'library.delete.originalsInQuarantine', error: 'English fallback', args: { count: 3 } }) })
  })
  let asked = ''
  page.on('dialog', (dialog) => { asked = dialog.message(); void dialog.accept() })
  await page.goto('/#/libraries')

  await page.getByRole('button', { name: /^More actions/ }).first().click()
  await page.getByRole('menuitem', { name: 'Delete', exact: true }).click()

  await expect(page.locator('main').getByRole('alert')).toContainText(
    'Originals from this library that can still be restored: 3. Approve or restore them in Quarantine, then delete the library.')
  expect(asked).toContain('stops any unfinished jobs')
  await expect(page.getByText('Films', { exact: true }).first()).toBeVisible()
})
