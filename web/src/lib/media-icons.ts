import type { ActivityMotion } from './activity-motion'

type Frame = Pick<ActivityMotion, 'flow' | 'activity'>
type Context = CanvasRenderingContext2D

// One wave every 4.8 seconds at full activity.
export const pulseCycle = 4.8 * .3

function gradient(ctx: Context, x: number, y: number, endX: number, endY: number, colors: string[]) {
  const fill = ctx.createLinearGradient(x, y, endX, endY)
  colors.forEach((color, i) => fill.addColorStop(i / (colors.length - 1), color))
  return fill
}

const fins = [
  ['#fc82ff', '#a521f2', '#5915ab'], ['#ff84ea', '#d717c6', '#87107e'],
  ['#ff93ce', '#ff2496', '#b10f6b'], ['#ff9ebb', '#ff246c', '#bf1047'],
  ['#ffb588', '#ff354d', '#d51142'], ['#ffbd74', '#ff5134', '#dc2637'],
  ['#ffda78', '#ff772c', '#e63424'], ['#ffe889', '#ffa722', '#f05221'],
  ['#fff9ac', '#ffcb23', '#fa7816'],
]

function pulse(ctx: Context, { flow, activity }: Frame, dark: boolean, compact: boolean) {
  const phase = (flow / pulseCycle) * 2 * Math.PI
  for (const [index, [highlight, face, edge]] of fins.entries()) {
    // Five wider fins stay legible in tabs and native notification areas.
    if (compact && index % 2) continue
    const k = (index - 4) / 4
    const envelope = Math.sqrt(1 - .87 * k * k)
    const wave = 3.6 * k + .45
    const displacement = Math.sin(wave) * (1 - activity) + Math.sin(wave - phase) * activity
    const height = envelope * (76 + 10 * activity * Math.sin(3.9 * k - phase))
    const width = compact ? 18 + 10 * envelope : 12 + 9 * envelope
    ctx.save()
    ctx.translate(128 + 23 * (index - 4), 128 - 32 * displacement)
    ctx.rotate(.265 + .075 * activity * Math.cos(wave - phase))
    // A narrow back bevel keeps each fin distinct even on the collapsed rail.
    ctx.beginPath()
    ctx.ellipse(-4, 0, width, height, 0, 0, Math.PI * 2)
    ctx.fillStyle = gradient(ctx, 0, -height, 0, height, [highlight, face, edge])
    ctx.fill()
    ctx.beginPath()
    ctx.ellipse(1, 0, width - 1, height, 0, 0, Math.PI * 2)
    ctx.fillStyle = gradient(ctx, -width, -height, width, height, [highlight, face, dark ? face : edge, edge])
    ctx.fill()
    ctx.fillStyle = gradient(ctx, -width, 0, width, 0, ['#ffffff82', '#ffffff00', '#3a00202b', '#35001f5c'])
    ctx.fill()
    ctx.restore()
  }
}

export function createMediaIconRenderer(makeCanvas = () => document.createElement('canvas')) {
  const canvas = makeCanvas()
  return {
    render(frame: Frame, dark: boolean, size: number, compact = size <= 64) {
      if (canvas.width !== size || canvas.height !== size) canvas.width = canvas.height = size
      const ctx = canvas.getContext('2d')
      if (!ctx) throw new Error('Icon canvas unavailable')
      ctx.setTransform(size / 256, 0, 0, size / 256, 0, 0)
      ctx.clearRect(0, 0, 256, 256)
      pulse(ctx, frame, dark, compact)
      return canvas
    },
    destroy() { canvas.width = canvas.height = 1 },
  }
}
