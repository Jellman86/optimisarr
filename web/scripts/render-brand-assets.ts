// Run npm run brand:assets from web. The documentation GIFs also need FFmpeg.
import { createCanvas, type Canvas } from '@napi-rs/canvas'
import { execFileSync } from 'node:child_process'
import { mkdir, writeFile } from 'node:fs/promises'
import { fileURLToPath } from 'node:url'
import { colourSchemes } from '../src/lib/theme.ts'
import { brandAsset } from '../src/lib/brand-style.ts'
import { createMediaIconRenderer, pulseCycle } from '../src/lib/media-icons.ts'

const assets = new URL('../public/', import.meta.url)
const mac = new URL('../../sidecars/macos/', import.meta.url)
const windows = new URL('../../sidecars/windows/src/Optimisarr.Sidecar.Tray/Resources/', import.meta.url)
const native = [new URL('Sources/OptimisarrSidecar/Resources/', mac), windows]
const renderer = createMediaIconRenderer(() => createCanvas(1, 1) as unknown as HTMLCanvasElement)

function mark(size: number, dark: boolean, phase = 0, compact = false, scheme: typeof colourSchemes[number] = 'pulse'): Canvas {
  return renderer.render({ activity: 1, flow: phase * pulseCycle }, dark, size, scheme, compact) as unknown as Canvas
}

function idle(size: number, dark: boolean, compact = false, scheme: typeof colourSchemes[number] = 'pulse'): Canvas {
  return renderer.render({ activity: 0, flow: 0 }, dark, size, scheme, compact) as unknown as Canvas
}

function schemePrefix(scheme: typeof colourSchemes[number]): string {
  return scheme === 'pulse' ? '' : scheme[0].toUpperCase() + scheme.slice(1)
}

function appIcon(size: number) {
  const tile = createCanvas(size, size)
  const ctx = tile.getContext('2d')
  ctx.fillStyle = '#19191e'
  ctx.beginPath()
  ctx.roundRect(0, 0, size, size, size * .225)
  ctx.fill()
  const inset = size * .06
  ctx.drawImage(idle(size * 2, true, size <= 48), inset, inset, size - 2 * inset, size - 2 * inset)
  return tile.toBuffer('image/png')
}

for (const scheme of colourSchemes) for (const dark of [true, false]) for (const working of [false, true]) {
  const frame = { activity: Number(working), flow: working ? pulseCycle / 2 : 0 }
  for (const compact of [false, true]) {
    const file = new URL(brandAsset(dark, working, compact, scheme).slice(1), assets)
    await mkdir(new URL('.', file), { recursive: true })
    const icon = renderer.render(frame, dark, compact ? 64 : 288, scheme) as unknown as Canvas
    await writeFile(file, compact ? icon.toBuffer('image/png') : icon.toBuffer('image/webp', 88))
  }
}

if (process.argv.includes('--web-only')) {
  renderer.destroy()
  process.exit(0)
}

for (const palette of colourSchemes) {
  const prefix = schemePrefix(palette)
  for (const dark of [true, false]) {
    // The two native players share an 11 x 8 atlas, with separate resting artwork per colour scheme.
    const sheet = createCanvas(11 * 48, 8 * 48)
    const context = sheet.getContext('2d')
    for (let i = 0; i < 88; i++) {
      const frame = mark(192, dark, i / 44, true, palette)
      context.drawImage(frame, i % 11 * 48, Math.floor(i / 11) * 48, 48, 48)
    }
    const suffix = prefix + (dark ? '.png' : 'Light.png')
    for (const root of native) {
      await writeFile(new URL('BrandMark' + suffix, root), idle(1024, dark, true, palette).toBuffer('image/png'))
      await writeFile(new URL('BrandMotion' + suffix, root), sheet.toBuffer('image/png'))
    }

    if (palette === 'pulse' && !process.argv.includes('--skip-gifs')) {
      const mode = dark ? 'dark' : 'light'
      const gif = new URL('../../docs/images/optimisarr-pulse-working-' + mode + '.gif', import.meta.url)
      const images = Array.from({ length: 96 }, (_, i) => mark(192, dark, i / 96).toBuffer('image/png'))
      execFileSync('ffmpeg', ['-loglevel', 'error', '-y', '-framerate', '20', '-f', 'image2pipe', '-i', '-',
        '-filter_complex', 'split[a][b];[a]palettegen[p];[b][p]paletteuse=dither=bayer', '-loop', '0', fileURLToPath(gif)],
        { input: Buffer.concat(images) })
    }
  }
}
await writeFile(new URL('favicon.png', assets), idle(32, true, true).toBuffer('image/png'))
await writeFile(new URL('favicon-192.png', assets), appIcon(192))
await writeFile(new URL('apple-touch-icon.png', assets), appIcon(180))
await writeFile(new URL('Resources/AppIcon.png', mac), appIcon(1024))
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
const frames = sizes.map(appIcon)
renderer.destroy()

// A single ICO directory with a PNG payload for each resolution.
const header = Buffer.alloc(6 + 16 * frames.length)
header.writeUInt16LE(1, 2)
header.writeUInt16LE(frames.length, 4)
let offset = header.length
frames.forEach((frame, index) => {
  const at = 6 + index * 16
  header[at] = header[at + 1] = sizes[index] === 256 ? 0 : sizes[index]
  header.writeUInt16LE(1, at + 4)
  header.writeUInt16LE(32, at + 6)
  header.writeUInt32LE(frame.length, at + 8)
  header.writeUInt32LE(offset, at + 12)
  offset += frame.length
})
await writeFile(new URL('AppIcon.ico', windows), Buffer.concat([header, ...frames]))
