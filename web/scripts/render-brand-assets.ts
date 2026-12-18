import { createCanvas, type Canvas } from '@napi-rs/canvas'
import { writeFile, mkdir } from 'node:fs/promises'
import { createStellarRenderer } from '../src/lib/stellar-renderer.ts'
import { createActivityMotion } from '../src/lib/activity-motion.ts'
import { createMediaIconRenderer } from '../src/lib/media-icons.ts'

// Generate from the same drawing code as live playback, including reduced-motion sessions.
for (const style of ['stellar', 'pulse', 'frame-stack'] as const) {
  const destination = new URL(`../public/brand/${style}/`, import.meta.url)
  await mkdir(destination, { recursive: true })
  const makeCanvas = () => createCanvas(1, 1) as unknown as HTMLCanvasElement
  const renderer = style === 'stellar' ? createStellarRenderer(makeCanvas) : createMediaIconRenderer(style, makeCanvas)
  for (const dark of [true, false])
    for (const working of [false, true]) {
      const motion = createActivityMotion()
      // Capture distinct work poses, including the fully compressed stack.
      const seconds = style === 'stellar' ? 3.436 : 3.18
      if (working) for (let i = 0; i < Math.round(seconds * 120); i++) motion.step(1 / 120, true)
      const suffix = `${dark ? 'dark' : 'light'}-${working ? 'excited' : 'steady'}`
      const still = renderer.render(motion, dark, 288) as unknown as Canvas
      await writeFile(new URL(`${suffix}.webp`, destination), still.toBuffer('image/webp', 88))
      // The tab shows the sidebar's drawing, shrunk, as Precession's favicons do.
      const favicon = createCanvas(64, 64)
      const context = favicon.getContext('2d')
      context.imageSmoothingQuality = 'high'
      context.drawImage(still, 0, 0, 64, 64)
      await writeFile(new URL(`favicon-${suffix}.png`, destination), favicon.toBuffer('image/png'))
    }
  renderer.destroy()
}
