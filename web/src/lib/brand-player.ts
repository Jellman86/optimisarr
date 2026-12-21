import type { ColourScheme } from './theme'
import { createActivityMotion } from './activity-motion'
import { brandAsset } from './brand-style'

const images = new Map<string, Promise<HTMLImageElement>>()
function loadImage(path: string) {
  let promise = images.get(path)
  if (!promise) {
    const image = new Image()
    image.src = path
    promise = image
      .decode()
      .then(() => image)
      .catch((error) => {
        images.delete(path)
        throw error
      })
    images.set(path, promise)
  }
  return promise
}

export function createBrandPlayer(canvas: HTMLCanvasElement, ctx: CanvasRenderingContext2D) {
  const reduced = matchMedia('(prefers-reduced-motion: reduce)')
  const motion = createActivityMotion()
  canvas.dataset.brandStyle = 'pulse'
  let scheme: ColourScheme = 'pulse'
  let renderer: ReturnType<typeof import('./media-icons').createMediaIconRenderer> | undefined
  let working = false,
    dark = true,
    visible = false,
    disposed = false,
    graphicsFailed = false
  let size = 0,
    lastPaint = 0,
    timer = 0,
    pending = 0
  let preparing = false
  let still: HTMLImageElement | undefined
  let stillPath = ''

  function stop() {
    window.clearTimeout(timer)
    timer = 0
    lastPaint = 0
    canvas.dataset.lightMotion = 'still'
  }
  function available() {
    return !disposed && visible && !document.hidden && size > 0
  }
  function paint() {
    window.clearTimeout(timer)
    timer = 0
    if (!available()) return
    canvas.dataset.lightState = working ? 'excited' : 'steady'
    let source: CanvasImageSource | undefined = still
    if (renderer && !reduced.matches) {
      const now = performance.now()
      let elapsed = lastPaint ? Math.min(0.2, (now - lastPaint) / 1000) : 0
      lastPaint = now
      // Fixed upper step size keeps the wave speed consistent across frame rates.
      motion.step(0, working)
      while (elapsed > 0) {
        const dt = Math.min(1 / 120, elapsed)
        motion.step(dt, working)
        elapsed -= dt
      }
      try {
        source = renderer.render(motion, dark, size, scheme)
      } catch {
        renderer.destroy()
        renderer = undefined
        graphicsFailed = true
        void prepare()
      }
    }
    if (!source) return
    ctx.clearRect(0, 0, size, size)
    ctx.imageSmoothingEnabled = true
    ctx.imageSmoothingQuality = 'high'
    ctx.drawImage(source, 0, 0, size, size)
    const playing = Boolean(renderer) && !reduced.matches && motion.mode !== 'rest'
    canvas.dataset.lightMotion = playing ? 'playing' : 'still'
    canvas.dataset.brandMode = reduced.matches ? 'rest' : motion.mode
    if (playing) {
      timer = window.setTimeout(paint, 1000 / 30)
    }
  }

  async function prepare() {
    if (!available()) return
    if (renderer && !reduced.matches) {
      paint()
      return
    }
    const path = brandAsset(dark, working, false, scheme)
    const request = ++pending
    if (stillPath !== path) {
      let nextStill: HTMLImageElement
      try {
        nextStill = await loadImage(path)
      } catch {
        try {
          nextStill = await loadImage('/favicon-192.png')
        } catch {
          return
        }
      }
      if (disposed || request !== pending) return
      still = nextStill
      stillPath = path
    }
    paint()
    if (reduced.matches || renderer || graphicsFailed || preparing || !available()) return
    preparing = true
    try {
      const { createMediaIconRenderer } = await import('./media-icons')
      if (!available() || reduced.matches) return
      renderer = createMediaIconRenderer()
      // Keep the renderer and motion through all activity and theme changes.
      paint()
    } catch {
      graphicsFailed = true
      paint()
    } finally {
      preparing = false
    }
  }

  function resize() {
    const box = canvas.getBoundingClientRect()
    const nextSize = Math.min(288, Math.max(0, Math.ceil(Math.min(box.width, box.height) * 2)))
    if (size === nextSize) return
    size = nextSize
    canvas.width = canvas.height = size || 1
    void prepare()
  }
  const resizeObserver = new ResizeObserver(resize)
  resizeObserver.observe(canvas)
  const intersection = new IntersectionObserver((entries) => {
    visible = entries[0].isIntersecting
    if (visible) {
      resize()
      void prepare()
    } else stop()
  })
  intersection.observe(canvas)
  function visibilityChanged() {
    if (document.hidden) stop()
    else void prepare()
  }
  function preferenceChanged() {
    stop()
    if (reduced.matches) {
      renderer?.destroy()
      renderer = undefined
    }
    void prepare()
  }
  document.addEventListener('visibilitychange', visibilityChanged)
  reduced.addEventListener('change', preferenceChanged)
  return {
    update(nextWorking: boolean, nextDark: boolean, nextScheme: ColourScheme) {
      if (working === nextWorking && dark === nextDark && scheme === nextScheme && still) return
      working = nextWorking
      dark = nextDark
      scheme = nextScheme
      void prepare()
    },
    destroy() {
      disposed = true
      pending++
      stop()
      renderer?.destroy()
      resizeObserver.disconnect()
      intersection.disconnect()
      document.removeEventListener('visibilitychange', visibilityChanged)
      reduced.removeEventListener('change', preferenceChanged)
    },
  }
}
