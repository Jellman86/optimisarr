/// <reference types="vite/client" />
import { en, type Messages } from './en'

// Re-exported so components can import the contract type from the i18n entry point.
// `npm run check` (svelte-check + tsc, run in CI) is the translation-completeness gate:
// a locale that doesn't satisfy `Messages` fails the build.
export type { Messages }

// Load translations on demand so adding languages does not inflate the initial application chunk.
// Each imported locale is independently typed as Messages, and therefore still fails compilation
// if it is incomplete.
const LOADERS = {
  en: async () => en,
  de: async () => (await import('./de')).de,
  es: async () => (await import('./es')).es,
  fr: async () => (await import('./fr')).fr,
  it: async () => (await import('./it')).it,
  ja: async () => (await import('./ja')).ja,
  pl: async () => (await import('./pl')).pl,
  pt: async () => (await import('./pt')).pt,
  ru: async () => (await import('./ru')).ru,
  vi: async () => (await import('./vi')).vi,
  zh: async () => (await import('./zh')).zh,
} satisfies Record<string, () => Promise<Messages>>

export type LocaleCode = keyof typeof LOADERS

// Shown in the language selector, in each language's own name (endonym).
export const AVAILABLE_LOCALES: ReadonlyArray<{ code: LocaleCode; name: string }> = [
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
]

const STORAGE_KEY = 'optimisarr:locale'

// Development builds only: English stretched by 40% (see pseudo-locale.ts), chosen by storing this
// code under STORAGE_KEY. It is never offered as a language, and the guard on import.meta.env.DEV
// lets a production build drop it entirely.
export const PSEUDO_LOCALE = 'en-XA'

function wantsPseudoLocale(): boolean {
  try {
    return localStorage.getItem(STORAGE_KEY) === PSEUDO_LOCALE
  } catch {
    return false
  }
}

function isLocale(code: string): code is LocaleCode {
  return code in LOADERS
}

function setDocumentLanguage(code: LocaleCode) {
  if (typeof document !== 'undefined') document.documentElement.lang = code
}

function detectInitial(): LocaleCode {
  try {
    const saved = localStorage.getItem(STORAGE_KEY)
    if (saved && isLocale(saved)) return saved
  } catch {
    // localStorage unavailable (private mode / SSR) — fall through to detection.
  }
  const nav = typeof navigator !== 'undefined' ? navigator.language.slice(0, 2).toLowerCase() : 'en'
  return isLocale(nav) ? nav : 'en'
}

function createI18n() {
  let locale = $state<LocaleCode>('en')
  let messages = $state<Messages>(en)
  let loadSequence = 0

  // Resolves to false only when the language could not load, which leaves the one on screen in
  // place. A choice overtaken by a newer one has nothing to report.
  async function apply(code: LocaleCode, persist: boolean): Promise<boolean> {
    const sequence = ++loadSequence
    let loaded: Messages
    try {
      loaded = await LOADERS[code]()
    } catch {
      if (sequence !== loadSequence) return true
      // The language found at start-up is declared before it loads, so take that back.
      setDocumentLanguage(locale)
      return false
    }
    if (sequence !== loadSequence) return true
    locale = code
    messages = loaded
    setDocumentLanguage(code)
    if (!persist) return true
    try {
      localStorage.setItem(STORAGE_KEY, code)
    } catch {
      // Persisting the choice is best-effort; the in-memory selection still applies.
    }
    return true
  }

  const initial = detectInitial()
  setDocumentLanguage(initial)
  if (import.meta.env.DEV && wantsPseudoLocale()) {
    void import('./pseudo-locale').then(({ pseudoLocalise }) => {
      if (loadSequence !== 0) return
      messages = pseudoLocalise(en)
      if (typeof document !== 'undefined') document.documentElement.lang = PSEUDO_LOCALE
    })
  } else if (initial !== 'en') void apply(initial, false)

  return {
    get locale() {
      return locale
    },
    // The active locale's messages, fully typed. Reading this in markup makes the
    // component re-render when the language changes.
    get m(): Messages {
      return messages
    },
    // Resolves to whether the choice could be honoured; it never rejects.
    async set(code: string): Promise<boolean> {
      return isLocale(code) && apply(code, true)
    },
  }
}

export const i18n = createI18n()

export function mediaTypeLabel(mediaType: string, messages: Messages): string {
  switch (mediaType) {
    case 'Film': return messages.common.media_type_film
    case 'TV':
    case 'Tv': return messages.common.media_type_tv
    case 'Music': return messages.common.media_type_music
    case 'Photo': return messages.common.media_type_photo
    case 'Other': return messages.common.media_type_other
    default: return mediaType
  }
}

// Interpolation is rune-free so pure logic modules (and their node tests) can format a message
// without importing this reactive registry; re-exported here as the public i18n entry point.
export { plural, t } from './interpolate.ts'

