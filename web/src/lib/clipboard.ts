// Browsers offer the async Clipboard API only in secure contexts (HTTPS or localhost), and most
// home servers are opened over plain HTTP. Fall back to a temporary readonly textarea when it is
// unavailable or rejects.
export function copyWithSelection(text: string, host?: ParentNode | null) {
  const area = document.createElement('textarea')
  area.value = text
  area.setAttribute('readonly', '')
  area.style.cssText = 'position:fixed;opacity:0;pointer-events:none'
  const focused = document.activeElement
  const target = host ?? document.body
  target.append(area)
  area.select()
  let worked = false
  try {
    worked = document.execCommand('copy')
  } finally {
    area.remove()
    if (focused instanceof HTMLElement) focused.focus({ preventScroll: true })
  }
  if (!worked) throw new DOMException('Copying was blocked')
}

export async function copyText(text: string, host?: ParentNode | null) {
  if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
    try {
      await navigator.clipboard.writeText(text)
      return
    } catch {
      // Fall through to selection-based copy when clipboard permissions are denied or unavailable.
    }
  }
  copyWithSelection(text, host)
}
