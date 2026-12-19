/** The server keeps one still for each tenth of a film. */
const STEPS = 10

/** The still for where a job has got to, or null when its file is not a film. */
export function filmStill({ mediaFileId, mediaKind, progress }: {
  mediaFileId: number
  mediaKind?: string | null
  progress: number
}): string | null {
  if (mediaKind !== 'Video') return null
  const reached = Number.isFinite(progress) ? Math.floor(progress * STEPS) : 0
  return `/api/media/${mediaFileId}/frames/${Math.max(0, Math.min(STEPS - 1, reached))}`
}
