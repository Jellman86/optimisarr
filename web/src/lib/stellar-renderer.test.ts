/// <reference lib="dom" />
import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { createCanvas, loadImage, type Canvas } from '@napi-rs/canvas'
import { createStellarRenderer, type StellarDetail } from './stellar-renderer.ts'
import { createActivityMotion } from './activity-motion.ts'

const makeCanvas = () => createCanvas(1, 1) as unknown as HTMLCanvasElement
const pixels = (canvas: CanvasImageSource) => {
  const c = canvas as unknown as Canvas
  return { data: c.getContext('2d').getImageData(0, 0, c.width, c.height).data, size: c.width }
}
const luminance = (r: number, g: number, b: number) => {
  const f = (c: number) => { c /= 255; return c <= .03928 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4 }
  return .2126 * f(r) + .7152 * f(g) + .0722 * f(b)
}
const contrast = (a: number, b: number) => (Math.max(a, b) + .05) / (Math.min(a, b) + .05)
// Median, so a star inside the patch cannot decide what colour a face is.
function faceLuminance(image: ReturnType<typeof pixels>, fx: number, fy: number) {
  const { data, size } = image, r = Math.round(size * .05), values: number[] = []
  for (let y = Math.round(fy * size) - r; y <= Math.round(fy * size) + r; y++)
    for (let x = Math.round(fx * size) - r; x <= Math.round(fx * size) + r; x++) {
      const o = (y * size + x) * 4
      values.push(luminance(data[o], data[o + 1], data[o + 2]))
    }
  return values.sort((a, b) => a - b)[values.length >> 1]
}
// Face centres of the isometric cube as the renderer frames it.
const TOP = [.5, .325], LEFT = [.345, .59], RIGHT = [.655, .59]
const resting = (overrides: Partial<{ time: number, activity: number, flow: number, drift: number }> = {}) =>
  ({ mode: 'rest' as const, time: 4, activity: 0, flow: 0, drift: .3, ...overrides })

test('the cube is lit from above and all three planes stay separable as the sky travels', () => {
  const renderer = createStellarRenderer(makeCanvas)
  for (const dark of [true, false]) for (const drift of [0, 2, 5, 9]) {
    // 80 px is the smallest the app draws it: the collapsed rail's 40 px mark at 2x.
    for (const detail of ['full', 'reduced'] as StellarDetail[]) {
      const image = pixels(renderer.render(resting({ drift }), dark, detail === 'full' ? 288 : 80, detail))
      const [top, left, right] = [TOP, LEFT, RIGHT].map(([x, y]) => faceLuminance(image, x, y))
      const label = `${dark ? 'dark' : 'light'} ${detail} at drift ${drift}`
      assert.ok(top > left && left > right, `${label}: light falls from above (${top}, ${left}, ${right})`)
      assert.ok(contrast(top, left) >= 1.6, `${label}: top separates from left`)
      assert.ok(contrast(left, right) >= 1.5, `${label}: left separates from right`)
    }
  }
  renderer.destroy()
})

// Both application marks occupy the same share of their frame, so switching styles in Settings
// changes the picture, not the size of the thing in the sidebar.
test('the cube occupies the same footprint as the Precession mark', async () => {
  const bounds = (image: ReturnType<typeof pixels>) => {
    const { data, size } = image
    let top = size, bottom = 0, left = size, right = 0
    for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) if (data[(y * size + x) * 4 + 3] > 200) {
      top = Math.min(top, y); bottom = Math.max(bottom, y); left = Math.min(left, x); right = Math.max(right, x)
    }
    return { height: (bottom - top) / size, width: (right - left) / size, centreX: (left + right) / 2 / size, centreY: (top + bottom) / 2 / size }
  }
  const precessionStill = await loadImage(new URL('../../public/brand/dark-steady.webp', import.meta.url).pathname)
  const flat = createCanvas(precessionStill.width, precessionStill.height)
  flat.getContext('2d').drawImage(precessionStill, 0, 0)
  const precession = bounds(pixels(flat as unknown as CanvasImageSource))
  const renderer = createStellarRenderer(makeCanvas)
  for (const dark of [true, false]) {
    const stellar = bounds(pixels(renderer.render(resting(), dark, 288)))
    assert.ok(Math.abs(stellar.height - precession.height) < 0.03, `height ${stellar.height} vs Precession ${precession.height}`)
    assert.ok(Math.abs(stellar.width - precession.width) < 0.03, `width ${stellar.width} vs Precession ${precession.width}`)
    assert.ok(Math.abs(stellar.centreX - 0.5) < 0.02 && Math.abs(stellar.centreY - 0.5) < 0.02, 'the mark is centred')
  }
  renderer.destroy()
})

test('at rest every star is home, whatever work did to the flow', () => {
  const renderer = createStellarRenderer(makeCanvas)
  const home = Buffer.from(pixels(renderer.render(resting(), true, 288)).data)
  const afterWork = Buffer.from(pixels(renderer.render(resting({ flow: 3.7 }), true, 288)).data)
  assert.ok(afterWork.equals(home))
  const working = Buffer.from(pixels(renderer.render(resting({ flow: 3.7, activity: 1 }), true, 288)).data)
  assert.ok(!working.equals(home), 'activity moves the stars')
  renderer.destroy()
})

test('the sky is identical across renderers, so committed stills match the live icon', () => {
  const a = createStellarRenderer(makeCanvas), b = createStellarRenderer(makeCanvas)
  const motion = createActivityMotion()
  for (let i = 0; i < 180; i++) motion.step(1 / 60, true)
  for (const dark of [true, false])
    assert.ok(Buffer.from(pixels(a.render(motion, dark, 288)).data).equals(Buffer.from(pixels(b.render(motion, dark, 288)).data)))
  a.destroy(); b.destroy()
})

// Some browser Canvas implementations ignore filter assignments entirely.
test('stellar rendering is identical with and without Canvas filter support', () => {
  const plain = createStellarRenderer(makeCanvas)
  const filterless = createStellarRenderer(() => {
    const canvas = createCanvas(1, 1)
    Object.defineProperty(canvas.getContext('2d'), 'filter', { get: () => 'none', set: () => {} })
    return canvas as unknown as HTMLCanvasElement
  })
  for (const dark of [false, true]) {
    const expected = Buffer.from(pixels(plain.render(resting(), dark, 288)).data)
    assert.ok(Buffer.from(pixels(filterless.render(resting(), dark, 288)).data).equals(expected))
  }
  plain.destroy(); filterless.destroy()
})
