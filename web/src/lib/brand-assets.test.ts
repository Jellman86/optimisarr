import { strict as assert } from 'node:assert'
import { statSync, readdirSync } from 'node:fs'
import { test } from 'node:test'
import { colourSchemes } from './theme.ts'
import { brandAsset } from './brand-style.ts'
import { createMediaIconRenderer, pulseCycle } from './media-icons.ts'

for (const scheme of colourSchemes) for (const dark of [true, false]) for (const working of [true, false]) {
  test(`${scheme} ${dark ? 'dark' : 'light'} ${working ? 'excited' : 'steady'} artwork matches the live wave and icon budgets`, async () => {
    const { createCanvas, loadImage } = await import('@napi-rs/canvas')
    const renderer = createMediaIconRenderer(() => createCanvas(1, 1) as unknown as HTMLCanvasElement)
    const coverage = []
    for (const compact of [false, true]) {
      const path = brandAsset(dark, working, compact, scheme)
      const url = new URL('../../public' + path, import.meta.url)
      assert.ok(statSync(url).size < (compact ? 15_000 : 30_000), path)
      const image = await loadImage(url.pathname)
      const size = compact ? 64 : 288
      assert.equal(image.width, size)
      assert.equal(image.height, size)
      const ctx = createCanvas(size, size).getContext('2d')
      ctx.drawImage(image, 0, 0)
      const data = ctx.getImageData(0, 0, size, size).data
      const frame = { activity: Number(working), flow: working ? pulseCycle / 2 : 0 }
      const live = renderer.render(frame, dark, size, scheme).getContext('2d')!.getImageData(0, 0, size, size).data
      let lit = 0, difference = 0
      for (let i = 0; i < data.length; i += 4) {
        const alpha = data[i + 3] / 255
        lit += alpha
        for (let c = i; c < i + 3; c++) difference += alpha * Math.abs(data[c] - live[c])
      }
      // Allow WebP compression and small rasterisation differences across platforms.
      assert.ok(difference / (3 * lit) < 8, path)
      coverage.push(lit / (size * size))
    }
    renderer.destroy()
    assert.ok(coverage[0] > .2 && Math.abs(coverage[0] - coverage[1]) < .08, String(coverage))
  })
}

test('only Pulse artwork ships', () => {
  assert.deepEqual(readdirSync(new URL('../../public/brand/', import.meta.url)), ['pulse'])
})
