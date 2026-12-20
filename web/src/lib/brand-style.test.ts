import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { brandAsset } from './brand-style.ts'

test('Pulse supplies every theme and activity state', () => {
  assert.equal(brandAsset(true, false), '/brand/pulse/dark-steady.webp')
  assert.equal(brandAsset(false, true, true), '/brand/pulse/favicon-light-excited.png')
})

test('coloured stills and tab icons keep the Pulse activity and brightness variants', () => {
  for (const scheme of ['green', 'blue'] as const) {
    assert.equal(brandAsset(true, false, false, scheme), `/brand/pulse/${scheme}/dark-steady.webp`)
    assert.equal(brandAsset(false, true, true, scheme), `/brand/pulse/${scheme}/favicon-light-excited.png`)
  }
})
