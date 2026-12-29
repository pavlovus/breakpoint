/** Shared table look: quiet header, hairline rows, a hover that follows the pointer across the row. */
export const table = {
  // relative: keeps absolutely placed sr-only text inside the scrolling box, or it widens the page on a phone.
  wrap: 'relative overflow-x-auto rounded-xl border border-rule bg-surface',
  caption: 'px-5 pt-4 pb-3 text-left text-[15px] font-semibold text-ink',
  head: 'border-y border-rule-soft bg-sunken/70 text-xs text-muted',
  th: 'px-3 py-2.5 font-medium first:pl-5 last:pr-5',
  row: 'border-b border-rule-soft transition-colors duration-150 last:border-0 hover:bg-sunken/60',
  td: 'px-3 py-2.5 first:pl-5 last:pr-5',
} as const
