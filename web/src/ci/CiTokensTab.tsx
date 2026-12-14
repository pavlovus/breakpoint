import { useState } from 'react'
import { useCiTokens, useCreateCiToken, useRevokeCiToken } from '../api/hooks'
import type { CiTokenCreated } from '../api/types'
import { errorMessage, formatDateTime } from '../components/format'
import { PlusIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, Button, Card, CopyButton, EmptyState, inputClass, QueryState } from '../components/ui'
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
          className="flex flex-wrap items-start gap-3"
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
          <label className="min-w-64 flex-1 text-sm">
            <span className="mb-1.5 block font-medium text-ink-soft">New CI token</span>
            <input className={inputClass} value={name} maxLength={100} placeholder="Azure DevOps main pipeline" onChange={(e) => setName(e.target.value)} />
            <span className="mt-1.5 block text-xs text-muted">A token can start and read runs of this project only.</span>
          </label>
          <div className="sm:pt-[1.625rem]">
            <Button type="submit" disabled={name.trim() === '' || create.isPending}><PlusIcon />Create</Button>
          </div>
        </form>
        {create.isError ? <div className="mt-3"><Alert>{errorMessage(create.error)}</Alert></div> : null}
      </Card>

      {created ? (
        // The secret is on screen once: the card stands apart, and the copy button sits right beside it.
        <section className="animate-rise space-y-4 rounded-xl border border-pass/30 bg-surface p-5 ring-4 ring-pass-soft">
          <Alert tone="success">
            Token <strong>{created.ciToken.name}</strong> created. Copy it now: it is shown only once. Store it as a secret pipeline variable.
          </Alert>
          <div className="flex items-start gap-2">
            <code aria-label="New CI token" className="min-w-0 flex-1 rounded-lg border border-rule-soft bg-sunken px-3 py-2.5 font-mono text-xs break-all text-ink">{created.token}</code>
            <CopyButton text={created.token} label="Copy CI token" />
          </div>
          <div>
            <p className="mb-1.5 text-xs font-medium text-ink-soft">Run the gate in a pipeline step</p>
            <pre className="overflow-x-auto rounded-lg bg-[#131b2c] px-4 py-3 font-mono text-xs leading-relaxed text-[#e8ecf3]">{gateCommand(window.location.origin)}</pre>
          </div>
          <Button variant="secondary" onClick={() => setCreated(null)}>Done</Button>
        </section>
      ) : null}

      <QueryState isPending={tokens.isPending} error={tokens.error} />
      {revoke.isError ? <Alert>{errorMessage(revoke.error)}</Alert> : null}
      {tokens.data?.length === 0 ? <EmptyState>No CI tokens yet.</EmptyState> : null}
      {tokens.data && tokens.data.length > 0 ? (
        <div className={table.wrap}>
          <table className="w-full text-sm">
            <caption className="sr-only">CI tokens of this project, newest first</caption>
            <thead className={table.head}>
              <tr>
                <th scope="col" className={`${table.th} text-left`}>Name</th>
                <th scope="col" className={`${table.th} text-left`}>Token</th>
                <th scope="col" className={`${table.th} text-left`}>Created</th>
                <th scope="col" className={`${table.th} text-left`}>Last used</th>
                <th scope="col" className={`${table.th} text-right`}><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {tokens.data.map((t) => (
                <tr key={t.id} className={table.row}>
                  <th scope="row" className={`${table.td} text-left font-medium ${t.revokedAt ? 'text-faint line-through decoration-faint/60' : 'text-ink'}`}>{t.name}</th>
                  <td className={`${table.td} font-mono text-xs whitespace-nowrap ${t.revokedAt ? 'text-faint' : 'text-ink-soft'}`}>bp_{t.prefix}_…</td>
                  <td className={`${table.td} text-xs whitespace-nowrap text-muted`}>{formatDateTime(t.createdAt)}</td>
                  <td className={`${table.td} text-xs whitespace-nowrap text-muted`}>{t.lastUsedAt ? formatDateTime(t.lastUsedAt) : 'Never'}</td>
                  <td className={`${table.td} text-right`}>
                    {t.revokedAt ? (
                      <span className="text-xs whitespace-nowrap text-muted">Revoked {formatDateTime(t.revokedAt)}</span>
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
