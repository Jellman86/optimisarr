export type QueueFilter = 'all' | 'active' | 'review' | 'ready' | 'completed' | 'failed'

export type QueueSort = 'queue' | 'newest_finished' | 'newest_queued' | 'largest_saving' | 'largest_file'

export interface QueueControllableJob {
  id: number
  libraryId: number | null
  relativePath: string | null
  status: string
  enqueuedAt: string
  startedAt: string | null
  finishedAt: string | null
  sourceSizeBytes: number | null
  outputSizeBytes: number | null
  videoEncoder: string | null
  workerName: string | null
  errorMessage: string | null
  enqueueReason: string | null
}

/**
 * Choosing Completed or Failed puts the most recently finished jobs at the top instead of
 * burying them behind months of older queue history. Active and All keep server queue order.
 */
export function defaultQueueSort(filter: QueueFilter): QueueSort {
  return filter === 'completed' || filter === 'failed' ? 'newest_finished' : 'queue'
}

function parseMillis(value: string | null | undefined): number | null {
  if (!value) return null
  const ms = Date.parse(value)
  return Number.isFinite(ms) ? ms : null
}

function finishedActivityMillis(job: QueueControllableJob): number {
  return parseMillis(job.finishedAt) ?? parseMillis(job.startedAt) ?? parseMillis(job.enqueuedAt) ?? 0
}

function savedBytes(job: QueueControllableJob): number | null {
  if (job.sourceSizeBytes == null || job.outputSizeBytes == null || job.sourceSizeBytes <= 0 || job.outputSizeBytes <= 0) {
    return null
  }
  return job.sourceSizeBytes - job.outputSizeBytes
}

/** Returns jobs ordered by the selected sort without mutating the input array. */
export function sortQueueJobs<T extends QueueControllableJob>(jobs: readonly T[], sort: QueueSort): T[] {
  if (sort === 'queue') return [...jobs]
  return [...jobs].sort((a, b) => {
    switch (sort) {
      case 'newest_finished': {
        const diff = finishedActivityMillis(b) - finishedActivityMillis(a)
        return diff !== 0 ? diff : b.id - a.id
      }
      case 'newest_queued': {
        const diff = (parseMillis(b.enqueuedAt) ?? 0) - (parseMillis(a.enqueuedAt) ?? 0)
        return diff !== 0 ? diff : b.id - a.id
      }
      case 'largest_saving': {
        const savedA = savedBytes(a)
        const savedB = savedBytes(b)
        if (savedA === null && savedB === null) return b.id - a.id
        if (savedA === null) return 1
        if (savedB === null) return -1
        const diff = savedB - savedA
        return diff !== 0 ? diff : b.id - a.id
      }
      case 'largest_file': {
        const diff = (b.sourceSizeBytes ?? -1) - (a.sourceSizeBytes ?? -1)
        return diff !== 0 ? diff : b.id - a.id
      }
    }
  })
}

/** Case-insensitive match against filename/path, encoder, worker, error message, reason, or job id. */
export function matchesQueueQuery(job: QueueControllableJob, rawQuery: string): boolean {
  const query = rawQuery.trim().toLowerCase()
  if (!query) return true
  if (String(job.id) === query || `#${job.id}` === query) return true
  return (
    (job.relativePath?.toLowerCase().includes(query) ?? false) ||
    (job.videoEncoder?.toLowerCase().includes(query) ?? false) ||
    (job.workerName?.toLowerCase().includes(query) ?? false) ||
    (job.errorMessage?.toLowerCase().includes(query) ?? false) ||
    (job.enqueueReason?.toLowerCase().includes(query) ?? false)
  )
}
