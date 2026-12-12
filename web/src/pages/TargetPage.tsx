import { Link, useNavigate, useParams } from 'react-router'
import { useDeleteTarget, useTarget, useVerifyTarget } from '../api/hooks'
import { errorMessage, formatDateTime } from '../components/format'
import { Alert, Button, Card, CopyButton, QueryState, TargetStatusBadge } from '../components/ui'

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
