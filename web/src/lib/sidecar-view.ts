// What the Linux sidecar's own page says about the worker, kept free of Svelte so it is unit tested.
import type { Messages } from './i18n/en'
import { t } from './i18n/interpolate.ts'

export type SidecarStage = 'FetchingSource' | 'Encoding' | 'Measuring' | 'Delivering'

export type WorkerTone = 'live' | 'ok' | 'warn' | 'bad' | 'idle'

export type WorkerStateView = { label: string; detail: string; tone: WorkerTone }

/** The sidecar page's copy, as the locale catalogue shapes it. */
type SidecarCopy = Messages['sidecar']

/** One line for the status strip: what the worker is doing, and what that means for the reader. */
export function workerState(state: string, jobCount: number, copy: SidecarCopy): WorkerStateView {
  // A check-in can land between a claim and the next status write; running jobs are the truth.
  switch (state === 'Connected' && jobCount > 0 ? 'Working' : state) {
    case 'Working':
      return {
        label: copy.state.working,
        detail: t(jobCount === 1 ? copy.state.working_one : copy.state.working_many, { count: jobCount }),
        tone: 'live',
      }
    case 'Connected':
      return { label: copy.state.ready, detail: copy.state.ready_detail, tone: 'ok' }
    case 'Draining':
      return { label: copy.state.draining, detail: copy.state.draining_detail, tone: 'warn' }
    case 'Unreachable':
      return { label: copy.state.unreachable, detail: copy.state.unreachable_detail, tone: 'warn' }
    case 'Faulted':
      return { label: copy.state.needs_attention, detail: copy.state.needs_attention_detail, tone: 'bad' }
    case 'Stopped':
      return { label: copy.state.stopped, detail: copy.state.stopped_detail, tone: 'bad' }
    case 'Unpaired':
      return { label: copy.state.unpaired, detail: copy.state.unpaired_detail, tone: 'idle' }
    default:
      return { label: copy.state.starting, detail: copy.state.starting_detail, tone: 'idle' }
  }
}

/** The four things a worker does with a job, in order; the server does everything either side. */
export const STAGE_KEYS: readonly SidecarStage[] = ['FetchingSource', 'Encoding', 'Measuring', 'Delivering']

export type StageView = { key: SidecarStage; label: string; active: string; doing: string }

/** The stage strip's copy, in job order. */
export function stageViews(copy: SidecarCopy): StageView[] {
  return [
    { key: 'FetchingSource', label: copy.stage.receive, active: copy.stage.receive_active, doing: copy.stage.receive_doing },
    { key: 'Encoding', label: copy.stage.encode, active: copy.stage.encode_active, doing: copy.stage.encode_doing },
    { key: 'Measuring', label: copy.stage.measure, active: copy.stage.measure_active, doing: copy.stage.measure_doing },
    { key: 'Delivering', label: copy.stage.return, active: copy.stage.return_active, doing: copy.stage.return_doing },
  ]
}

export function stageIndex(stage: string): number {
  const index = STAGE_KEYS.indexOf(stage as SidecarStage)
  return index < 0 ? 0 : index
}

export function encodedPercent(encodedSeconds: number | null | undefined, durationSeconds: number | null | undefined): number | null {
  if (encodedSeconds == null || !durationSeconds || durationSeconds <= 0 || !Number.isFinite(encodedSeconds)) return null
  return Math.max(0, Math.min(100, (encodedSeconds / durationSeconds) * 100))
}

/** "1:02:05" / "4:07": a timecode, which is how people read a position in a film. */
export function timecode(seconds: number | null | undefined): string {
  if (seconds == null || !Number.isFinite(seconds) || seconds < 0) return '—'
  const total = Math.floor(seconds)
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor((total % 3600) / 60)
  const rest = String(total % 60).padStart(2, '0')
  return hours > 0 ? `${hours}:${String(minutes).padStart(2, '0')}:${rest}` : `${minutes}:${rest}`
}

/**
 * Encode speed from successive status polls. The worker reports only how far it has got, so the
 * rate is the change in media seconds over wall-clock seconds, smoothed so one slow poll does not
 * swing the estimate. A position that goes backwards (a new quality attempt) starts again.
 */
export function createSpeedTracker(smoothing = 0.35) {
  const samples = new Map<number, { at: number; position: number; speed: number | null }>()
  return {
    observe(jobId: number, position: number | null | undefined, at: number): number | null {
      if (position == null || !Number.isFinite(position)) return samples.get(jobId)?.speed ?? null
      const last = samples.get(jobId)
      if (!last || position < last.position) {
        samples.set(jobId, { at, position, speed: null })
        return null
      }
      const elapsed = (at - last.at) / 1000
      if (elapsed < 0.5 || position === last.position) return last.speed
      const instant = (position - last.position) / elapsed
      const speed = last.speed == null ? instant : last.speed + smoothing * (instant - last.speed)
      samples.set(jobId, { at, position, speed })
      return speed
    },
    forget(active: Iterable<number>) {
      const keep = new Set(active)
      for (const id of samples.keys()) if (!keep.has(id)) samples.delete(id)
    },
  }
}

export function remainingSeconds(position: number | null | undefined, duration: number | null | undefined, speed: number | null): number | null {
  if (position == null || !duration || speed == null || speed <= 0.01) return null
  return Math.max(0, (duration - position) / speed)
}

/** Groups a code the way the server shows it ("1234 5678") while it is typed. */
export function formatPairingCode(input: string): string {
  const digits = input.replace(/\D/g, '').slice(0, 8)
  return digits.length > 4 ? `${digits.slice(0, 4)} ${digits.slice(4)}` : digits
}

export function isCompletePairingCode(input: string): boolean {
  return input.replace(/\D/g, '').length === 8
}

/** The host a person recognises, not the whole URL. */
export function serverHost(address: string | null | undefined): string | null {
  if (!address) return null
  try { return new URL(address).host } catch { return null }
}

export function sinceLabel(from: string, now: number): string {
  const seconds = Math.max(0, Math.round((now - new Date(from).getTime()) / 1000))
  if (!Number.isFinite(seconds)) return ''
  if (seconds < 60) return `${seconds}s`
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m ${String(seconds % 60).padStart(2, '0')}s`
  return `${Math.floor(seconds / 3600)}h ${String(Math.floor((seconds % 3600) / 60)).padStart(2, '0')}m`
}
