import { useState, type ButtonHTMLAttributes, type ReactNode } from 'react'
import { errorMessage } from './format'
import type { RunStatus, RunVerdict, TargetStatus } from '../api/types'

type Variant = 'primary' | 'secondary' | 'danger' | 'ghost'

const variants: Record<Variant, string> = {
  primary: 'bg-orange-600 text-white hover:bg-orange-700 disabled:bg-orange-300',
  secondary: 'border border-slate-300 bg-white text-slate-800 hover:bg-slate-50 disabled:text-slate-400',
  danger: 'border border-red-200 bg-white text-red-700 hover:bg-red-50 disabled:text-red-300',
  ghost: 'text-slate-600 hover:bg-slate-100 hover:text-slate-900',
}

export function Button({ variant = 'primary', className = '', ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { variant?: Variant }) {
  return (
    <button
      type="button"
      className={`inline-flex items-center justify-center gap-2 rounded-md px-3 py-1.5 text-sm font-medium transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-orange-600 disabled:cursor-not-allowed ${variants[variant]} ${className}`}
      {...props}
    />
  )
}

export const inputClass =
  'block w-full rounded-md border border-slate-300 bg-white px-2.5 py-1.5 text-sm text-slate-900 shadow-xs placeholder:text-slate-400 focus:border-orange-500 focus:outline-2 focus:outline-orange-500/30 aria-invalid:border-red-500'

export function Field({ label, error, hint, children, className = '' }: { label: string; error?: string; hint?: string; children: ReactNode; className?: string }) {
  return (
    <label className={`block text-sm ${className}`}>
      <span className="mb-1 block font-medium text-slate-700">{label}</span>
      {children}
      {error ? <span className="mt-1 block text-xs text-red-700">{error}</span> : hint ? <span className="mt-1 block text-xs text-slate-500">{hint}</span> : null}
    </label>
  )
}

export function Alert({ tone = 'error', children }: { tone?: 'error' | 'info' | 'success'; children: ReactNode }) {
  const tones = {
    error: 'border-red-200 bg-red-50 text-red-800',
    info: 'border-slate-200 bg-slate-50 text-slate-700',
    success: 'border-emerald-200 bg-emerald-50 text-emerald-800',
  }
  return (
    <div role={tone === 'error' ? 'alert' : 'status'} className={`rounded-md border px-3 py-2 text-sm ${tones[tone]}`}>
      {children}
    </div>
  )
}

export function QueryState({ isPending, error }: { isPending: boolean; error: unknown }) {
  if (isPending) return <p className="text-sm text-slate-500">Loading…</p>
  if (error) return <Alert>{errorMessage(error)}</Alert>
  return null
}

const statusStyles: Record<TargetStatus, string> = {
  Verified: 'bg-emerald-100 text-emerald-800',
  Unverified: 'bg-amber-100 text-amber-800',
  Expired: 'bg-red-100 text-red-800',
}

export function TargetStatusBadge({ status }: { status: TargetStatus }) {
  return <span className={`inline-block rounded-full px-2 py-0.5 text-xs font-medium ${statusStyles[status]}`}>{status}</span>
}

export function CopyButton({ text, label }: { text: string; label: string }) {
  const [copied, setCopied] = useState(false)
  return (
    <Button
      variant="secondary"
      aria-label={label}
      onClick={() => {
        void navigator.clipboard.writeText(text).then(() => {
          setCopied(true)
          setTimeout(() => setCopied(false), 1500)
        })
      }}
    >
      {copied ? 'Copied' : 'Copy'}
    </Button>
  )
}

export function Card({ children, className = '' }: { children: ReactNode; className?: string }) {
  return <section className={`rounded-lg border border-slate-200 bg-white p-5 shadow-xs ${className}`}>{children}</section>
}

const runStatusStyles: Record<RunStatus, string> = {
  Queued: 'bg-slate-100 text-slate-700',
  Assigned: 'bg-sky-100 text-sky-800',
  Running: 'bg-sky-100 text-sky-800',
  Completed: 'bg-slate-100 text-slate-800',
  Failed: 'bg-red-100 text-red-800',
  Cancelled: 'bg-amber-100 text-amber-800',
  TimedOut: 'bg-red-100 text-red-800',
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
    <span className={`inline-flex items-center gap-1.5 rounded-full px-2 py-0.5 text-xs font-medium ${runStatusStyles[status]}`}>
      {status === 'Running' ? <span aria-hidden className="h-1.5 w-1.5 animate-pulse rounded-full bg-sky-600" /> : null}
      {runStatusLabels[status]}
    </span>
  )
}

const verdictStyles: Record<RunVerdict, string> = {
  Passed: 'bg-emerald-100 text-emerald-800',
  Failed: 'bg-red-100 text-red-800',
  Inconclusive: 'bg-amber-100 text-amber-800',
}

export function VerdictBadge({ verdict }: { verdict: RunVerdict | null }) {
  if (verdict === null) return null
  return <span className={`inline-block rounded-full px-2 py-0.5 text-xs font-medium ${verdictStyles[verdict]}`}>{verdict}</span>
}
