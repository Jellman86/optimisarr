import type { Job, VerificationReport } from './api'
import { i18n, t } from './i18n/i18n.svelte'

// What the queue's list and a job's own page both say about a job.

export function fullReport(job: Job): VerificationReport | null {
  if (!job.verificationReportJson) return null
  try {
    const report = JSON.parse(job.verificationReportJson) as VerificationReport
    return report.checks ? report : null
  } catch {
    return null
  }
}

type Named = Pick<Job, 'id' | 'relativePath'>

/** The job's file, falling back to its number when the path is unknown. */
export function jobName(job: Named): string {
  return job.relativePath ?? t(i18n.m.queue.job_fallback, { id: job.id })
}

/** The file's name without its folder or extension, with scene separators read as spaces. */
export function jobTitle(job: Named): string {
  const base = job.relativePath?.replace(/\\/g, '/').split('/').pop() ?? ''
  return base.replace(/\.[^.]+$/, '').replace(/[._]+/g, ' ').trim() || jobName(job)
}

export function badgeClass(status: string): string {
  switch (status) {
    case 'Transcoding':
    case 'Probing':
    case 'Verifying':
    case 'Leased':
      return 'tone-info'
    case 'ReadyToReplace':
    case 'Completed':
      return 'tone-ok'
    case 'Failed':
      return 'tone-bad'
    case 'Queued':
    case 'Cancelled':
      return 'bg-raised text-ink-3'
    default:
      return 'tone-warn'
  }
}

/** A job status in words; one not yet mapped is shown as it is. */
export function statusLabel(status: string): string {
  const labels: Record<string, string> = {
    Queued: i18n.m.queue.status_queued,
    Probing: i18n.m.queue.status_probing,
    Transcoding: i18n.m.queue.status_transcoding,
    Verifying: i18n.m.queue.status_verifying,
    Leased: i18n.m.queue.status_leased,
    AwaitingVerification: i18n.m.queue.status_awaitingverification,
    AwaitingSizeReview: i18n.m.queue.status_awaitingsizereview,
    ReadyToReplace: i18n.m.queue.status_readytoreplace,
    Completed: i18n.m.queue.status_completed,
    Failed: i18n.m.queue.status_failed,
    Cancelled: i18n.m.queue.status_cancelled,
  }
  return labels[status] ?? status
}

const ACTIVE = ['Queued', 'Probing', 'Transcoding', 'Verifying', 'Leased', 'AwaitingVerification', 'ReadyToReplace', 'AwaitingSizeReview']
export function isActive(status: string): boolean {
  return ACTIVE.includes(status)
}

// A score is rounded down, so 94.96 against 95 never reads as "Scored 95, target was 95".
function formatScore(value: number, round: 'down' | 'nearest' = 'nearest'): string {
  const shown = round === 'down' ? Math.floor(value * 10) / 10 : value
  return shown.toLocaleString(i18n.locale, { maximumFractionDigits: 1 })
}

export function belowTargetHeading(job: Job): string {
  const shortfalls = job.belowTarget?.shortfalls ?? []
  if (shortfalls.length === 0) return i18n.m.queue.action_accept_anyway
  return shortfalls.map((shortfall) => t(
    shortfall.target === 'FifthPercentile' ? i18n.m.queue.accept_heading_fifth : i18n.m.queue.accept_heading_harmonic,
    { score: formatScore(shortfall.score, 'down'), target: formatScore(shortfall.minimum) })).join('; ')
}
