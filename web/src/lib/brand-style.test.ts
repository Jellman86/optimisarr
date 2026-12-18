import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { parseBrandStyle, brandAsset } from './brand-style.ts'

test('precession is the default while a saved stellar choice is retained', () => {
  for (const value of [null, '', 'unknown', 'precession']) assert.equal(parseBrandStyle(value), 'precession')
  assert.equal(parseBrandStyle('stellar'), 'stellar')
})

test('icon styles have distinct theme and activity assets without replacing the original', () => {
  assert.equal(brandAsset('precession', true, false, true), '/brand/favicon-dark-steady.png')
  assert.equal(brandAsset('stellar', false, true, true), '/brand/stellar/favicon-light-excited.png')
  assert.equal(brandAsset('stellar', true, false), '/brand/stellar/dark-steady.webp')
})

for (const style of ['pulse', 'frame-stack'] as const) {
  test(`${style} survives a reload and uses its own themed artwork`, () => {
    assert.equal(parseBrandStyle(style), style)
    assert.equal(brandAsset(style, true, false), `/brand/${style}/dark-steady.webp`)
    assert.equal(brandAsset(style, false, true, true), `/brand/${style}/favicon-light-excited.png`)
  })
}
