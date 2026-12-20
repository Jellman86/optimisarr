type JobState = { status: string; remoteStage?: string | null; progress?: number; sidecarVerification?: boolean; finalizing?: boolean }

export function localWorkloadCapacity(queue: { maxConcurrentJobs: number; workloadLanes?: { lane: string; capacity: number }[] }): number {
  if (!queue.workloadLanes?.length) return queue.maxConcurrentJobs
  return queue.workloadLanes
    .filter(lane => ['Video', 'NonVideo', 'Evidence'].includes(lane.lane))
    .reduce((total, lane) => total + lane.capacity, 0)
}

export function jobLocation(job: JobState): 'container' | 'worker' | 'transfer' {
  if (job.status !== 'Leased') return 'container'
  return job.remoteStage === 'FetchingSource' || job.remoteStage === 'Delivering' ? 'transfer' : 'worker'
}

export function verificationPhase(job: JobState): 'waiting' | 'evidence' | 'media' | null {
  if (job.status === 'AwaitingVerification') return 'waiting'
  if (job.status !== 'Verifying') return null
  return job.sidecarVerification ? 'evidence' : 'media'
}

// Quality measurement can happen before encoding. Its label distinguishes it from final verification.
export function isChecking(job: JobState): boolean {
  return verificationPhase(job) !== null || (job.status === 'Leased' && job.remoteStage === 'Measuring')
}

export function isWorkingJob(job: JobState): boolean {
  return job.finalizing === true || ['Probing', 'Transcoding', 'Verifying', 'Leased', 'AwaitingVerification'].includes(job.status)
}

export function isJobSuspended(job: JobState, queue: { runningEncodesSuspended: boolean; manualPauseMode: string } | null): boolean {
  // A partial pause has no per-job outcome in the API. Its aggregate reason is shown instead.
  return job.status === 'Transcoding' && queue?.runningEncodesSuspended === true && queue.manualPauseMode === 'suspended'
}

export function isJobStageActive(job: JobState, queue: { runningEncodesSuspended: boolean; manualPauseMode: string } | null): boolean {
  if (job.finalizing === true) return true
  if (isJobSuspended(job, queue)) return false
  return ['Probing', 'Transcoding', 'Verifying', 'Leased'].includes(job.status)
}

/** Whether the job's encoder is running, here or on a worker: the only stage with a speed or time left. */
export function isEncoding(job: JobState): boolean {
  return job.status === 'Transcoding' || (job.status === 'Leased' && job.remoteStage === 'Encoding')
}

export function jobPercent(job: JobState): number | null {
  const value = job.progress
  if (value == null || !Number.isFinite(value)) return null
  if (isEncoding(job)) return Math.floor(Math.max(0, Math.min(value, .999)) * 100)
  if (['Probing', 'Verifying'].includes(job.status) && value > 0) return Math.round(Math.min(value, 1) * 100)
  return null
}

export function jobStep(job: JobState): number | null {
  switch (job.status) {
    case 'Probing': return 0
    case 'Transcoding': return 1
    case 'Leased': return job.remoteStage === 'Encoding' ? 1 : job.remoteStage === 'Delivering' ? 2 : 0
    case 'AwaitingVerification':
    case 'Verifying': return 2
    case 'ReadyToReplace': return 3
    case 'Completed': return 4
    default: return null
  }
}

// The rate controls EncoderQualityPolicy names per encoder family. They are codes, not words, so
// they are always shown in capitals however a fixture or an older server spelled them.
const ENCODER_QUALITY_CONTROLS = new Set(['ICQ', 'CQ', 'QP', 'VT-Q', 'AV1-Q', 'CRF'])

export function encoderQualityControl(mode: string | null | undefined): string | null {
  const code = mode?.toUpperCase() ?? null
  return code != null && ENCODER_QUALITY_CONTROLS.has(code) ? code : null
}

// A per-title mode (Adaptive VMAF, fixed VMAF) still lands on the CRF scale, so CRF is the honest
// fallback; a hardware control is named as itself so "CRF 24" never sits beside an ICQ encode.
export function qualityChipLabel(mode: string | null | undefined, value: number): string {
  if (mode?.toLowerCase() === 'bitrate') return String(value)
  return `${encoderQualityControl(mode) ?? 'CRF'} ${value}`
}

// Blue is for what moves or can be pressed. A suspended local encode is held (amber), a failure is
// its own tone, and queued or finished work is a calm fact.
export function jobStageTone(
  job: JobState,
  queue: { runningEncodesSuspended: boolean; manualPauseMode: string } | null = null,
): 'live' | 'paused' | 'failed' | 'waiting' {
  if (job.status === 'Failed') return 'failed'
  if (isJobSuspended(job, queue)) return 'paused'
  if (job.finalizing === true || ['Probing', 'Transcoding', 'Verifying', 'Leased'].includes(job.status)) return 'live'
  return 'waiting'
}
