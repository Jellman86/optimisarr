import assert from 'node:assert/strict'
import test from 'node:test'
import { SUGGESTED_SOUND_LIMIT, isBitrateTooLow, searchableBitrate, soundLimits, soundLimitStop, usualBitrate } from './sound-limits.ts'

test('the named limits run from strictest to most relaxed, and the suggested one is among them', () => {
  const values = soundLimits.map((limit) => limit.value)
  assert.deepEqual(values, [0.0005, 0.0015, 0.002, 0.004, 0.01])
  assert.equal(soundLimits.find((limit) => limit.value === SUGGESTED_SOUND_LIMIT)?.name, 'close')
})

test('each named limit asks for the bitrate that most measured soundtracks needed', () => {
  const needed = (codec: string) => soundLimits.map((limit) => usualBitrate(codec, limit.value))
  assert.deepEqual(needed('aac'), [null, 192, 128, 96, 64])
  assert.deepEqual(needed('opus'), [128, 96, 64, 64, 64])
  assert.deepEqual(needed('mp3'), [192, 128, 128, 128, 128])
})

test('a limit no conversion meets has no bitrate, and a format that was not measured says nothing', () => {
  assert.equal(usualBitrate('opus', 0), null)
  assert.equal(usualBitrate('opus', 0.0001), null)
  assert.equal(usualBitrate('copy', 0.002), undefined)
  assert.equal(usualBitrate('constructor', 0.002), undefined)
})

test('a saved limit is shown as its named stop only when it is exactly that number', () => {
  assert.equal(soundLimitStop(0.002), 2)
  assert.equal(soundLimitStop(0.001), -1)
  assert.equal(soundLimitStop(0), -1)
  assert.equal(soundLimitStop(null), -1)
  assert.equal(soundLimitStop(Number.NaN), -1)
})

test('a bitrate is too low only when a higher one was measured to be needed', () => {
  assert.equal(isBitrateTooLow('aac', 0.0015, 160), true)
  assert.equal(isBitrateTooLow('aac', 0.0015, 192), false)
  // 128 is the lowest MP3 bitrate measured, so nothing says that 96 would not do.
  assert.equal(isBitrateTooLow('mp3', 0.01, 96), false)
  assert.equal(isBitrateTooLow('opus', 0.002, 48), false)
  assert.equal(isBitrateTooLow('aac', 0, 320), false)
  assert.equal(isBitrateTooLow('copy', 0.002, 64), false)
})

test('a search starts only from bitrates the server can use', () => {
  const nearest = (codec: string, rates: number[]) => rates.map((rate) => searchableBitrate(codec, rate))
  assert.deepEqual(nearest('aac', [32, 48, 100, 320, 512]), [48, 48, 100, 320, 320])
  assert.deepEqual(nearest('opus', [32, 100, 256, 320]), [48, 100, 256, 256])
  assert.deepEqual(nearest('mp3', [32, 64, 100, 140, 192, 300, 512]), [64, 64, 96, 128, 192, 320, 320])
  assert.equal(searchableBitrate('copy', 20), 20)
})
