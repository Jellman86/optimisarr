import assert from 'node:assert/strict'
import test from 'node:test'
import { SUGGESTED_IMAGE_SCORE, imageLimits, isUnderUsualQuality, ssimCanRefuseResizing, usualImageQuality, usualImageQualityForSsim } from './image-limits.ts'

test('the named limits run from strictest to most relaxed, and the suggested one is among them', () => {
  assert.deepEqual(imageLimits.map((limit) => limit.value), [85, 80, 70, 50])
  assert.equal(imageLimits.find((limit) => limit.value === SUGGESTED_IMAGE_SCORE)?.name, 'very_good')
})

test('each named limit asks for the quality that most measured pictures needed', () => {
  const needed = (format: string) => imageLimits.map((limit) => usualImageQuality(format, limit.value))
  // FFmpeg writes JPEG 99 and 100 the same, so 99 is the lowest that reaches 80.
  assert.deepEqual(needed('jpeg'), [null, 99, 90, 70])
  assert.deepEqual(needed('webp'), [98, 95, 85, 55])
})

test('the usual SSIM limit asks for far more than the quality a new library starts with', () => {
  assert.equal(usualImageQualityForSsim('jpeg', 0.95), 95)
  assert.equal(usualImageQualityForSsim('webp', 0.95), 90)
  assert.equal(usualImageQualityForSsim('jpeg', 0.99), null)
})

test('a limit no conversion meets has no quality, and a format that was not measured says nothing', () => {
  assert.equal(usualImageQuality('webp', 90), null)
  assert.equal(usualImageQuality('avif', 80), undefined)
  assert.equal(usualImageQuality('constructor', 80), undefined)
})

test('nothing is claimed about qualities lower than the ones that were measured', () => {
  assert.equal(isUnderUsualQuality('jpeg', 69, usualImageQuality('jpeg', 50)!), true)
  assert.equal(isUnderUsualQuality('jpeg', 70, usualImageQuality('jpeg', 50)!), false)
  assert.equal(isUnderUsualQuality('jpeg', 30, usualImageQuality('jpeg', 20)!), false)
})

test('a low SSIM limit accepts an image that was only made smaller', () => {
  assert.equal(ssimCanRefuseResizing(0.95), true)
  assert.equal(ssimCanRefuseResizing(0.5), false)
})
