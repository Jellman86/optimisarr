import type { LocaleCode } from './i18n.svelte'

export interface LocaleOption {
  code: LocaleCode
  name: string
}

// English names let users search in English (e.g. "vietnamese", "chinese", "japanese")
// while keeping each option's visible label in its own endonym. Kept here rather than
// inline on AVAILABLE_LOCALES so existing { code, name } checks remain untouched.
export const LOCALE_ENGLISH_NAMES: Readonly<Record<LocaleCode, string>> = {
  en: 'English',
  de: 'German',
  es: 'Spanish',
  fr: 'French',
  it: 'Italian',
  ja: 'Japanese',
  pl: 'Polish',
  pt: 'Portuguese',
  ru: 'Russian',
  vi: 'Vietnamese',
  zh: 'Chinese',
}

// Strip combining marks and fold characters that NFD does not decompose (đ, ł)
// so queries like "tieng", "francais", and "espanol" match cleanly.
export function normalizeLocaleQuery(value: string): string {
  return value
    .trim()
    .normalize('NFD')
    .replace(/\p{M}/gu, '')
    .replace(/[đĐ]/g, 'd')
    .replace(/[łŁ]/g, 'l')
    .toLowerCase()
}

export function filterLocales<T extends LocaleOption>(locales: ReadonlyArray<T>, query: string): T[] {
  const needle = normalizeLocaleQuery(query)
  if (!needle) return [...locales]
  return locales.filter((locale) => {
    const code = normalizeLocaleQuery(locale.code)
    const endonym = normalizeLocaleQuery(locale.name)
    const english = normalizeLocaleQuery(LOCALE_ENGLISH_NAMES[locale.code] ?? '')
    return code.includes(needle) || endonym.includes(needle) || english.includes(needle)
  })
}
