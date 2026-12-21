import type { ColourScheme } from './theme'

export function brandAsset(dark: boolean, working: boolean, favicon = false, scheme: ColourScheme = 'pulse') {
  const folder = scheme === 'pulse' ? '/brand/pulse' : `/brand/pulse/${scheme}`
  return `${folder}/${favicon ? 'favicon-' : ''}${dark ? 'dark' : 'light'}-${working ? 'excited' : 'steady'}.${favicon ? 'png' : 'webp'}`
}
