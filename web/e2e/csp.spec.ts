import { expect, test, type Browser, type Page, type Route } from '@playwright/test'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import * as fixtures from '../scripts/docs-fixtures.mjs'
import { json, mockApp } from './helpers/audit-app'

type CspViolation = {
  blockedURI: string
  effectiveDirective: string
  violatedDirective: string
  sourceFile: string
  lineNumber: number
}

const repoRoot = resolve(import.meta.dirname, '..', '..')

function readCSharpConst(relativePath: string, name: string): string {
  const source = readFileSync(resolve(repoRoot, relativePath), 'utf8')
  const match = source.match(new RegExp(`public\\s+const\\s+string\\s+${name}\\s*=\\s*"([^"]+)"`))
  if (!match) throw new Error(`Could not find const ${name} in ${relativePath}`)
  return match[1]
}

const SERVER_HEADERS = {
  'x-content-type-options': readCSharpConst('src/Optimisarr.Api/Security/SecurityHeaders.cs', 'XContentTypeOptions'),
  'x-frame-options': readCSharpConst('src/Optimisarr.Api/Security/SecurityHeaders.cs', 'XFrameOptions'),
  'referrer-policy': readCSharpConst('src/Optimisarr.Api/Security/SecurityHeaders.cs', 'ReferrerPolicy'),
  'permissions-policy': readCSharpConst('src/Optimisarr.Api/Security/SecurityHeaders.cs', 'PermissionsPolicy'),
  'content-security-policy': readCSharpConst('src/Optimisarr.Api/Security/SecurityHeaders.cs', 'ContentSecurityPolicy'),
}

const SIDECAR_HEADERS = {
  'x-content-type-options': 'nosniff',
  'x-frame-options': 'DENY',
  'referrer-policy': 'no-referrer',
  'permissions-policy': readCSharpConst('sidecars/linux/src/Optimisarr.Sidecar.Linux/DashboardHost.cs', 'PermissionsPolicy'),
  'content-security-policy': readCSharpConst('sidecars/linux/src/Optimisarr.Sidecar.Linux/DashboardHost.cs', 'ContentSecurityPolicy'),
}

// 1x1 transparent PNG and minimal silent WAV for media element checks without external fetches.
const ONE_PIXEL_PNG = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==',
  'base64',
)
const SILENT_WAV = (() => {
  const buf = Buffer.alloc(44 + 1600)
  buf.write('RIFF', 0); buf.writeUInt32LE(buf.length - 8, 4); buf.write('WAVEfmt ', 8)
  buf.writeUInt32LE(16, 16); buf.writeUInt16LE(1, 20); buf.writeUInt16LE(1, 22)
  buf.writeUInt32LE(8000, 24); buf.writeUInt32LE(16000, 28)
  buf.writeUInt16LE(2, 32); buf.writeUInt16LE(16, 34); buf.write('data', 36)
  buf.writeUInt32LE(1600, 40)
  return buf
})()

async function createPlayableWebm(browser: Browser): Promise<Buffer> {
  const helperPage = await browser.newPage()
  try {
    const base64 = await helperPage.evaluate(async () => {
      const canvas = document.createElement('canvas')
      canvas.width = 64
      canvas.height = 36
      const ctx = canvas.getContext('2d')!
      const draw = () => {
        ctx.fillStyle = '#305d79'
        ctx.fillRect(0, 0, 64, 36)
      }
      draw()
      const chunks: BlobPart[] = []
      const stream = canvas.captureStream(10)
      const recorder = new MediaRecorder(stream, { mimeType: 'video/webm;codecs=vp8' })
      const encoded = new Promise<string>((resolveBlob, rejectBlob) => {
        recorder.onerror = () => rejectBlob(new Error('Synthetic WebM recording failed'))
        recorder.ondataavailable = (event) => chunks.push(event.data)
        recorder.onstop = async () => {
          const bytes = new Uint8Array(await new Blob(chunks).arrayBuffer())
          let binary = ''
          for (const byte of bytes) binary += String.fromCharCode(byte)
          resolveBlob(btoa(binary))
        }
      })
      recorder.start()
      const timer = setInterval(draw, 100)
      await new Promise((r) => setTimeout(r, 350))
      clearInterval(timer)
      recorder.stop()
      const result = await encoded
      stream.getTracks().forEach((track) => track.stop())
      return result
    })
    return Buffer.from(base64, 'base64')
  } finally {
    await helperPage.close()
  }
}

function fulfillRangeMedia(route: Route, body: Buffer, contentType: string) {
  const range = route.request().headers()['range']
  if (range) {
    const match = range.match(/bytes=(\d+)-(\d*)/)
    if (match) {
      const start = Number(match[1])
      const end = match[2] ? Math.min(Number(match[2]), body.length - 1) : body.length - 1
      const slice = body.subarray(start, end + 1)
      return route.fulfill({
        status: 206,
        contentType,
        headers: {
          'Accept-Ranges': 'bytes',
          'Content-Range': `bytes ${start}-${end}/${body.length}`,
          'Content-Length': String(slice.length),
        },
        body: slice,
      })
    }
  }
  return route.fulfill({
    status: 200,
    contentType,
    headers: { 'Accept-Ranges': 'bytes', 'Content-Length': String(body.length) },
    body,
  })
}

async function attachSecurityHarness(page: Page, securityHeaders: Record<string, string>) {
  const cspConsoleMessages: string[] = []
  const pageErrors: string[] = []

  await page.addInitScript(() => {
    const violations: CspViolation[] = []
    ;(window as unknown as { __cspViolations: CspViolation[] }).__cspViolations = violations
    document.addEventListener('securitypolicyviolation', (event) => {
      violations.push({
        blockedURI: event.blockedURI,
        effectiveDirective: event.effectiveDirective,
        violatedDirective: event.violatedDirective,
        sourceFile: event.sourceFile,
        lineNumber: event.lineNumber,
      })
    })
  })

  page.on('console', (message) => {
    const text = message.text()
    if (/content security policy|securitypolicyviolation|permissions-policy|refused to (load|execute|apply|connect|frame)/i.test(text)) {
      cspConsoleMessages.push(`[${message.type()}] ${text}`)
    }
  })
  page.on('pageerror', (error) => pageErrors.push(error.message))

  // Inject the exact ASP.NET Core security headers on HTML document responses served by Vite.
  await page.route('**/*', async (route: Route) => {
    if (route.request().resourceType() !== 'document') {
      await route.fallback()
      return
    }
    const response = await route.fetch()
    await route.fulfill({
      response,
      headers: {
        ...response.headers(),
        ...securityHeaders,
      },
    })
  })

  return {
    async violations(): Promise<CspViolation[]> {
      return page.evaluate(() => (window as unknown as { __cspViolations?: CspViolation[] }).__cspViolations ?? [])
    },
    cspConsoleMessages,
    pageErrors,
  }
}

test('enforced CSP allows external theme-boot.js and blocks injected inline scripts', async ({ page }) => {
  const harness = await attachSecurityHarness(page, SERVER_HEADERS)
  await mockApp(page)
  await page.emulateMedia({ colorScheme: 'dark' })

  const response = await page.goto('/#/')
  expect(response?.headers()['content-security-policy']).toBe(SERVER_HEADERS['content-security-policy'])
  expect(response?.headers()['permissions-policy']).toBe(SERVER_HEADERS['permissions-policy'])
  await expect(page.locator('html')).toHaveClass(/\bdark\b/)
  await expect(page.locator('html')).toHaveAttribute('data-scheme', 'pulse')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  expect(await harness.violations()).toEqual([])
  expect(harness.cspConsoleMessages).toEqual([])
  expect(harness.pageErrors).toEqual([])

  // Prove the header is actively enforced in Chromium: an inline script must be blocked.
  const executed = await page.evaluate(() => {
    ;(window as unknown as { __inlineRan?: boolean }).__inlineRan = false
    const script = document.createElement('script')
    script.textContent = 'window.__inlineRan = true;'
    document.head.appendChild(script)
    return (window as unknown as { __inlineRan?: boolean }).__inlineRan
  })
  expect(executed).toBe(false)
  await expect.poll(async () => (await harness.violations()).length).toBeGreaterThan(0)
  const recorded = await harness.violations()
  expect(recorded[0].effectiveDirective).toMatch(/^script-src/)
})

test('zero CSP violations or console errors across Dashboard, Libraries, Queue, Quarantine, Calibration, and Settings/About', async ({ page, browser }) => {
  const playableWebm = await createPlayableWebm(browser)
  const harness = await attachSecurityHarness(page, SERVER_HEADERS)
  let mockedSignalRConnected = false
  await mockApp(page)

  // Playwright routeWebSocket mocks the SignalR server socket in the Vite harness while letting
  // Chromium open a real same-origin ws:// connection and verify connect-src 'self' permits it.
  await page.routeWebSocket('**/hubs/jobs?*', (socket) => {
    socket.onMessage((message) => {
      if (String(message).includes('"protocol"')) {
        mockedSignalRConnected = true
        socket.send('{}\u001e')
      }
    })
  })

  // Extend the shared mock with export, log download, range-capable media, and an audio calibration session.
  const calibrationId = '11111111-1111-1111-1111-111111111111'
  const calibrationSession = {
    id: calibrationId,
    libraryId: 1,
    mediaFileId: 1,
    source: fixtures.files[0].relativePath,
    mediaKind: 'Audio',
    status: 'Comparing',
    preparationProgress: 1,
    preparationState: 'Ready',
    error: null,
    result: null,
    variants: ['ORIGINAL', 'A'].map((name, index) => ({
      name,
      isOriginal: index === 0,
      diagnostics: null,
      samples: [{
        sampleNumber: 1,
        sampleCount: 1,
        durationSeconds: 1,
        url: `/api/calibration/${calibrationId}/variants/${name}/samples/0/content`,
        startSeconds: 0,
        gainDb: 0,
      }],
    })),
  }
  await page.route('**/api/**', async (route: Route) => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/settings/export') {
      return json(route, { version: 1, exportedAt: fixtures.when, settings: fixtures.settings, libraries: [] })
    }
    if (path === '/api/jobs/2/log') {
      return route.fulfill({ status: 200, contentType: 'text/plain; charset=utf-8', body: '2026-12-30T10:00:00Z INFO Queued\n' })
    }
    if (/^\/api\/replacements\/\d+\/(original|replacement)\/content$/.test(path)) {
      return fulfillRangeMedia(route, playableWebm, 'video/webm')
    }
    if (path.endsWith('/content')) {
      return fulfillRangeMedia(route, SILENT_WAV, 'audio/wav')
    }
    if (path === '/api/libraries/1/calibration' && route.request().method() === 'POST') {
      return json(route, calibrationSession)
    }
    if (path === `/api/calibration/${calibrationId}` && route.request().method() === 'DELETE') {
      return route.fulfill({ status: 204 })
    }
    if (path === '/api/calibration' || path === `/api/calibration/${calibrationId}`) {
      return json(route, calibrationSession)
    }
    await route.fallback()
  })

  // 1. Dashboard (same-origin WebSocket, artwork, charts, language selector inline SVG flags)
  await page.goto('/#/')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await expect.poll(() => mockedSignalRConnected).toBe(true)
  const languageTrigger = page.getByRole('button', { name: /^Language/ }).first()
  if (await languageTrigger.isVisible()) {
    await languageTrigger.click()
    await expect(page.getByRole('listbox', { name: 'Language' })).toBeVisible()
    await page.keyboard.press('Escape')
  }

  // 2. Libraries (overview + configuration)
  await page.goto('/#/libraries')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.goto('/#/libraries/1/configure')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()

  // 3. Queue (list + detail + log dialog blob download)
  await page.goto('/#/queue')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.goto('/#/queue/2')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  const openLogButton = page.getByRole('button', { name: 'Open log' }).first()
  await expect(openLogButton).toBeVisible()
  await openLogButton.click()
  const logDialog = page.getByRole('dialog')
  await expect(logDialog).toBeVisible()
  const logDownload = page.waitForEvent('download')
  await logDialog.getByRole('button', { name: 'Download' }).click()
  await page.getByRole('menuitem', { name: 'As text' }).click()
  expect((await logDownload).suggestedFilename()).toBe('optimisarr-job-2.log')
  await page.keyboard.press('Escape')

  // 4. Quarantine (list + review with real playable <video> MediaCompare over Range requests)
  await page.goto('/#/quarantine')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.goto('/#/quarantine/1')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await expect(page.locator('video')).toHaveCount(2)
  await expect.poll(async () => page.locator('video').evaluateAll(
    (videos) => videos.every((v) => (v as HTMLVideoElement).readyState >= 1),
  )).toBe(true)

  // 5. Calibration (Personal quality check with real playable <audio> metadata load)
  await page.goto('/#/libraries/1/quality-check')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.getByRole('button', { name: /Prepare|Start/i }).first().click()
  await expect(page.locator('audio')).toHaveCount(2)
  await expect.poll(async () => page.locator('audio').evaluateAll(
    (audios) => audios.every((a) => (a as HTMLAudioElement).readyState >= 1),
  )).toBe(true)

  // 6. Settings (overview + System with config backup blob export + About)
  await page.goto('/#/settings')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await page.goto('/#/settings/system')
  await expect(page.getByRole('heading', { level: 1, name: 'System' })).toBeVisible()
  const backupDownload = page.waitForEvent('download')
  await page.locator('#global-backup button').first().click()
  expect((await backupDownload).suggestedFilename()).toMatch(/^optimisarr-config-\d{4}-\d{2}-\d{2}\.json$/)

  await page.goto('/#/settings/about')
  await expect(page.getByRole('heading', { level: 1, name: 'About' })).toBeVisible()

  expect(await harness.violations()).toEqual([])
  expect(harness.cspConsoleMessages).toEqual([])
  expect(harness.pageErrors).toEqual([])
})

test('zero CSP violations or console errors on Setup wizard', async ({ page }) => {
  const harness = await attachSecurityHarness(page, SERVER_HEADERS)
  await mockApp(page)

  // Override setup state so the first-run Setup wizard is active.
  await page.route('**/api/**', async (route: Route) => {
    const path = new URL(route.request().url()).pathname
    if (path === '/api/setup') {
      return json(route, { version: 1, completedStep: 0, currentStep: 1, stepCount: 5, completed: false })
    }
    if (path === '/api/setup/readiness') {
      return json(route, {
        databaseAvailable: true,
        ready: true,
        platform: 'compose',
        paths: [
          { name: 'Config', role: 'config', libraryId: null, path: '/config', exists: true, readable: true, writable: true, issue: 'none', fileSystemId: 'dev', mountId: '1', mountPoint: '/', fileSystemType: 'ext4', availableBytes: 100_000_000_000, totalBytes: 200_000_000_000, requiredFreeBytes: null },
          { name: 'Work', role: 'work', libraryId: null, path: '/work', exists: true, readable: true, writable: true, issue: 'none', fileSystemId: 'dev', mountId: '1', mountPoint: '/', fileSystemType: 'ext4', availableBytes: 100_000_000_000, totalBytes: 200_000_000_000, requiredFreeBytes: null },
          { name: 'Quarantine', role: 'quarantine', libraryId: null, path: '/trash', exists: true, readable: true, writable: true, issue: 'none', fileSystemId: 'dev', mountId: '1', mountPoint: '/', fileSystemType: 'ext4', availableBytes: 100_000_000_000, totalBytes: 200_000_000_000, requiredFreeBytes: null },
        ],
        storageRelationships: [],
        tools: fixtures.tools,
        recommendation: {
          encoderMode: 'IntelQsv',
          hardwareDecode: true,
          vmafTier: 'Keep',
          scheduleStart: '01:00',
          scheduleEnd: '06:00',
          encoderReason: 'intel',
          vmafReason: 'cpu-cost',
        },
      })
    }
    await route.fallback()
  })

  await page.goto('/#/setup')
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible()
  await expect(page.getByText(/Step 1 of 5/i)).toBeVisible()

  expect(await harness.violations()).toEqual([])
  expect(harness.cspConsoleMessages).toEqual([])
  expect(harness.pageErrors).toEqual([])
})

test('zero CSP violations or console errors on the Linux sidecar page', async ({ page }) => {
  const harness = await attachSecurityHarness(page, SIDECAR_HEADERS)
  await page.route('**/api/sidecar/status', (route) => route.fulfill({
    json: {
      name: 'Quark',
      state: 'Working',
      serverAddress: 'https://optimisarr.example',
      scratchPath: '/work',
      storage: { kind: 'RAM', freeBytes: 6 * 1024 ** 3, totalBytes: 8 * 1024 ** 3 },
      concurrency: 1,
      capabilities: { videoEncoders: ['hevc_qsv'], hardwareDecoders: ['qsv'], vmaf: 'Cpu' },
      jobs: [{
        jobId: 42,
        title: 'Test clip',
        encoder: 'hevc_qsv',
        stage: 'Encoding',
        encodedSeconds: 12,
        sourceBytes: 123456789,
        outputExtension: 'mkv',
        hardwareDecoder: 'qsv',
        previewRevision: 1,
        hasArtwork: true,
        startedAt: new Date().toISOString(),
        sourceMedia: { videoCodec: 'h264', width: 1920, height: 1080, durationSeconds: 100, audioCodecs: 'aac', pixelFormat: 'yuv420p' },
      }],
      recent: [],
      version: '0.2.32',
      brandStyle: 'pulse',
      colourScheme: 'pulse',
      update: null,
      pairing: { required: false, configuredServer: null, inProgress: false, problem: null },
      metrics: { cpuPercent: 37.4, gpuPercent: 62.1, gpuEngine: 'Video', sampledAt: new Date().toISOString() },
    },
  }))
  await page.route('**/api/sidecar/jobs/42/artwork', (route) => route.fulfill({ contentType: 'image/png', body: ONE_PIXEL_PNG }))
  await page.route('**/api/sidecar/jobs/42/preview*', (route) => route.fulfill({ contentType: 'image/png', body: ONE_PIXEL_PNG }))

  await page.emulateMedia({ colorScheme: 'dark' })
  const response = await page.goto('/sidecar.html')
  expect(response?.headers()['content-security-policy']).toBe(SIDECAR_HEADERS['content-security-policy'])
  await expect(page.locator('html')).toHaveClass(/\bdark\b/)
  await expect(page.getByRole('article', { name: 'Test clip' })).toBeVisible()

  expect(await harness.violations()).toEqual([])
  expect(harness.cspConsoleMessages).toEqual([])
  expect(harness.pageErrors).toEqual([])
})
