import { describe, it } from 'node:test'
import assert from 'node:assert/strict'
import { defaultQueueSort, matchesQueueQuery, sortQueueJobs, type QueueControllableJob } from './queue-controls.ts'

function makeJob(overrides: Partial<QueueControllableJob> & { id: number }): QueueControllableJob {
  return {
    libraryId: 1,
    relativePath: `Films/Film ${overrides.id}.mkv`,
    status: 'Completed',
    enqueuedAt: '2026-12-01T10:00:00Z',
    startedAt: null,
    finishedAt: null,
    sourceSizeBytes: 1_000_000_000,
    outputSizeBytes: 500_000_000,
    videoEncoder: 'hevc_nvenc',
    workerName: null,
    errorMessage: null,
    enqueueReason: null,
    ...overrides,
  }
}

describe('queue controls', () => {
  it('defaults Completed and Failed filters to newest finished and active views to queue order', () => {
    assert.equal(defaultQueueSort('completed'), 'newest_finished')
    assert.equal(defaultQueueSort('failed'), 'newest_finished')
    assert.equal(defaultQueueSort('all'), 'queue')
    assert.equal(defaultQueueSort('active'), 'queue')
    assert.equal(defaultQueueSort('ready'), 'queue')
    assert.equal(defaultQueueSort('review'), 'queue')
  })

  it('sorts newest finished first with deterministic id tie-break', () => {
    const oldest = makeJob({ id: 1, finishedAt: '2026-12-01T10:00:00Z' })
    const newest = makeJob({ id: 2, finishedAt: '2026-12-20T10:00:00Z' })
    const sameTimeHigherId = makeJob({ id: 5, finishedAt: '2026-12-20T10:00:00Z' })
    const neverFinished = makeJob({ id: 3, enqueuedAt: '2026-12-10T10:00:00Z', finishedAt: null })

    const sorted = sortQueueJobs([oldest, newest, neverFinished, sameTimeHigherId], 'newest_finished')
    assert.deepEqual(sorted.map(j => j.id), [5, 2, 3, 1])
  })

  it('sorts newest queued, largest saving, and largest file cleanly', () => {
    const smallSaving = makeJob({ id: 1, enqueuedAt: '2026-12-01T00:00:00Z', sourceSizeBytes: 500, outputSizeBytes: 400 })
    const bigSaving = makeJob({ id: 2, enqueuedAt: '2026-12-03T00:00:00Z', sourceSizeBytes: 2000, outputSizeBytes: 500 })
    const unknownOutput = makeJob({ id: 3, enqueuedAt: '2026-12-02T00:00:00Z', sourceSizeBytes: 5000, outputSizeBytes: null })

    assert.deepEqual(sortQueueJobs([smallSaving, bigSaving, unknownOutput], 'queue').map(j => j.id), [1, 2, 3])
    assert.deepEqual(sortQueueJobs([smallSaving, bigSaving, unknownOutput], 'newest_queued').map(j => j.id), [2, 3, 1])
    assert.deepEqual(sortQueueJobs([smallSaving, bigSaving, unknownOutput], 'largest_saving').map(j => j.id), [2, 1, 3])
    assert.deepEqual(sortQueueJobs([smallSaving, bigSaving, unknownOutput], 'largest_file').map(j => j.id), [3, 2, 1])
  })

  it('matches search queries against path, encoder, worker, error, and job id', () => {
    const job = makeJob({
      id: 42109,
      relativePath: 'TV/Slow Horses/S06E01.mkv',
      videoEncoder: 'hevc_nvenc',
      workerName: 'PICARD',
      errorMessage: 'VMAF below target',
    })

    assert.equal(matchesQueueQuery(job, ''), true)
    assert.equal(matchesQueueQuery(job, 'slow horses'), true)
    assert.equal(matchesQueueQuery(job, 'PICARD'), true)
    assert.equal(matchesQueueQuery(job, 'nvenc'), true)
    assert.equal(matchesQueueQuery(job, 'vmaf'), true)
    assert.equal(matchesQueueQuery(job, '42109'), true)
    assert.equal(matchesQueueQuery(job, '#42109'), true)
    assert.equal(matchesQueueQuery(job, 'unmatched-string'), false)
  })
})
