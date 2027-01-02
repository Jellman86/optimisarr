// How far a converted soundtrack may be from its original, as Zimtohrli measures it: 0 is
// identical, and lower is stricter.

export type SoundLimitName = 'strictest' | 'very_close' | 'close' | 'relaxed' | 'faults_only'

export const soundLimits: readonly { name: SoundLimitName; value: number }[] = [
  { name: 'strictest', value: 0.0005 },
  { name: 'very_close', value: 0.0015 },
  { name: 'close', value: 0.002 },
  { name: 'relaxed', value: 0.004 },
  { name: 'faults_only', value: 0.01 },
]
export const SUGGESTED_SOUND_LIMIT = 0.002
/** Where listeners begin to tell two sounds apart, from the listening tests Zimtohrli's authors published. */
export const AUDIBLE_SOUND_DIFFERENCE = 0.012

// The distance that four in five of 36 real soundtracks stayed within, per stereo bitrate. See
// docs/engineering/hardware-validation/2027-01-02-soundtrack-limits.md.
const measured: Readonly<Record<string, readonly (readonly [kbps: number, distance: number])[]>> = {
  aac: [[64, 0.00641], [96, 0.0028], [128, 0.00194], [160, 0.00153], [192, 0.00132], [256, 0.00121], [320, 0.00114]],
  opus: [[64, 0.00165], [96, 0.00068], [128, 0.00036], [160, 0.00025], [192, 0.00017]],
  mp3: [[128, 0.00106], [192, 0.00046], [256, 0.00031], [320, 0.00023]],
}

/** The lowest bitrate at which most soundtracks met `limit`; null when none did, undefined for a format that was not measured. */
export function usualBitrate(codec: string, limit: number): number | null | undefined {
  if (!Object.hasOwn(measured, codec)) return undefined
  return measured[codec].find(([, distance]) => distance <= limit)?.[0] ?? null
}

/** The named stop that is exactly this limit, or -1. A saved number is never rounded to a name. */
export function soundLimitStop(value: number | null | undefined): number {
  return value == null ? -1 : soundLimits.findIndex((limit) => limit.value === Number(value))
}
