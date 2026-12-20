import { formatDuration } from './format'
import { i18n, t } from './i18n/i18n.svelte'
import type { LeadPhase } from './lead-job'

const PHASES: Record<LeadPhase, () => string> = {
  measuring: () => i18n.m.workers.stage_measuring,
  encoding: () => i18n.m.app.now_encoding,
  sending: () => i18n.m.app.lead_sending,
  returning: () => i18n.m.app.lead_returning,
  starting: () => i18n.m.app.lead_starting,
  probing: () => i18n.m.app.lead_probing,
  verifying: () => i18n.m.app.lead_verifying,
  waiting: () => i18n.m.app.lead_waiting,
  finalizing: () => i18n.m.app.lead_finalizing,
}

/** What a running job is doing, in the words the sidebar and the Fleet card share. */
export const phaseLabel = (phase: LeadPhase): string => PHASES[phase]()

/** The server's own estimate of how long an encode has left, in the words every job view shares. */
export const remainingLabel = (seconds: number): string => seconds < 60
  ? t(i18n.m.queue.eta_seconds, { seconds: Math.round(seconds) })
  : t(i18n.m.queue.eta_duration, { duration: formatDuration(seconds) })

/** Encoding speed against playback, such as "1.84×". */
export const speedLabel = (speed: number): string => `${speed.toFixed(speed < 10 ? 2 : 1)}×`
