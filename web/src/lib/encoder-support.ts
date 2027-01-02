// Which encoder tuning settings the encoder this server uses will honour, so the library editor
// can keep a setting in view and say why it does nothing. Mirrors EncoderTuningPolicy on the
// server, which passes each encoder only what it understands.
import type { EncoderCapability } from './api'

export type EncoderFamily = 'x26x' | 'svtav1' | 'nvenc' | 'qsv' | 'vaapi' | 'amf'
export type EncoderSetting = 'contentTune' | 'maxBitrate' | 'minBitrate' | 'adaptiveQuantisation'

const ignored: Record<EncoderFamily, readonly EncoderSetting[]> = {
  x26x: [],
  svtav1: ['contentTune', 'maxBitrate', 'minBitrate'],
  nvenc: ['contentTune', 'minBitrate'],
  qsv: ['contentTune', 'maxBitrate', 'minBitrate', 'adaptiveQuantisation'],
  vaapi: ['contentTune', 'maxBitrate', 'minBitrate', 'adaptiveQuantisation'],
  amf: ['contentTune', 'maxBitrate', 'minBitrate', 'adaptiveQuantisation'],
}

const names: Record<EncoderFamily, string> = {
  x26x: 'x264/x265', svtav1: 'SVT-AV1', nvenc: 'NVIDIA NVENC', qsv: 'Intel Quick Sync', vaapi: 'VA-API', amf: 'AMD AMF',
}

/**
 * The encoder every job in a library will use, or null when that is decided per job: in Auto
 * mode, or while remote workers may take the work with an encoder of their own.
 */
export function encoderFamily(encoderMode: string | null | undefined, codec: string | null | undefined, remoteWorkers: boolean): EncoderFamily | null {
  if (remoteWorkers) return null
  switch (encoderMode) {
    case 'Cpu': return codec?.toLowerCase() === 'av1' ? 'svtav1' : 'x26x'
    case 'NvidiaNvenc': return 'nvenc'
    case 'AmdAmf': return 'amf'
    case 'IntelQsv': return 'qsv'
    case 'Vaapi': return 'vaapi'
    default: return null
  }
}

export function encoderIgnores(family: EncoderFamily | null, setting: EncoderSetting): boolean {
  return family !== null && ignored[family].includes(setting)
}

export function encoderName(family: EncoderFamily): string {
  return names[family]
}

// The names the server's hardware test gives each encoder mode; see EncoderSelector.
const testedModes: Record<string, string> = {
  Cpu: 'CPU', NvidiaNvenc: 'NVIDIA NVENC', AmdAmf: 'AMD AMF', IntelQsv: 'Intel QSV', Vaapi: 'VAAPI',
}
const formats = [['hevc', 'HEVC'], ['h264', 'H.264'], ['av1', 'AV1']] as const

/**
 * Which video formats a chosen encoder can make on this server, going by the server's own test.
 * Null while that is unknown, and for Auto, which picks an encoder that works for each job.
 */
export function encoderFormats(encoderMode: string, tested: readonly EncoderCapability[] | null): { works: string[]; missing: string[] } | null {
  const mode = testedModes[encoderMode]
  if (!mode || !tested?.length) return null
  const works = (codec: string) => tested.some((encoder) => encoder.available && encoder.mode === mode && encoder.codec === codec)
  return {
    works: formats.filter(([codec]) => works(codec)).map(([, name]) => name),
    missing: formats.filter(([codec]) => !works(codec)).map(([, name]) => name),
  }
}
