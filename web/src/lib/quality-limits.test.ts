import assert from 'node:assert/strict'
import test from 'node:test'
import { limitStop } from './quality-limits.ts'
import { soundLimits } from './sound-limits.ts'

test('a saved limit is shown as its named stop only when it is exactly that number', () => {
  assert.equal(limitStop(soundLimits, 0.002), 2)
  assert.equal(limitStop(soundLimits, 0.001), -1)
  assert.equal(limitStop(soundLimits, 0), -1)
  assert.equal(limitStop(soundLimits, null), -1)
  assert.equal(limitStop(soundLimits, Number.NaN), -1)
})
