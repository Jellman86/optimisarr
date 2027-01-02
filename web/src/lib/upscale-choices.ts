// Which sizes and noise levels each Real-CUGAN model comes with, so Settings never offers a
// combination that cannot be saved. Mirrors RealCuganModelCatalog on the server, which refuses
// the rest: the engine stops at start-up when the model file for a combination is missing.
const NOISE_LEVELS: Record<string, Record<number, readonly number[]>> = {
  mixed: { 2: [-1, 0, 1, 2, 3], 3: [-1, 0, 3], 4: [-1, 0, 3] },
  pro: { 2: [-1, 0, 3], 3: [-1, 0, 3] },
  nose: { 2: [0] },
}

export type UpscaleChoice = { preset: string; scale: number; noiseLevel: number }

/** A size, with what it makes of a 720p video. */
export const scaleName = (scale: number) => `${scale}× (720p → ${720 * scale}p)`

export function scalesFor(preset: string): number[] {
  return Object.keys(NOISE_LEVELS[preset] ?? {}).map(Number)
}

export function noiseLevelsFor(preset: string, scale: number): readonly number[] {
  return NOISE_LEVELS[preset]?.[scale] ?? []
}

/** Whether the model has this size and noise level. A model this page does not know is left to the server. */
export function isPossibleChoice({ preset, scale, noiseLevel }: UpscaleChoice): boolean {
  return !(preset in NOISE_LEVELS) || noiseLevelsFor(preset, scale).includes(noiseLevel)
}

/** What to list for a size or noise level: what the model has, and the saved value even if it has not. */
export const withSaved = (possible: readonly number[], saved: number): readonly number[] =>
  possible.includes(saved) ? possible : [...possible, saved]

/** The same choice, moved to the nearest size and noise level the model has. */
export function toPossibleChoice<T extends UpscaleChoice>(choice: T): T {
  const scale = nearest(scalesFor(choice.preset), choice.scale)
  return { ...choice, scale, noiseLevel: nearest(noiseLevelsFor(choice.preset, scale), choice.noiseLevel) }
}

function nearest(options: readonly number[], wanted: number): number {
  return options.reduce((best, option) => Math.abs(option - wanted) < Math.abs(best - wanted) ? option : best, options[0] ?? wanted)
}
