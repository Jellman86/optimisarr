import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import test from 'node:test'
import type { PlaybackHold, RuleProfileSpec } from '../api.ts'
import { formatDateTime, formatShortDay } from '../format.ts'
import { newLibraryDefaults } from '../library-defaults.ts'
import { summariseLibrary } from '../library-summary.ts'
import { playbackLine, playbackPhrases, playbackSummary } from '../playback.ts'
import { pageTitle } from '../route-meta.ts'
import { pl } from './pl.ts'

const hold = (overrides: Partial<PlaybackHold>): PlaybackHold => ({
  watcher: 'Plex',
  kind: 'Other',
  title: null,
  series: null,
  season: null,
  episode: null,
  year: null,
  artist: null,
  user: null,
  device: null,
  paused: false,
  ...overrides,
})

test('Polish translation preserves Optimisarr terms and uses Polish diacritics', () => {
  assert.equal(pl.nav.dashboard, 'Pulpit')
  assert.equal(pl.nav.settings, 'Ustawienia')
  assert.equal(pl.language.label, 'Język')
  assert.match(JSON.stringify(pl), /[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ]/)
  assert.match(pl.imageCheck.how, /SSIMULACRA2/)
  assert.match(pl.settings.vmaf_hint, /VMAF/)
  assert.match(pl.libraries.vmaf_thresholds, /VMAF/)
})

test('Polish locale is registered in i18n.svelte.ts and check-locales.mjs', () => {
  const i18nSource = readFileSync(join(import.meta.dirname, 'i18n.svelte.ts'), 'utf8')
  assert.match(i18nSource, /pl:\s*async\s*\(\)\s*=>\s*\(await import\('\.\/pl'\)\)\.pl/)
  assert.match(i18nSource, /\{\s*code:\s*'pl',\s*name:\s*'Polski'\s*\}/)

  const checkSource = readFileSync(join(import.meta.dirname, '../../../scripts/check-locales.mjs'), 'utf8')
  assert.match(checkSource, /'pl'/)
})

test('Polish library summaries, playback lines, titles, and dates format cleanly', () => {
  const preset: RuleProfileSpec = {
    profile: 'ConservativeHevc',
    codec: 'hevc',
    container: 'mkv',
    crf: 22,
    hdrHandling: 'Exclude',
    videoAudioCodec: 'copy',
    videoAudioBitrateKbps: 160,
    audioTargetCodec: 'aac',
    audioBitrateKbps: 128,
    downmixToStereo: false,
    minFileSizeBytes: 0,
    skipsEfficientSources: true,
  }
  const summary = summariseLibrary(
    { ...newLibraryDefaults(), name: 'Filmy', path: '/media/movies', mediaType: 'Film' },
    { m: pl, locale: 'pl', preset, retentionDays: 14, dryRun: false },
  )

  assert.equal(summary[0].title, 'Które pliki')
  assert.match(summary[0].text, /Wszystkie pliki wideo\./)
  assert.match(summary[1].text, /Przekodowuje wideo do HEVC \(H\.265\)\./)
  assert.match(summary[3].text, /Nowy plik musi/)

  const phrases = playbackPhrases(pl)
  const line = playbackLine(
    hold({ kind: 'Movie', title: 'Solaris', year: 1972, user: 'jan', device: 'Salon TV', paused: true }),
    phrases,
  )
  assert.equal(line, 'Solaris (1972) · jan na Salon TV (pauza)')
  assert.equal(
    playbackSummary([hold({ kind: 'Track', title: 'Utwór', artist: 'Artysta' })], phrases),
    'Utwór — Artysta',
  )

  assert.equal(pageTitle('/', pl), 'Pulpit · Optimisarr')
  assert.equal(pageTitle('/settings', pl), 'Ustawienia · Optimisarr')

  assert.ok(formatShortDay('2026-11-21', 'pl').length > 0)
  assert.ok(formatDateTime('2026-09-25T06:55:00Z', new Date('2026-09-25T07:00:00Z'), 'pl').length > 0)
})
