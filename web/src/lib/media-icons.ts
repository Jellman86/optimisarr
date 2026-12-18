import type { ActivityMotion } from './activity-motion'

type Frame = Pick<ActivityMotion, 'flow' | 'activity'>
type Context = CanvasRenderingContext2D
type MediaStyle = 'pulse' | 'frame-stack'

// The shared motion clock advances by 0.3 units per active second. Both drawings
// blend back to their own idle silhouette, even when work stops mid-cycle.
const cycle = 4.8 * .3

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

function pulse(ctx: Context, { flow, activity }: Frame, dark: boolean) {
  const phase = (flow / cycle) * 2 * Math.PI
  for (const [index, [highlight, face, edge]] of fins.entries()) {
    const k = (index - 4) / 4
    const envelope = Math.sqrt(1 - .87 * k * k)
    const wave = 3.6 * k + .45
    const displacement = Math.sin(wave) * (1 - activity) + Math.sin(wave - phase) * activity
    const height = envelope * (76 + 10 * activity * Math.sin(3.9 * k - phase))
    const width = 12 + 9 * envelope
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

const layers = [
  ['#ac74fc', '#8f42ed', '#5423b9', '#6d28c6', '#38166e'],
  ['#ff979a', '#ff3670', '#de1953', '#de255b', '#76123e'],
  ['#fff8be', '#ffd84b', '#ff961e', '#ffb235', '#cd341d'],
]

function film(ctx: Context, dark: boolean, detailed: boolean) {
  // Local axes follow the two diagonals of the top plate.
  ctx.transform(.745, .405, -.745, .405, 128, 69)
  ctx.save()
  ctx.beginPath()
  ctx.roundRect(-47, -58, 94, 116, 9)
  ctx.fillStyle = gradient(ctx, -12, -58, 15, 58, ['#371460', '#932785', '#fc526f'])
  ctx.fill()
  ctx.clip()
  ctx.beginPath()
  ctx.arc(14, -24, 15, 0, Math.PI * 2)
  ctx.fillStyle = '#fff5b1'
  ctx.fill()
  ctx.beginPath()
  ctx.moveTo(-54, 19)
  ctx.lineTo(-20, -22)
  ctx.lineTo(40, 62)
  ctx.lineTo(-54, 62)
  ctx.fillStyle = gradient(ctx, -20, -22, -10, 62, ['#ffcc57', '#ff4942'])
  ctx.fill()
  ctx.beginPath()
  ctx.moveTo(-54, 70)
  ctx.lineTo(22, -4)
  ctx.lineTo(54, 23)
  ctx.lineTo(54, 70)
  ctx.fillStyle = dark ? '#ff8762' : '#ff7050'
  ctx.fill()
  ctx.restore()
  ctx.fillStyle = '#882744'
  const count = detailed ? 5 : 3
  for (const x of [-62, 62]) {
    for (let j = 0; j < count; j++) {
      ctx.beginPath()
      ctx.roundRect(x - 5, -52 + j * 115 / count, 10, detailed ? 13 : 21, 2.6)
      ctx.fill()
    }
  }
}

function frameStack(ctx: Context, { flow, activity }: Frame, dark: boolean, detailed: boolean) {
  for (const [index, [top, middle, bottom, left, right]] of layers.entries()) {
    const press = activity * Math.sin(Math.PI * (flow / cycle - index * .045)) ** 4
    ctx.save()
    ctx.translate(0, 98 - 45 * index + (index - 1) * 19 * press)
    ctx.beginPath()
    ctx.moveTo(12.5, 69)
    ctx.lineTo(12.5, 80)
    ctx.quadraticCurveTo(12.5, 85, 21, 90)
    ctx.lineTo(115, 141)
    ctx.quadraticCurveTo(128, 148, 141, 141)
    ctx.lineTo(235, 90)
    ctx.quadraticCurveTo(243.5, 85, 243.5, 80)
    ctx.lineTo(243.5, 69)
    ctx.lineTo(128, 118)
    ctx.fillStyle = gradient(ctx, 12, 0, 244, 0, [left, right])
    ctx.fill()
    ctx.beginPath()
    ctx.moveTo(21, 60)
    ctx.lineTo(115, 9)
    ctx.quadraticCurveTo(128, 2, 141, 9)
    ctx.lineTo(235, 60)
    ctx.quadraticCurveTo(252, 69, 235, 78)
    ctx.lineTo(141, 129)
    ctx.quadraticCurveTo(128, 136, 115, 129)
    ctx.lineTo(21, 78)
    ctx.quadraticCurveTo(4, 69, 21, 60)
    ctx.fillStyle = gradient(ctx, 60, 0, 165, 133, [dark ? top : middle, middle, bottom])
    ctx.fill()
    ctx.lineWidth = 1.8
    ctx.strokeStyle = dark ? '#ffffff5c' : '#63054547'
    ctx.stroke()
    if (index === 2) film(ctx, dark, detailed)
    ctx.restore()
  }
}

export function createMediaIconRenderer(style: MediaStyle, makeCanvas = () => document.createElement('canvas')) {
  const canvas = makeCanvas()
  const draw = style === 'pulse' ? pulse : frameStack
  return {
    render(frame: Frame, dark: boolean, size: number) {
      if (canvas.width !== size || canvas.height !== size) canvas.width = canvas.height = size
      const ctx = canvas.getContext('2d')
      if (!ctx) throw new Error('Icon canvas unavailable')
      ctx.setTransform(size / 256, 0, 0, size / 256, 0, 0)
      ctx.clearRect(0, 0, 256, 256)
      draw(ctx, frame, dark, size >= 96)
      return canvas
    },
    destroy() { canvas.width = canvas.height = 1 },
  }
}
