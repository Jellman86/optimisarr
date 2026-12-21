import type { ColourScheme } from './theme'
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

// Each fin has a highlight, a face and a shaded edge. The bevel shadow is
// tinted separately to keep the translucent overlaps in the same palette.
const palettes: Record<ColourScheme, { shadow: [string, string]; fins: [string, string, string][] }> = {
  pulse: {
    shadow: ['#3a00202b', '#35001f5c'],
    fins: [
      ['#fc82ff', '#a521f2', '#5915ab'], ['#ff84ea', '#d717c6', '#87107e'],
      ['#ff93ce', '#ff2496', '#b10f6b'], ['#ff9ebb', '#ff246c', '#bf1047'],
      ['#ffb588', '#ff354d', '#d51142'], ['#ffbd74', '#ff5134', '#dc2637'],
      ['#ffda78', '#ff772c', '#e63424'], ['#ffe889', '#ffa722', '#f05221'],
      ['#fff9ac', '#ffcb23', '#fa7816'],
    ],
  },
  green: {
    shadow: ['#0036252b', '#002c295c'],
    fins: [
      ['#79eaff', '#008eac', '#003f69'], ['#74ffef', '#00a7a4', '#00536a'],
      ['#66ffdc', '#00b99d', '#006662'], ['#7affca', '#00c78d', '#007059'],
      ['#8affbf', '#0dd47b', '#007e53'], ['#a3ffab', '#3eda63', '#008043'],
      ['#caff9c', '#71e451', '#199436'], ['#e4ff9b', '#a2ec43', '#499920'],
      ['#f6ffaf', '#ccf443', '#78a51c'],
    ],
  },
  blue: {
    shadow: ['#0025702b', '#0814565c'],
    fins: [
      ['#c3acff', '#7446ff', '#31189e'], ['#b6baff', '#514fff', '#2324a8'],
      ['#a4caff', '#3567ff', '#1634b1'], ['#99d5ff', '#197eff', '#1048be'],
      ['#83e2ff', '#009aff', '#055ac7'], ['#7eeeff', '#00b4ff', '#006ccf'],
      ['#8bffff', '#00cdf9', '#0080cd'], ['#97fff9', '#14e4ed', '#0096c5'],
      ['#bcfff5', '#48f9db', '#00b3b4'],
    ],
  },
}

function pulse(ctx: Context, { flow, activity }: Frame, dark: boolean, compact: boolean, scheme: ColourScheme) {
  const { fins, shadow } = palettes[scheme]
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
    ctx.fillStyle = gradient(ctx, -width, 0, width, 0, ['#ffffff82', '#ffffff00', ...shadow])
    ctx.fill()
    ctx.restore()
  }
}

export function createMediaIconRenderer(makeCanvas = () => document.createElement('canvas')) {
  const canvas = makeCanvas()
  return {
    render(frame: Frame, dark: boolean, size: number, scheme: ColourScheme = 'pulse', compact = size <= 64) {
      if (canvas.width !== size || canvas.height !== size) canvas.width = canvas.height = size
      const ctx = canvas.getContext('2d')
      if (!ctx) throw new Error('Icon canvas unavailable')
      ctx.setTransform(size / 256, 0, 0, size / 256, 0, 0)
      ctx.clearRect(0, 0, 256, 256)
      pulse(ctx, frame, dark, compact, scheme)
      return canvas
    },
    destroy() { canvas.width = canvas.height = 1 },
  }
}
