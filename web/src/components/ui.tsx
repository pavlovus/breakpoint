import { useState, type ButtonHTMLAttributes, type ReactNode } from 'react'
import { Link } from 'react-router'
import { errorMessage } from './format'
import { AlertIcon, ArrowLeftIcon, CheckIcon, ChevronRightIcon, CopyIcon, CrossIcon, DashIcon, InfoIcon } from './icons'
import type { RunStatus, RunVerdict, TargetStatus } from '../api/types'

/**
 * primary = the usual "do it" (ink); signal = the one action that sends load (Start run), so orange keeps meaning
 * "this is about the breakpoint" (ADR-044).
 */
type Variant = 'primary' | 'signal' | 'secondary' | 'danger' | 'destructive' | 'ghost'

const variants: Record<Variant, string> = {
  primary: 'bg-ink text-surface shadow-sm hover:bg-ink-soft disabled:bg-ink/35',
  signal: 'bg-signal text-white shadow-sm shadow-signal/25 hover:bg-signal-strong disabled:bg-signal/40 disabled:shadow-none',
  secondary: 'border border-rule bg-surface text-ink shadow-xs hover:border-faint/70 hover:bg-sunken disabled:text-faint',
  danger: 'border border-fail/25 bg-surface text-fail hover:border-fail/45 hover:bg-fail-soft disabled:text-fail/45',
  // The confirmed form of a danger action: solid, so the second click is a deliberate one.
  destructive: 'bg-fail text-white shadow-sm hover:bg-fail/85 disabled:bg-fail/45',
  ghost: 'text-muted hover:bg-ink/[0.06] hover:text-ink disabled:text-faint',
}

export function Button({ variant = 'primary', className = '', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant }) {
  return (
    <button
      type="button"
      className={`inline-flex h-9 shrink-0 cursor-pointer items-center justify-center gap-1.5 rounded-lg px-3.5 text-sm font-medium whitespace-nowrap transition-[background-color,border-color,color,box-shadow,transform] duration-150 ease-out select-none active:scale-[0.97] disabled:cursor-not-allowed disabled:active:scale-100 [&_svg]:shrink-0 ${variants[variant]} ${className}`}
      {...props}
    />
  )
}

// A select gets its own chevron: the native one ignores the theme. The grey works on both backgrounds.
const selectChevron =
  "[&:is(select)]:appearance-none [&:is(select)]:bg-[url(\"data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16' fill='none' stroke='%238a93a3' stroke-width='1.6' stroke-linecap='round' stroke-linejoin='round'%3E%3Cpath d='M4.5 6.5 8 10l3.5-3.5'/%3E%3C/svg%3E\")] [&:is(select)]:bg-[length:16px] [&:is(select)]:bg-[right_0.6rem_center] [&:is(select)]:bg-no-repeat [&:is(select)]:pr-9"

export const inputClass =
  `block w-full rounded-lg border border-rule bg-surface px-3 py-[0.45rem] text-sm text-ink shadow-xs outline-none transition-[border-color,box-shadow] duration-150 placeholder:text-faint hover:border-faint/70 focus:border-signal focus:ring-4 focus:ring-signal/15 aria-invalid:border-fail aria-invalid:ring-fail/15 ${selectChevron}`

export function Field({ label, error, hint, children, className = '' }: { label: string; error?: string; hint?: string; children: ReactNode; className?: string }) {
  return (
    <label className={`block text-sm ${className}`}>
      <span className="mb-1.5 block text-[13px] font-medium text-ink-soft">{label}</span>
      {children}
      {error ? <FieldMessage>{error}</FieldMessage> : hint ? <span className="mt-1.5 block text-xs text-muted">{hint}</span> : null}
    </label>
  )
}

/** A validation message under its input; it appears with a short rise, so the eye finds what changed. */
export function FieldMessage({ children }: { children: ReactNode }) {
  return <span className="mt-1.5 block animate-rise text-xs font-medium text-fail">{children}</span>
}

const alertTones = {
  error: { box: 'border-fail/20 bg-fail-soft text-fail', icon: <AlertIcon className="mt-px" /> },
  info: { box: 'border-rule bg-sunken text-ink-soft', icon: <InfoIcon className="mt-px text-muted" /> },
  success: { box: 'border-pass/20 bg-pass-soft text-pass', icon: <CheckIcon className="mt-px" /> },
} as const

export function Alert({ tone = 'error', children }: { tone?: 'error' | 'info' | 'success'; children: ReactNode }) {
  const t = alertTones[tone]
  return (
    <div role={tone === 'error' ? 'alert' : 'status'} className={`flex animate-rise items-start gap-2.5 rounded-lg border px-3.5 py-2.5 text-sm ${t.box}`}>
      {t.icon}
      <div className="min-w-0 flex-1">{children}</div>
    </div>
  )
}

/** Placeholder blocks shaped like the content that is coming, so the page doesn't jump when it arrives. */
export function Skeleton({ className = '' }: { className?: string }) {
  return <span aria-hidden className={`block animate-shimmer rounded-md bg-rule/70 ${className}`} />
}

export function QueryState({ isPending, error }: { isPending: boolean; error: unknown }) {
  if (isPending) {
    return (
      <div className="space-y-3" role="status">
        <span className="sr-only">Loading…</span>
        <Skeleton className="h-7 w-64" />
        <Skeleton className="h-4 w-96 max-w-full" />
        <Skeleton className="mt-6 h-32 w-full" />
      </div>
    )
  }
  if (error) return <Alert>{errorMessage(error)}</Alert>
  return null
}

/** "← Projects": the way back up, with the arrow nudging toward where it goes. */
export function BackLink({ to, children }: { to: string; children: ReactNode }) {
  return (
    <Link to={to} viewTransition className="group -ml-1 inline-flex items-center gap-1.5 rounded-md px-1 py-0.5 text-sm text-muted transition-colors hover:text-ink">
      <ArrowLeftIcon className="transition-transform duration-200 ease-out group-hover:-translate-x-0.5" />
      {children}
    </Link>
  )
}

export const textLinkClass =
  'inline-flex items-center gap-1 font-medium text-ink underline decoration-rule decoration-2 underline-offset-4 transition-colors hover:decoration-signal'

type Tone = 'neutral' | 'pass' | 'fail' | 'warn' | 'live' | 'accent'

const toneStyles: Record<Tone, string> = {
  neutral: 'bg-ink/[0.06] text-ink-soft',
  pass: 'bg-pass-soft text-pass',
  fail: 'bg-fail-soft text-fail',
  warn: 'bg-warn-soft text-warn',
  live: 'bg-live-soft text-live',
  accent: 'bg-signal-soft text-signal-strong',
}

/** A small status pill. The dot repeats the tone for readers who scan by colour; the text carries the meaning. */
export function Badge({ tone, children, dot = true, pulse = false }: { tone: Tone; children: ReactNode; dot?: boolean; pulse?: boolean }) {
  return (
    <span className={`inline-flex h-6 items-center gap-1.5 rounded-full px-2.5 text-xs font-medium whitespace-nowrap ${toneStyles[tone]}`}>
      {dot ? <span aria-hidden className={`h-1.5 w-1.5 rounded-full bg-current ${pulse ? 'animate-live' : ''}`} /> : null}
      {children}
    </span>
  )
}

const targetTones: Record<TargetStatus, Tone> = { Verified: 'pass', Unverified: 'warn', Expired: 'fail' }

export function TargetStatusBadge({ status }: { status: TargetStatus }) {
  return <Badge tone={targetTones[status]}>{status}</Badge>
}

export function CopyButton({ text, label }: { text: string; label: string }) {
  const [copied, setCopied] = useState(false)
  return (
    <Button
      variant="secondary"
      aria-label={label}
      className="min-w-[5.5rem]"
      onClick={() => {
        void navigator.clipboard.writeText(text).then(() => {
          setCopied(true)
          setTimeout(() => setCopied(false), 1500)
        })
      }}
    >
      {copied ? <CheckIcon key="done" className="animate-rise text-pass" /> : <CopyIcon key="copy" />}
      {copied ? 'Copied' : 'Copy'}
    </Button>
  )
}

export function Card({ children, className = '' }: { children: ReactNode; className?: string }) {
  return <section className={`rounded-xl border border-rule bg-surface p-5 ${className}`}>{children}</section>
}

const runStatusTones: Record<RunStatus, Tone> = {
  Queued: 'neutral',
  Assigned: 'live',
  Running: 'live',
  Completed: 'neutral',
  Failed: 'fail',
  Cancelled: 'warn',
  TimedOut: 'fail',
}

const runStatusLabels: Record<RunStatus, string> = {
  Queued: 'Queued',
  Assigned: 'Starting',
  Running: 'Running',
  Completed: 'Completed',
  Failed: 'Failed',
  Cancelled: 'Cancelled',
  TimedOut: 'Timed out',
}

export function RunStatusBadge({ status }: { status: RunStatus }) {
  return (
    <Badge tone={runStatusTones[status]} pulse={status === 'Running'}>
      {runStatusLabels[status]}
    </Badge>
  )
}

const verdictTones: Record<RunVerdict, Tone> = { Passed: 'pass', Failed: 'fail', Inconclusive: 'warn' }
const verdictIcons: Record<RunVerdict, ReactNode> = {
  Passed: <CheckIcon width={12} height={12} strokeWidth={2.2} />,
  Failed: <CrossIcon width={12} height={12} strokeWidth={2.2} />,
  Inconclusive: <DashIcon width={12} height={12} strokeWidth={2.2} />,
}

export function VerdictBadge({ verdict }: { verdict: RunVerdict | null }) {
  if (verdict === null) return null
  return (
    <span className={`inline-flex h-6 items-center gap-1 rounded-full px-2.5 text-xs font-semibold whitespace-nowrap ${toneStyles[verdictTones[verdict]]}`}>
      {verdictIcons[verdict]}
      {verdict}
    </span>
  )
}

/** One fact in a page header's meta row: a quiet label above its value. Replaces "A · B · C" strings. */
export function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-xs text-muted">{label}</dt>
      <dd className="mt-0.5 text-sm font-medium text-ink tabular-nums">{children}</dd>
    </div>
  )
}

/** Empty lists say what to do next, in one line, inside the space the list will take. */
export function EmptyState({ children }: { children: ReactNode }) {
  return <p className="rounded-xl border border-dashed border-rule px-5 py-8 text-center text-sm text-muted">{children}</p>
}

/** The page's one big heading: wide Archivo, so it reads as a title even next to wide numbers. */
export const pageTitleClass = 'text-[1.75rem] leading-tight font-semibold tracking-tight text-ink font-stretch-semi-expanded'

/** A list of links (projects, targets, scenarios): one bordered block, rows that light up and point onward. */
export function LinkList({ children }: { children: ReactNode }) {
  return <ul className="overflow-hidden rounded-xl border border-rule bg-surface">{children}</ul>
}

export function LinkRow({ to, children }: { to: string; children: ReactNode }) {
  return (
    <li className="border-b border-rule-soft last:border-0">
      <Link
        to={to}
        viewTransition
        className="group flex items-center gap-4 px-5 py-3.5 transition-colors duration-150 hover:bg-sunken/70 focus-visible:-outline-offset-2"
      >
        <span className="flex min-w-0 flex-1 items-center justify-between gap-4">{children}</span>
        <ChevronRightIcon className="shrink-0 text-faint transition-transform duration-200 ease-out group-hover:translate-x-0.5 group-hover:text-ink" />
      </Link>
    </li>
  )
}
