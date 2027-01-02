// How close a converted image must look to its original, as SSIMULACRA2 scores it: 100 is
// identical, and higher is stricter. The names follow the scale its authors publish.

export type ImageLimitName = 'excellent' | 'very_good' | 'good' | 'fair'

export const imageLimits: readonly { name: ImageLimitName; value: number }[] = [
  { name: 'excellent', value: 85 },
  { name: 'very_good', value: 80 },
  { name: 'good', value: 70 },
  { name: 'fair', value: 50 },
]
export const SUGGESTED_IMAGE_SCORE = 80

// What four in five of 23 real pictures reached at each quality number: the SSIMULACRA2 score, and
// the older SSIM. JPEG was measured at 100, which FFmpeg writes exactly as it writes 99. See docs/engineering/hardware-validation/2027-01-02-image-limits.md.
const measured: Readonly<Record<string, readonly (readonly [quality: number, score: number, ssim: number])[]>> = {
  jpeg: [[40, 40.35, 0.8193], [55, 48.24, 0.8426], [70, 57.07, 0.8661], [80, 63.81, 0.8954], [85, 69.49, 0.9201], [90, 72.96, 0.9333], [95, 78.52, 0.955], [99, 81.65, 0.9646]],
  webp: [[40, 46.15, 0.8713], [55, 54.49, 0.8932], [70, 61.74, 0.9143], [80, 69.39, 0.9374], [85, 74.21, 0.9442], [90, 79.05, 0.9553], [95, 84.81, 0.9693], [98, 86.86, 0.9748], [100, 87.35, 0.977]],
}

// A pixel comparison marks resizing down by itself: the half-size copies scored 0.68 to 0.94.
const LOWEST_SSIM_OF_A_RESIZED_PICTURE = 0.68

function lowestQuality(format: string, meets: (score: number, ssim: number) => boolean): number | null | undefined {
  if (!Object.hasOwn(measured, format)) return undefined
  return measured[format].find(([, score, ssim]) => meets(score, ssim))?.[0] ?? null
}

/** The lowest quality at which most pictures scored `limit`; null when they never did, undefined for a format that was not measured. */
export const usualImageQuality = (format: string, limit: number) => lowestQuality(format, (score) => score >= limit)

/** The same for a limit on the older SSIM check, from 0 to 1. */
export const usualImageQualityForSsim = (format: string, limit: number) => lowestQuality(format, (_, ssim) => ssim >= limit)

/** Whether `quality` is under what a limit usually takes. Nothing under the first step was measured, so nothing is claimed there. */
export const isUnderUsualQuality = (format: string, quality: number, usual: number) =>
  quality < usual && usual > measured[format][0][0]

/** Whether the older SSIM check can refuse an image only because it was made smaller. */
export const ssimCanRefuseResizing = (limit: number) => limit > LOWEST_SSIM_OF_A_RESIZED_PICTURE
