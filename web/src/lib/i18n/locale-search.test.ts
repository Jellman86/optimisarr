import assert from 'node:assert/strict'
import test from 'node:test'
import { filterLocales, LOCALE_ENGLISH_NAMES, normalizeLocaleQuery } from './locale-search.ts'

const LOCALES = [
  { code: 'en', name: 'English' },
  { code: 'de', name: 'Deutsch' },
  { code: 'es', name: 'Español' },
  { code: 'fr', name: 'Français' },
  { code: 'it', name: 'Italiano' },
  { code: 'ja', name: '日本語' },
  { code: 'pl', name: 'Polski' },
  { code: 'pt', name: 'Português' },
  { code: 'ru', name: 'Русский' },
  { code: 'vi', name: 'Tiếng Việt' },
  { code: 'zh', name: '简体中文' },
] as const

test('LOCALE_ENGLISH_NAMES covers every listed locale', () => {
  for (const locale of LOCALES) {
    assert.ok(LOCALE_ENGLISH_NAMES[locale.code]?.length > 0, `Missing English name for ${locale.code}`)
  }
})

test('normalizeLocaleQuery folds diacritics and Vietnamese đ / Polish ł', () => {
  assert.equal(normalizeLocaleQuery('  Tiếng Việt  '), 'tieng viet')
  assert.equal(normalizeLocaleQuery('Đức'), 'duc')
  assert.equal(normalizeLocaleQuery('Łódź'), 'lodz')
  assert.equal(normalizeLocaleQuery('Français'), 'francais')
})

test('filterLocales returns all locales for blank queries', () => {
  assert.equal(filterLocales(LOCALES, '').length, LOCALES.length)
  assert.equal(filterLocales(LOCALES, '   ').length, LOCALES.length)
})

test('filterLocales matches endonyms, English names, diacritic-free queries, and codes', () => {
  assert.deepEqual(filterLocales(LOCALES, 'tieng').map((l) => l.code), ['vi'])
  assert.deepEqual(filterLocales(LOCALES, 'vietnamese').map((l) => l.code), ['vi'])
  assert.deepEqual(filterLocales(LOCALES, 'vi').map((l) => l.code), ['vi'])
  assert.deepEqual(filterLocales(LOCALES, 'francais').map((l) => l.code), ['fr'])
  assert.deepEqual(filterLocales(LOCALES, 'german').map((l) => l.code), ['de'])
  assert.deepEqual(filterLocales(LOCALES, '日本語').map((l) => l.code), ['ja'])
  assert.deepEqual(filterLocales(LOCALES, 'japanese').map((l) => l.code), ['ja'])
  assert.deepEqual(filterLocales(LOCALES, 'russian').map((l) => l.code), ['ru'])
  assert.deepEqual(filterLocales(LOCALES, 'chinese').map((l) => l.code), ['zh'])
  assert.deepEqual(filterLocales(LOCALES, 'portugues').map((l) => l.code), ['pt'])
  assert.deepEqual(filterLocales(LOCALES, 'español').map((l) => l.code), ['es'])
  assert.deepEqual(filterLocales(LOCALES, 'espanol').map((l) => l.code), ['es'])
  assert.deepEqual(filterLocales(LOCALES, 'pl').map((l) => l.code), ['pl'])
})

test('filterLocales returns an empty array when nothing matches', () => {
  assert.deepEqual(filterLocales(LOCALES, 'klingon'), [])
})
