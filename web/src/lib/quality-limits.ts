// What the sound check and the picture check have in common: a few named limits, strictest first.

/** The named limit that is exactly this number, or -1. A saved number is never rounded to a name. */
export function limitStop(limits: readonly { value: number }[], value: number | null | undefined): number {
  return value == null ? -1 : limits.findIndex((limit) => limit.value === Number(value))
}
