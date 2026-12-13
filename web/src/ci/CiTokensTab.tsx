import { useState } from 'react'
import { useCiTokens, useCreateCiToken, useRevokeCiToken } from '../api/hooks'
import type { CiTokenCreated } from '../api/types'
import { errorMessage, formatDateTime } from '../components/format'
import { Alert, Button, Card, CopyButton, inputClass, QueryState } from '../components/ui'
import { gateCommand } from './gateCommand'

/** FR-10 AC1: create (shown once), list and revoke the tokens a pipeline uses to run the performance gate. */
export function CiTokensTab({ projectId }: { projectId: string }) {
  const tokens = useCiTokens(projectId)
  const create = useCreateCiToken(projectId)
  const revoke = useRevokeCiToken(projectId)
  const [name, setName] = useState('')
  const [created, setCreated] = useState<CiTokenCreated | null>(null)

  return (
    <div className="space-y-4">
      <Card>
        <form
          className="flex items-end gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            create.mutate(name.trim(), {
              onSuccess: (result) => {
                setCreated(result)
                setName('')
              },
            })
          }}
        >
          <label className="flex-1 text-sm">
            <span className="mb-1 block font-medium text-slate-700">New CI token</span>
            <input className={inputClass} value={name} maxLength={100} placeholder="Azure DevOps main pipeline" onChange={(e) => setName(e.target.value)} />
            <span className="mt-1 block text-xs text-slate-500">A token can start and read runs of this project only.</span>
          </label>
          <Button type="submit" disabled={name.trim() === '' || create.isPending}>Create</Button>
        </form>
        {create.isError ? <div className="mt-3"><Alert>{errorMessage(create.error)}</Alert></div> : null}
      </Card>

      {created ? (
        <Card className="border-emerald-200">
          <div className="space-y-3">
            <Alert tone="success">
              Token <strong>{created.ciToken.name}</strong> created. Copy it now: it is shown only once. Store it as a secret pipeline variable.
            </Alert>
            <div className="flex items-start gap-2">
              <code aria-label="New CI token" className="flex-1 rounded-md bg-slate-100 px-3 py-2 font-mono text-xs break-all">{created.token}</code>
              <CopyButton text={created.token} label="Copy CI token" />
            </div>
            <div>
              <p className="mb-1 text-xs font-medium text-slate-600">Run the gate in a pipeline step</p>
              <pre className="overflow-x-auto rounded-md bg-slate-900 px-3 py-2 font-mono text-xs text-slate-100">{gateCommand(window.location.origin)}</pre>
            </div>
            <Button variant="secondary" onClick={() => setCreated(null)}>Done</Button>
          </div>
        </Card>
      ) : null}

      <QueryState isPending={tokens.isPending} error={tokens.error} />
      {revoke.isError ? <Alert>{errorMessage(revoke.error)}</Alert> : null}
      {tokens.data?.length === 0 ? <p className="text-sm text-slate-600">No CI tokens yet.</p> : null}
      {tokens.data && tokens.data.length > 0 ? (
        <div className="overflow-x-auto rounded-lg border border-slate-200 bg-white">
          <table className="w-full text-sm">
            <caption className="sr-only">CI tokens of this project, newest first</caption>
            <thead className="text-xs text-slate-500">
              <tr className="border-b border-slate-200">
                <th scope="col" className="px-5 py-2 text-left font-medium">Name</th>
                <th scope="col" className="px-3 py-2 text-left font-medium">Token</th>
                <th scope="col" className="px-3 py-2 text-left font-medium">Created</th>
                <th scope="col" className="px-3 py-2 text-left font-medium">Last used</th>
                <th scope="col" className="px-5 py-2 text-right font-medium"><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {tokens.data.map((t) => (
                <tr key={t.id} className="border-b border-slate-100 last:border-0">
                  <th scope="row" className={`px-5 py-2 text-left font-medium ${t.revokedAt ? 'text-slate-400' : 'text-slate-900'}`}>{t.name}</th>
                  <td className="px-3 py-2 font-mono text-xs text-slate-600">bp_{t.prefix}_…</td>
                  <td className="px-3 py-2 text-xs text-slate-500">{formatDateTime(t.createdAt)}</td>
                  <td className="px-3 py-2 text-xs text-slate-500">{t.lastUsedAt ? formatDateTime(t.lastUsedAt) : 'Never'}</td>
                  <td className="px-5 py-2 text-right">
                    {t.revokedAt ? (
                      <span className="text-xs text-slate-500">Revoked {formatDateTime(t.revokedAt)}</span>
                    ) : (
                      <Button
                        variant="danger"
                        aria-label={`Revoke ${t.name}`}
                        disabled={revoke.isPending}
                        onClick={() => {
                          if (window.confirm(`Revoke CI token "${t.name}"? Pipelines using it stop working at once.`)) {
                            revoke.mutate(t.id)
                          }
                        }}
                      >
                        Revoke
                      </Button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
    </div>
  )
}
