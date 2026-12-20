import { i18n } from './i18n/i18n.svelte'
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
