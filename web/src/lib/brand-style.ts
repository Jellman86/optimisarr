export function brandAsset(dark: boolean, working: boolean, favicon = false) {
  return `/brand/pulse/${favicon ? 'favicon-' : ''}${dark ? 'dark' : 'light'}-${working ? 'excited' : 'steady'}.${favicon ? 'png' : 'webp'}`
}
