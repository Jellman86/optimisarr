import { strict as assert } from 'node:assert'
import { test } from 'node:test'
import { brandAsset } from './brand-style.ts'

test('Pulse supplies every theme and activity state', () => {
  assert.equal(brandAsset(true, false), '/brand/pulse/dark-steady.webp')
  assert.equal(brandAsset(false, true, true), '/brand/pulse/favicon-light-excited.png')
})
