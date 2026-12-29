import { useState, type ReactNode } from 'react'
import { useNavigate, useParams } from 'react-router'
import { useDeleteTarget, useSetAppInsights, useTarget, useVerifyTarget } from '../api/hooks'
import { ApiError } from '../api/client'
import type { Target, VerificationMethod } from '../api/types'
import { errorMessage, formatDateTime } from '../components/format'
import { CheckIcon, TrashIcon } from '../components/icons'
import { Alert, BackLink, Button, Card, CopyButton, inputClass, QueryState, TargetStatusBadge } from '../components/ui'

/** FR-03 AC7: exact instructions, a "Verify now" button and a readable reason when it fails. */
export function TargetPage() {
  const { id = '' } = useParams()
  const target = useTarget(id)
  const verify = useVerifyTarget(id)
  const remove = useDeleteTarget(target.data)
  const navigate = useNavigate()
  const t = target.data
  const [chosen, setChosen] = useState<VerificationMethod>()
  const method = chosen ?? t?.verification.method ?? 'HttpFile'

  return (
    <div className="space-y-6">
      <QueryState isPending={target.isPending} error={target.error} />
      {t ? (
        <>
          <header className="animate-rise">
            <BackLink to={`/projects/${t.projectId}`}>Project</BackLink>
            <div className="mt-3 flex flex-wrap items-center gap-3">
              <h1 className="min-w-0 font-mono text-xl font-semibold tracking-tight break-all text-ink sm:text-2xl">{t.origin}</h1>
              <TargetStatusBadge status={t.status} />
            </div>
            <p className="mt-2 max-w-2xl text-sm text-muted">
              {t.status === 'Verified'
                ? `Verified ${formatDateTime(t.verifiedAt)}, valid until ${formatDateTime(t.verificationExpiresAt)}. Breakpoint re-checks the ${t.verification.method === 'DnsTxt' ? 'DNS record' : 'file'} before every run.`
                : t.status === 'Expired'
                  ? 'The verification has expired. Verify again to run tests.'
                  : 'Prove you control this origin before Breakpoint sends it any traffic.'}
            </p>
          </header>

          <Card className="space-y-5">
            <h2 className="text-[15px] font-semibold text-ink">Ownership verification</h2>
            {t.verification.dnsName ? (
              <fieldset className="flex flex-wrap gap-x-6 gap-y-2 text-sm text-ink-soft">
                <legend className="sr-only">Verification method</legend>
                <MethodOption value="HttpFile" method={method} onChoose={setChosen}>File on the site</MethodOption>
                <MethodOption value="DnsTxt" method={method} onChoose={setChosen}>DNS TXT record</MethodOption>
              </fieldset>
            ) : null}
            {/* Three steps in order: a numbered rail that joins them. */}
            <ol className="space-y-0 text-sm text-ink-soft">
              <VerifyStep n={1}>
                {method === 'DnsTxt' ? 'Add a TXT record named' : 'Publish a plain-text file at'}
                {method === 'DnsTxt'
                  ? <CodeLine text={t.verification.dnsName ?? ''} label="Copy record name" />
                  : <CodeLine text={t.verification.fileUrl} label="Copy file URL" />}
              </VerifyStep>
              <VerifyStep n={2}>
                with this content:
                <CodeLine text={t.verification.fileContent} label="Copy token" />
              </VerifyStep>
              <VerifyStep n={3} last>
                {method === 'DnsTxt'
                  ? 'Keep the site reachable over HTTPS with a valid certificate: the record alone does not show who runs the server. A new record can take some minutes to become visible. Then verify.'
                  : 'Serve it directly (no redirects), at most 1 KB. Then verify.'}
              </VerifyStep>
            </ol>
            <div className="flex flex-wrap items-center gap-3 border-t border-rule-soft pt-4">
              <Button disabled={verify.isPending} onClick={() => verify.mutate(method)}>
                {verify.isPending ? <Spinner /> : <CheckIcon />}
                {verify.isPending ? 'Verifying…' : 'Verify now'}
              </Button>
              {t.lastVerificationAttemptAt ? <span className="text-xs text-muted">Last attempt {formatDateTime(t.lastVerificationAttemptAt)}</span> : null}
            </div>
            {verify.isError ? <Alert>{errorMessage(verify.error)}</Alert> : null}
            {t.lastVerificationError ? <Alert>Verification failed: {t.lastVerificationError}</Alert> : null}
            {verify.isSuccess && t.status === 'Verified' ? <Alert tone="success">Verified. You can now run scenarios against this target.</Alert> : null}
          </Card>

          <AppInsightsCard key={t.appInsightsResourceId ?? ''} target={t} />

          <div className="flex flex-wrap items-center justify-between gap-3 border-t border-rule pt-6">
            <p className="text-sm text-muted">A target that scenarios still use cannot be deleted.</p>
            <Button
              variant="danger"
              disabled={remove.isPending}
              onClick={() => {
                if (window.confirm(`Delete target ${t.origin}?`)) {
                  remove.mutate(undefined, { onSuccess: () => navigate(`/projects/${t.projectId}`) })
                }
              }}
            >
              <TrashIcon />
              Delete target
            </Button>
            {remove.isError ? <div className="basis-full"><Alert>{errorMessage(remove.error)}</Alert></div> : null}
          </div>
        </>
      ) : null}
    </div>
  )
}

function MethodOption({ value, method, onChoose, children }: {
  value: VerificationMethod
  method: VerificationMethod
  onChoose: (method: VerificationMethod) => void
  children: ReactNode
}) {
  return (
    <label className="flex cursor-pointer items-center gap-2">
      <input type="radio" name="verification-method" className="accent-ink" checked={method === value} onChange={() => onChoose(value)} />
      {children}
    </label>
  )
}

function VerifyStep({ n, last = false, children }: { n: number; last?: boolean; children: ReactNode }) {
  return (
    <li className="relative flex gap-4 pb-5 last:pb-0">
      {last ? null : <span aria-hidden className="absolute top-8 bottom-1 left-[13px] w-px bg-rule" />}
      <span aria-hidden className="grid h-7 w-7 shrink-0 place-items-center rounded-full border border-rule bg-surface text-xs font-semibold text-ink-soft tabular-nums">{n}</span>
      <div className="min-w-0 flex-1 pt-1">{children}</div>
    </li>
  )
}

/** A value to paste somewhere else: monospace, scrolls rather than wraps, with its copy button. */
function CodeLine({ text, label }: { text: string; label: string }) {
  return (
    <div className="mt-2 flex items-center gap-2">
      <code className="min-w-0 flex-1 overflow-x-auto rounded-lg border border-rule-soft bg-sunken px-3 py-2 font-mono text-xs whitespace-nowrap text-ink">{text}</code>
      <CopyButton text={text} label={label} />
    </div>
  )
}

function Spinner() {
  return <span aria-hidden className="h-3.5 w-3.5 animate-spin rounded-full border-2 border-current border-r-transparent" />
}

/** F-14: the target's own App Insights, so a run report can open its server-side telemetry for the run's window. */
function AppInsightsCard({ target }: { target: Target }) {
  const save = useSetAppInsights(target.id)
  const [value, setValue] = useState(target.appInsightsResourceId ?? '')
  const changed = value.trim() !== (target.appInsightsResourceId ?? '')
  // The field message says which shape is expected; the generic validation title would not.
  const fieldError = save.error instanceof ApiError ? Object.values(save.error.problem.errors ?? {})[0]?.[0] : undefined

  return (
    <Card className="space-y-4">
      <h2 className="text-[15px] font-semibold text-ink">Target telemetry <span className="font-normal text-muted">(optional)</span></h2>
      <form
        className="flex flex-wrap items-start gap-3"
        onSubmit={(e) => {
          e.preventDefault()
          save.mutate(value.trim() || null)
        }}
      >
        <label className="min-w-64 flex-1 text-sm">
          <span className="mb-1.5 block font-medium text-ink-soft">App Insights resource ID</span>
          <input
            className={`${inputClass} font-mono text-xs`}
            value={value}
            maxLength={500}
            placeholder="/subscriptions/…/resourceGroups/…/providers/microsoft.insights/components/…"
            onChange={(e) => setValue(e.target.value)}
          />
          <span className="mt-1.5 block text-xs text-muted">
            From the component&apos;s Properties in the Azure portal. Run reports then link to its logs for the run&apos;s time window; the portal uses your own access.
          </span>
        </label>
        <div className="flex gap-2 sm:pt-[1.625rem]">
          <Button type="submit" disabled={!changed || save.isPending}>Save</Button>
          {target.appInsightsResourceId ? (
            <Button type="button" variant="secondary" disabled={save.isPending} onClick={() => save.mutate(null)}>Remove</Button>
          ) : null}
        </div>
      </form>
      {save.isError ? <Alert>{fieldError ?? errorMessage(save.error)}</Alert> : null}
    </Card>
  )
}
