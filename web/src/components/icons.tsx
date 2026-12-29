import type { ReactNode, SVGProps } from 'react'

/**
 * A handful of hand-drawn 16 px line icons (ADR-044: no icon package). Decorative only: the control that holds one
 * always carries its own text or aria-label, so every icon is aria-hidden.
 */
function Icon({ children, ...props }: SVGProps<SVGSVGElement> & { children: ReactNode }) {
  return (
    <svg
      viewBox="0 0 16 16"
      width="16"
      height="16"
      fill="none"
      stroke="currentColor"
      strokeWidth={1.6}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden
      focusable={false}
      {...props}
    >
      {children}
    </svg>
  )
}

type P = SVGProps<SVGSVGElement>

export const ArrowLeftIcon = (p: P) => <Icon {...p}><path d="M13 8H3.5M7.5 4 3.5 8l4 4" /></Icon>
export const ChevronRightIcon = (p: P) => <Icon {...p}><path d="m6 3.5 4.5 4.5L6 12.5" /></Icon>
export const ChevronDownIcon = (p: P) => <Icon {...p}><path d="M3.5 6 8 10.5 12.5 6" /></Icon>
export const ArrowUpIcon = (p: P) => <Icon {...p}><path d="M8 13V3.5M4 7.5l4-4 4 4" /></Icon>
export const ArrowDownIcon = (p: P) => <Icon {...p}><path d="M8 3v9.5M4 8.5l4 4 4-4" /></Icon>
export const ExternalIcon = (p: P) => <Icon {...p}><path d="M6 3.5H3.5v9h9V10M9 3h4v4M13 3 7.5 8.5" /></Icon>
export const DownloadIcon = (p: P) => <Icon {...p}><path d="M8 2.5v7.5M4.8 7 8 10.2 11.2 7M3 13.2h10" /></Icon>
export const PrintIcon = (p: P) => <Icon {...p}><path d="M4.5 6V2.5h7V6M4.5 11.5H3v-5.5h10v5.5h-1.5M4.5 9.5h7v4h-7z" /></Icon>
export const CopyIcon = (p: P) => <Icon {...p}><rect x="5.5" y="5.5" width="7.5" height="7.5" rx="1.5" /><path d="M10.5 3.5V3A1 1 0 0 0 9.5 2H4a1 1 0 0 0-1 1v5.5a1 1 0 0 0 1 1h.5" /></Icon>
export const CheckIcon = (p: P) => <Icon {...p}><path d="m3.5 8.5 3 3 6-7" /></Icon>
export const CrossIcon = (p: P) => <Icon {...p}><path d="m4 4 8 8M12 4l-8 8" /></Icon>
export const DashIcon = (p: P) => <Icon {...p}><path d="M4 8h8" /></Icon>
export const PlusIcon = (p: P) => <Icon {...p}><path d="M8 3.5v9M3.5 8h9" /></Icon>
export const PlayIcon = (p: P) => <Icon {...p}><path d="M5 3.5v9l7.5-4.5z" fill="currentColor" stroke="none" /></Icon>
export const StopIcon = (p: P) => <Icon {...p}><rect x="4" y="4" width="8" height="8" rx="1.2" fill="currentColor" stroke="none" /></Icon>
export const TrashIcon = (p: P) => <Icon {...p}><path d="M3 4.5h10M6.5 4.5V3h3v1.5M4.5 4.5l.6 8.5h5.8l.6-8.5" /></Icon>
export const LinkIcon = (p: P) => <Icon {...p}><path d="M7 9a2.5 2.5 0 0 0 3.5 0l2-2A2.5 2.5 0 0 0 9 3.5l-.7.7M9 7a2.5 2.5 0 0 0-3.5 0l-2 2A2.5 2.5 0 0 0 7 12.5l.7-.7" /></Icon>
export const FlagIcon = (p: P) => <Icon {...p}><path d="M4 13.5V3M4 3.5h7.5L10 6l1.5 2.5H4" /></Icon>
export const CompareIcon = (p: P) => <Icon {...p}><path d="M5 13V6M11 13V3M2.5 13h11" /></Icon>
export const AlertIcon = (p: P) => <Icon {...p}><path d="M8 2.5 14 13H2z" /><path d="M8 6.5v3M8 11.2v.1" /></Icon>
export const InfoIcon = (p: P) => <Icon {...p}><circle cx="8" cy="8" r="5.75" /><path d="M8 7.5v3.5M8 5.2v.1" /></Icon>
export const SignOutIcon = (p: P) => <Icon {...p}><path d="M9.5 3H4a1 1 0 0 0-1 1v8a1 1 0 0 0 1 1h5.5M7 8h6.5M11 5.5 13.5 8 11 10.5" /></Icon>

/**
 * The brand mark: a load curve that runs flat, then bends sharply upward at the breakpoint (the dot).
 * The same drawing is the favicon.
 */
export function BrandMark({ className = '' }: { className?: string }) {
  return (
    <svg viewBox="0 0 24 24" className={className} aria-hidden focusable={false}>
      <path d="M3 18.5 12.5 16 20.5 4" fill="none" stroke="currentColor" strokeWidth={2.6} strokeLinecap="round" strokeLinejoin="round" />
      <circle cx="12.5" cy="16" r="3" fill="var(--signal)" />
    </svg>
  )
}
