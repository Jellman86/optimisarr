// Activity blends a moving pose back to its exact idle frame without resetting the flow.
export function createActivityMotion() {
  let mode: 'rest' | 'cycle' | 'settle' = 'rest'
  let activity = 0, flow = 0

  return {
    get mode() {
      return mode
    },
    get activity() {
      return activity
    },
    get flow() {
      return flow
    },
    step(dt: number, working: boolean) {
      if (working && mode !== 'cycle') mode = 'cycle'
      else if (!working && mode === 'cycle') mode = 'settle'
      // A state notification must not advance the animation.
      if (dt <= 0) return
      activity += ((working ? 1 : 0) - activity) * (1 - Math.exp(-dt * 1.8))
      flow += dt * 0.3 * activity
      if (mode === 'settle' && activity < 0.001) {
        mode = 'rest'
        activity = 0
      }
    },
  }
}
export type ActivityMotion = ReturnType<typeof createActivityMotion>
