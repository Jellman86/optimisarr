const styles = ['precession', 'stellar', 'pulse', 'frame-stack'] as const
export type BrandStyle = typeof styles[number]

export function isBrandStyle(value: string | null): value is BrandStyle {
  return styles.some(style => style === value)
}

export function parseBrandStyle(value: string | null): BrandStyle {
  return isBrandStyle(value) ? value : 'precession'
}

export function brandAsset(style: BrandStyle, dark: boolean, working: boolean, favicon = false) {
  const directory = style === 'precession' ? '/brand' : `/brand/${style}`
  return `${directory}/${favicon ? 'favicon-' : ''}${dark ? 'dark' : 'light'}-${working ? 'excited' : 'steady'}.${favicon ? 'png' : 'webp'}`
}
