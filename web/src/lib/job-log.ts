// Turns a log's lines into what the log view draws: attempts, and inside them single lines and
// whole commands. Pure, so the grouping and highlighting can be tested without a browser.
import type { LogEntry } from './api'

export type LogItem =
  | { type: 'line'; entry: LogEntry }
  /** A command with everything it printed, folded under one line. */
  | { type: 'run'; key: string; title: string; failed: boolean; lines: number; entries: LogEntry[] }

export type LogOutcome = 'completed' | 'ready' | 'failed' | 'cancelled' | 'waiting' | 'requeued' | 'interrupted' | 'returned'

export type LogAttempt = {
  number: number
  startedAt: string
  machine: string | null
  encoder: string | null
  outcome: LogOutcome | null
  items: LogItem[]
}

const isOutput = (entry: LogEntry) => entry.kind === 'Output'
const lineCount = (text: string) => text.split('\n').length

/** Lines stay in the order they were written; a retry starts a new group. */
export function groupAttempts(entries: LogEntry[]): LogAttempt[] {
  const attempts: LogAttempt[] = []
  let runs = new Map<string, Extract<LogItem, { type: 'run' }>>()
  for (const entry of entries) {
    let attempt = attempts.at(-1)
    if (!attempt || attempt.number !== entry.attempt) {
      attempt = { number: entry.attempt, startedAt: entry.time, machine: null, encoder: null, outcome: null, items: [] }
      attempts.push(attempt)
      runs = new Map()
    }
    if (entry.values?.machine) attempt.machine = entry.values.machine
    if (entry.values?.encoder) attempt.encoder = entry.values.encoder
    if (entry.values?.outcome) attempt.outcome = entry.values.outcome as LogOutcome

    // Commands can overlap, so their lines are matched by run, never by being next to each other.
    const run = entry.values?.run && `${entry.source}#${entry.values.run}`
    if (run) {
      let item = runs.get(run)
      if (!item) {
        item = { type: 'run', key: `${run}@${entry.time}`, title: entry.values?.tool ?? entry.source, failed: false, lines: 0, entries: [] }
        runs.set(run, item)
        attempt.items.push(item)
      }
      item.entries.push(entry)
      if (isOutput(entry)) item.lines += lineCount(entry.text)
      if (entry.code === 'tool.finished' || entry.code === 'tool.stopped') {
        item.title = entry.text
        item.failed = / exited with code /.test(entry.text)
      }
    } else if (isOutput(entry)) {
      attempt.items.push({ type: 'run', key: `${entry.source}#${entry.time}#${attempt.items.length}`, title: entry.source, failed: false, lines: lineCount(entry.text), entries: [entry] })
    } else {
      attempt.items.push({ type: 'line', entry })
    }
  }
  return attempts
}

export type LogCategory = 'queue' | 'encode' | 'check' | 'worker' | 'replace' | 'note'

/** The area a line belongs to, from its stable code rather than its words. */
export function logCategory(code: string): LogCategory {
  const area = code.slice(0, code.indexOf('.'))
  if (area === 'job' || area === 'attempt') return 'queue'
  if (area === 'encode') return 'encode'
  if (area === 'verify' || area === 'quality') return 'check'
  if (area === 'lease' || area === 'stage') return 'worker'
  if (area === 'replace') return 'replace'
  return 'note'
}

export type LogSegment = { text: string; strong: boolean }

const ENCODER = '(?:lib(?:x26[45]|svtav1|aom-av1|opus|fdk_aac|mp3lame)|(?:hevc|h264|av1|hdr)_[a-z0-9]+)'
const IMPORTANT = new RegExp(
  `\\b(?:VMAF|SSIM|PSNR|CAMBI|CQ|CRF|QP|ICQ) -?\\d+(?:\\.\\d+)?|-?\\d+(?:\\.\\d+)?%(?: (?:smaller|larger))?|\\b\\d+(?:\\.\\d+)? (?:[KMGT]i?B|kbps)\\b|\\b${ENCODER}\\b`, 'g')

/** Picks out scores, sizes and encoder names. The text itself is never changed. */
export function highlight(text: string): LogSegment[] {
  const segments: LogSegment[] = []
  let from = 0
  for (const match of text.matchAll(IMPORTANT)) {
    if (match.index > from) segments.push({ text: text.slice(from, match.index), strong: false })
    segments.push({ text: match[0], strong: true })
    from = match.index + match[0].length
  }
  if (from < text.length) segments.push({ text: text.slice(from), strong: false })
  return segments
}
