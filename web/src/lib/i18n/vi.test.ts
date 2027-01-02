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
import { vi } from './vi.ts'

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

test('Vietnamese translation preserves Optimisarr terms and uses Vietnamese diacritics', () => {
  assert.equal(vi.nav.dashboard, 'Tổng quan')
  assert.equal(vi.nav.settings, 'Cài đặt')
  assert.equal(vi.language.label, 'Ngôn ngữ')
  assert.match(JSON.stringify(vi), /[ăâđêôơưĂÂĐÊÔƠƯạảấầẩẫậắằẳẵặẹẻẽếềểễệọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹ]/)
  assert.match(vi.imageCheck.how, /SSIMULACRA2/)
  assert.match(vi.settings.vmaf_hint, /VMAF/)
  assert.match(vi.libraries.vmaf_thresholds, /VMAF/)
})

test('Vietnamese locale is registered in i18n.svelte.ts and check-locales.mjs', () => {
  const i18nSource = readFileSync(join(import.meta.dirname, 'i18n.svelte.ts'), 'utf8')
  assert.match(i18nSource, /vi:\s*async\s*\(\)\s*=>\s*\(await import\('\.\/vi'\)\)\.vi/)
  assert.match(i18nSource, /\{\s*code:\s*'vi',\s*name:\s*'Tiếng Việt'\s*\}/)

  const checkSource = readFileSync(join(import.meta.dirname, '../../../scripts/check-locales.mjs'), 'utf8')
  assert.match(checkSource, /'vi'/)
})

test('Vietnamese library summaries, playback lines, titles, and dates format cleanly', () => {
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
    { ...newLibraryDefaults(), name: 'Phim', path: '/media/movies', mediaType: 'Film' },
    { m: vi, locale: 'vi', preset, retentionDays: 14, dryRun: false },
  )

  assert.equal(summary[0].title, 'Tệp nào')
  assert.match(summary[0].text, /Toàn bộ tệp video\./)
  assert.match(summary[1].text, /Mã hoá lại video sang HEVC \(H\.265\)\./)
  assert.match(summary[3].text, /Tệp mới phải/)

  const phrases = playbackPhrases(vi)
  const line = playbackLine(
    hold({ kind: 'Movie', title: 'Solaris', year: 1972, user: 'jan', device: 'Salon TV', paused: true }),
    phrases,
  )
  assert.equal(line, 'Solaris (1972) · jan trên Salon TV (tạm dừng)')
  assert.equal(
    playbackSummary([hold({ kind: 'Track', title: 'Bài hát', artist: 'Nghệ sĩ' })], phrases),
    'Bài hát bởi Nghệ sĩ',
  )

  assert.equal(pageTitle('/', vi), 'Tổng quan · Optimisarr')
  assert.equal(pageTitle('/settings', vi), 'Cài đặt · Optimisarr')

  assert.ok(formatShortDay('2026-11-21', 'vi').length > 0)
  assert.ok(formatDateTime('2026-09-25T06:55:00Z', new Date('2026-09-25T07:00:00Z'), 'vi').length > 0)
})
