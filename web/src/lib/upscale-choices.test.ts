import test from 'node:test'
import assert from 'node:assert/strict'
import { isPossibleChoice, noiseLevelsFor, scalesFor, toPossibleChoice, withSaved } from './upscale-choices.ts'

// The same table as RealCuganModelCatalog on the server, which refuses anything else.
const shipped: Record<string, Record<number, number[]>> = {
  mixed: { 2: [-1, 0, 1, 2, 3], 3: [-1, 0, 3], 4: [-1, 0, 3] },
  pro: { 2: [-1, 0, 3], 3: [-1, 0, 3] },
  nose: { 2: [0] },
}

test('each model offers only the sizes and noise levels it ships', () => {
  for (const [model, scales] of Object.entries(shipped)) {
    assert.deepEqual(scalesFor(model), Object.keys(scales).map(Number), model)
    for (const [scale, levels] of Object.entries(scales)) assert.deepEqual(noiseLevelsFor(model, Number(scale)), levels, `${model} ${scale}x`)
  }
})

test('a choice that exists is left alone', () => {
  for (const [preset, scales] of Object.entries(shipped)) {
    for (const [scale, levels] of Object.entries(scales)) {
      for (const noiseLevel of levels) assert.deepEqual(toPossibleChoice({ preset, scale: Number(scale), noiseLevel }), { preset, scale: Number(scale), noiseLevel })
    }
  }
})

test('a size the model does not have becomes the nearest it has', () => {
  assert.deepEqual(toPossibleChoice({ preset: 'pro', scale: 4, noiseLevel: 3 }), { preset: 'pro', scale: 3, noiseLevel: 3 })
  assert.deepEqual(toPossibleChoice({ preset: 'nose', scale: 4, noiseLevel: 3 }), { preset: 'nose', scale: 2, noiseLevel: 0 })
})

test('a noise level the model does not have becomes the nearest it has', () => {
  assert.equal(toPossibleChoice({ preset: 'mixed', scale: 3, noiseLevel: 1 }).noiseLevel, 0)
  assert.equal(toPossibleChoice({ preset: 'mixed', scale: 4, noiseLevel: 2 }).noiseLevel, 3)
  assert.equal(toPossibleChoice({ preset: 'pro', scale: 2, noiseLevel: 1 }).noiseLevel, 0)
  assert.equal(toPossibleChoice({ preset: 'nose', scale: 2, noiseLevel: -1 }).noiseLevel, 0)
})

test('a model this page does not know keeps its saved choice', () => {
  assert.deepEqual(toPossibleChoice({ preset: 'future', scale: 8, noiseLevel: 5 }), { preset: 'future', scale: 8, noiseLevel: 5 })
  assert.deepEqual(scalesFor('future'), [])
})

test('a combination is possible only when its model ships it', () => {
  assert.equal(isPossibleChoice({ preset: 'mixed', scale: 2, noiseLevel: 1 }), true)
  assert.equal(isPossibleChoice({ preset: 'mixed', scale: 4, noiseLevel: 1 }), false)
  assert.equal(isPossibleChoice({ preset: 'pro', scale: 4, noiseLevel: 0 }), false)
  assert.equal(isPossibleChoice({ preset: 'future', scale: 8, noiseLevel: 5 }), true)
})

test('a saved size or noise level the model does not have is still listed', () => {
  assert.deepEqual(withSaved(scalesFor('nose'), 4), [2, 4])
  assert.deepEqual(withSaved(noiseLevelsFor('mixed', 4), 1), [-1, 0, 3, 1])
  assert.deepEqual(withSaved(noiseLevelsFor('nose', 4), 0), [0])
  assert.deepEqual(withSaved(scalesFor('pro'), 3), [2, 3])
})
