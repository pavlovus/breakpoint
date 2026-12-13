import { useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { useDeleteTarget, useSetAppInsights, useTarget, useVerifyTarget } from '../api/hooks'
import { ApiError } from '../api/client'
import type { Target } from '../api/types'
import { errorMessage, formatDateTime } from '../components/format'
import { Alert, Button, Card, CopyButton, inputClass, QueryState, TargetStatusBadge } from '../components/ui'

/** FR-03 AC7: exact instructions, a "Verify now" button and a readable reason when it fails. */
export function TargetPage() {
  const { id = '' } = useParams()
  const target = useTarget(id)
  const verify = useVerifyTarget(id)
  const remove = useDeleteTarget(target.data)
  const navigate = useNavigate()
  const t = target.data

  return (
    <div className="space-y-6">
      <QueryState isPending={target.isPending} error={target.error} />
      {t ? (
        <>
          <div>
            <Link to={`/projects/${t.projectId}`} className="text-sm text-slate-500 hover:text-slate-800">← Project</Link>
            <div className="mt-1 flex items-center gap-3">
              <h1 className="font-mono text-xl font-semibold">{t.origin}</h1>
              <TargetStatusBadge status={t.status} />
            </div>
            <p className="mt-1 text-sm text-slate-600">
              {t.status === 'Verified'
                ? `Verified ${formatDateTime(t.verifiedAt)}, valid until ${formatDateTime(t.verificationExpiresAt)}. Breakpoint re-checks the file before every run.`
                : t.status === 'Expired'
                  ? 'The verification has expired. Verify again to run tests.'
                  : 'Prove you control this origin before Breakpoint sends it any traffic.'}
            </p>
          </div>

          <Card className="space-y-4">
            <h2 className="font-semibold">Ownership verification</h2>
            <ol className="list-decimal space-y-3 pl-5 text-sm text-slate-700">
              <li>
                Publish a plain-text file at
                <div className="mt-1 flex items-center gap-2">
                  <code className="flex-1 overflow-x-auto rounded bg-slate-100 px-2 py-1 font-mono text-xs">{t.verification.fileUrl}</code>
                  <CopyButton text={t.verification.fileUrl} label="Copy file URL" />
                </div>
              </li>
              <li>
                with this content:
                <div className="mt-1 flex items-center gap-2">
                  <code className="flex-1 overflow-x-auto rounded bg-slate-100 px-2 py-1 font-mono text-xs">{t.verification.fileContent}</code>
                  <CopyButton text={t.verification.fileContent} label="Copy token" />
                </div>
              </li>
              <li>Serve it directly (no redirects), at most 1 KB. Then verify.</li>
            </ol>
            <div className="flex items-center gap-3">
              <Button disabled={verify.isPending} onClick={() => verify.mutate()}>
                {verify.isPending ? 'Verifying…' : 'Verify now'}
              </Button>
              {t.lastVerificationAttemptAt ? <span className="text-xs text-slate-500">Last attempt {formatDateTime(t.lastVerificationAttemptAt)}</span> : null}
            </div>
            {verify.isError ? <Alert>{errorMessage(verify.error)}</Alert> : null}
            {t.lastVerificationError ? <Alert>Verification failed: {t.lastVerificationError}</Alert> : null}
            {verify.isSuccess && t.status === 'Verified' ? <Alert tone="success">Verified. You can now run scenarios against this target.</Alert> : null}
          </Card>

          <AppInsightsCard key={t.appInsightsResourceId ?? ''} target={t} />

          <div>
            <Button
              variant="danger"
              disabled={remove.isPending}
              onClick={() => {
                if (window.confirm(`Delete target ${t.origin}?`)) {
                  remove.mutate(undefined, { onSuccess: () => navigate(`/projects/${t.projectId}`) })
                }
              }}
            >
              Delete target
            </Button>
            {remove.isError ? <div className="mt-3"><Alert>{errorMessage(remove.error)}</Alert></div> : null}
          </div>
        </>
      ) : null}
    </div>
  )
}

/** F-14: the target's own App Insights, so a run report can open its server-side telemetry for the run's window. */
function AppInsightsCard({ target }: { target: Target }) {
  const save = useSetAppInsights(target.id)
  const [value, setValue] = useState(target.appInsightsResourceId ?? '')
  const changed = value.trim() !== (target.appInsightsResourceId ?? '')
  // The field message says which shape is expected; the generic validation title would not.
  const fieldError = save.error instanceof ApiError ? Object.values(save.error.problem.errors ?? {})[0]?.[0] : undefined

  return (
    <Card className="space-y-3">
      <h2 className="font-semibold">Target telemetry <span className="font-normal text-slate-500">(optional)</span></h2>
      <form
        className="flex items-end gap-3"
        onSubmit={(e) => {
          e.preventDefault()
          save.mutate(value.trim() || null)
        }}
      >
        <label className="flex-1 text-sm">
          <span className="mb-1 block font-medium text-slate-700">App Insights resource ID</span>
          <input
            className={`${inputClass} font-mono text-xs`}
            value={value}
            maxLength={500}
            placeholder="/subscriptions/…/resourceGroups/…/providers/microsoft.insights/components/…"
            onChange={(e) => setValue(e.target.value)}
          />
          <span className="mt-1 block text-xs text-slate-500">
            From the component&apos;s Properties in the Azure portal. Run reports then link to its logs for the run&apos;s time window; the portal uses your own access.
          </span>
        </label>
        <Button type="submit" disabled={!changed || save.isPending}>Save</Button>
        {target.appInsightsResourceId ? (
          <Button type="button" variant="secondary" disabled={save.isPending} onClick={() => save.mutate(null)}>Remove</Button>
        ) : null}
      </form>
      {save.isError ? <Alert>{fieldError ?? errorMessage(save.error)}</Alert> : null}
    </Card>
  )
}
