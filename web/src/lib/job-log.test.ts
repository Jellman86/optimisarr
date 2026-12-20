import assert from 'node:assert/strict'
import test from 'node:test'
import { groupAttempts, highlight, logCategory } from './job-log.ts'

const entry = (attempt: number, text: string, extra: Record<string, unknown> = {}) => ({
  time: '2026-01-01T00:00:00Z', attempt, source: 'Server', level: 'Info', kind: 'Step', code: 'job.test', text, values: null, ...extra,
}) as Parameters<typeof groupAttempts>[0][number]

test('lines are grouped by attempt with the machine, encoder and outcome', () => {
  const attempts = groupAttempts([
    entry(0, 'Queued'),
    entry(1, 'Studio Mac took the job', { values: { machine: 'Studio Mac' } }),
    entry(1, 'Encoding', { values: { encoder: 'hevc_videotoolbox' } }),
    entry(1, 'gone', { values: { outcome: 'interrupted' } }),
    entry(2, 'Started', { values: { machine: 'Server' } }),
  ])
  assert.deepEqual(attempts.map(a => [a.number, a.machine, a.encoder, a.outcome, a.items.length]), [
    [0, null, null, null, 1], [1, 'Studio Mac', 'hevc_videotoolbox', 'interrupted', 3], [2, 'Server', null, null, 1],
  ])
})

test('overlapping commands each keep their own output', () => {
  const run = (id: string, kind: string, code: string, text: string) => entry(1, text, { kind, code, values: { run: id, tool: 'ffmpeg' } })
  const [attempt] = groupAttempts([
    run('1', 'Command', 'tool.started', 'ffmpeg -i a'), run('2', 'Command', 'tool.started', 'ffmpeg -i b'),
    run('1', 'Output', 'tool.output', 'one\ntwo'), run('2', 'Output', 'tool.output', 'three'),
    run('1', 'Command', 'tool.finished', 'ffmpeg exited with code 1 after 2.0 s'),
  ])
  const runs = attempt.items.map(item => item.type === 'run' ? [item.title, item.failed, item.lines, item.entries.length] : null)
  assert.deepEqual(runs, [['ffmpeg exited with code 1 after 2.0 s', true, 2, 3], ['ffmpeg', false, 1, 2]])
})

test('highlighting marks scores, sizes and encoders and keeps every character', () => {
  const text = 'Original 4 GB, new file 1.5 GB (62.5% smaller): VMAF 93.2 with hevc_nvenc at CQ 24 <b>'
  const segments = highlight(text)
  assert.equal(segments.map(s => s.text).join(''), text)
  assert.deepEqual(segments.filter(s => s.strong).map(s => s.text), ['4 GB', '1.5 GB', '62.5% smaller', 'VMAF 93.2', 'hevc_nvenc', 'CQ 24'])
})

test('areas come from the code', () => {
  assert.deepEqual(['job.queued', 'encode.started', 'verify.failed', 'stage.Encoding', 'replace.done', 'server.Warning', 'odd'].map(logCategory),
    ['queue', 'encode', 'check', 'worker', 'replace', 'note', 'note'])
})
