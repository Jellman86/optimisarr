import assert from 'node:assert/strict'
import test from 'node:test'
import { encoderFamily, encoderFormats, encoderIgnores, encoderName } from './encoder-support.ts'

test('the encoder is known only when one fixed encoder does every job', () => {
  assert.equal(encoderFamily('Auto', 'hevc', false), null)
  assert.equal(encoderFamily('IntelQsv', 'hevc', true), null)
  assert.equal(encoderFamily(undefined, 'hevc', false), null)
  assert.equal(encoderFamily('Cpu', 'hevc', false), 'x26x')
  assert.equal(encoderFamily('Cpu', 'AV1', false), 'svtav1')
  assert.equal(encoderFamily('NvidiaNvenc', 'av1', false), 'nvenc')
  assert.equal(encoderFamily('IntelQsv', 'hevc', false), 'qsv')
  assert.equal(encoderFamily('Vaapi', 'h264', false), 'vaapi')
})

test('each encoder ignores exactly what the server would not pass to it', () => {
  const settings = ['contentTune', 'maxBitrate', 'minBitrate', 'adaptiveQuantisation'] as const
  const ignoredBy = (family: Parameters<typeof encoderIgnores>[0]) => settings.filter((setting) => encoderIgnores(family, setting))

  assert.deepEqual(ignoredBy('x26x'), [])
  assert.deepEqual(ignoredBy('nvenc'), ['contentTune', 'minBitrate'])
  assert.deepEqual(ignoredBy('svtav1'), ['contentTune', 'maxBitrate', 'minBitrate'])
  assert.deepEqual(ignoredBy('qsv'), settings)
  assert.deepEqual(ignoredBy('vaapi'), settings)
})

test('nothing is called ignored while the encoder is not known', () => {
  assert.equal(encoderIgnores(null, 'contentTune'), false)
  assert.equal(encoderName('qsv'), 'Intel Quick Sync')
})

const here = (...names: [string, string, boolean][]) => names.map(([mode, codec, available]) => ({ name: `${codec}_${mode}`, mode, codec, available }))

test('the formats an encoder can make are the ones that passed the test on this server', () => {
  const tested = here(['CPU', 'hevc', true], ['CPU', 'h264', true], ['CPU', 'av1', true], ['Intel QSV', 'hevc', true], ['Intel QSV', 'h264', true], ['Intel QSV', 'av1', false], ['VAAPI', 'hevc', false])

  assert.deepEqual(encoderFormats('IntelQsv', tested), { works: ['HEVC', 'H.264'], missing: ['AV1'] })
  assert.deepEqual(encoderFormats('Cpu', tested), { works: ['HEVC', 'H.264', 'AV1'], missing: [] })
  assert.deepEqual(encoderFormats('Vaapi', tested), { works: [], missing: ['HEVC', 'H.264', 'AV1'] })
  assert.deepEqual(encoderFormats('NvidiaNvenc', tested), { works: [], missing: ['HEVC', 'H.264', 'AV1'] })
})

test('nothing is said about an encoder before the test has answered, or when it is chosen per job', () => {
  assert.equal(encoderFormats('IntelQsv', null), null)
  assert.equal(encoderFormats('IntelQsv', []), null)
  assert.equal(encoderFormats('Auto', here(['CPU', 'hevc', true])), null)
})
