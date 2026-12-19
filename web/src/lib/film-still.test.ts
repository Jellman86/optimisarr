import assert from 'node:assert/strict'
import { test } from 'node:test'
import { filmStill } from './film-still.ts'

const at = (progress: number) => filmStill({ mediaFileId: 7, mediaKind: 'Video', progress })

test('a job shows the tenth of the film it has reached', () => {
  assert.equal(at(0), '/api/media/7/frames/0')
  assert.equal(at(0.42), '/api/media/7/frames/4')
  assert.equal(at(1), '/api/media/7/frames/9')
})

test('progress that is missing or out of range still names a real still', () => {
  assert.equal(at(Number.NaN), '/api/media/7/frames/0')
  assert.equal(at(-1), '/api/media/7/frames/0')
  assert.equal(at(3), '/api/media/7/frames/9')
})

test('only a film has stills', () => {
  for (const mediaKind of ['Audio', 'Image', 'Unknown', null, undefined]) {
    assert.equal(filmStill({ mediaFileId: 7, mediaKind, progress: 0.5 }), null)
  }
})
