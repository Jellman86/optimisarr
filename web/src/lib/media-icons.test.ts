import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { createCanvas, type Canvas } from '@napi-rs/canvas'
import { createMediaIconRenderer } from './media-icons.ts'

for (const style of ['pulse', 'frame-stack'] as const) {
  test(`${style} moves during work and returns to the same resting pose at every phase`, () => {
    const renderer = createMediaIconRenderer(style, () => createCanvas(1, 1) as unknown as HTMLCanvasElement)
    function pixels(flow: number, activity: number, dark: boolean, size: number) {
      const canvas = renderer.render({ flow, activity }, dark, size) as unknown as Canvas
      return canvas.getContext('2d').getImageData(0, 0, size, size).data
    }
    for (const size of [64, 80, 288]) {
      const idle = pixels(0, 0, true, size)
      assert.deepEqual(pixels(1.2, 0, true, size), idle)
      assert.notDeepEqual(pixels(0, 0, false, size), idle)
      const work = pixels(.45, 1, true, size)
      assert.notDeepEqual(work, idle)
      assert.notDeepEqual(work, pixels(1, 1, true, size))
    }
    for (let frame = 0; frame < 48; frame++) {
      const data = pixels(frame * .03, 1, true, 80)
      let area = 0
      for (let i = 0; i < 80 * 80; i++) {
        const alpha = data[i * 4 + 3]
        if (i < 80 || i >= 79 * 80 || i % 80 === 0 || i % 80 === 79) assert.equal(alpha, 0)
        area += alpha / 255
      }
      assert.ok(area > 80 * 80 * .2, 'the artwork fills the rail without clipping')
    }
    renderer.destroy()
  })
}
