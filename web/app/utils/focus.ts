const focusable = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), video[controls], [tabindex]:not([tabindex="-1"])'

/** Keeps Tab and Shift+Tab inside a modal dialog instead of letting focus escape to the browser chrome. */
export function trapTab(event: KeyboardEvent, root: HTMLElement | null) {
  if (event.key !== 'Tab' || !root) return
  const candidates = [...root.querySelectorAll<HTMLElement>(focusable)]
    .filter((element) => element.offsetParent !== null || element === document.activeElement)
  const first = candidates[0]
  const last = candidates[candidates.length - 1]
  if (!first || !last) return
  const active = document.activeElement
  if (event.shiftKey && (active === first || !root.contains(active))) {
    event.preventDefault()
    last.focus()
  }
  else if (!event.shiftKey && (active === last || !root.contains(active))) {
    event.preventDefault()
    first.focus()
  }
}
