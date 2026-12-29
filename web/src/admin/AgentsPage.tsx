import { useState } from 'react'
import type { Agent, AgentCredentials } from '../api/types'
import { errorMessage, formatCount, formatDateTime } from '../components/format'
import { PlusIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, Badge, Button, Card, CopyButton, EmptyState, Field, inputClass, QueryState } from '../components/ui'
import { useAgents, useRegisterAgent, useRotateAgent, useSetAgentEnabled } from './hooks'

/** FR-11, US-7: register an agent, see whether it is online, replace its secret, take it out of service. */
export function AgentsPage() {
  const agents = useAgents()
  const register = useRegisterAgent()
  const rotate = useRotateAgent()
  const setEnabled = useSetAgentEnabled()
  const [name, setName] = useState('')
  const [region, setRegion] = useState('')
  const [credentials, setCredentials] = useState<AgentCredentials | null>(null)
  const actionError = rotate.error ?? setEnabled.error
  const busy = rotate.isPending || setEnabled.isPending

  return (
    <div className="animate-fade space-y-4">
      <Card>
        <form
          className="flex flex-wrap items-end gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            register.mutate(
              { name: name.trim(), region: region.trim() || null },
              {
                onSuccess: (result) => {
                  setCredentials(result)
                  setName('')
                  setRegion('')
                },
              },
            )
          }}
        >
          <Field label="New agent" className="min-w-56 flex-1">
            <input className={inputClass} value={name} maxLength={100} placeholder="vm-bp-agent-02" onChange={(e) => setName(e.target.value)} />
          </Field>
          <Field label="Region (optional)" className="min-w-40 flex-1">
            <input className={inputClass} value={region} maxLength={50} placeholder="swedencentral" onChange={(e) => setRegion(e.target.value)} />
          </Field>
          <Button type="submit" disabled={name.trim() === '' || register.isPending}><PlusIcon />Register</Button>
        </form>
        {register.isError ? <div className="mt-3"><Alert>{errorMessage(register.error)}</Alert></div> : null}
      </Card>

      {credentials ? <CredentialsCard credentials={credentials} onDone={() => setCredentials(null)} /> : null}

      <QueryState isPending={agents.isPending} error={agents.error} />
      {actionError ? <Alert>{errorMessage(actionError)}</Alert> : null}
      {agents.data?.length === 0 ? <EmptyState>No agents yet. Runs stay queued until one is online.</EmptyState> : null}
      {agents.data && agents.data.length > 0 ? (
        <div className={table.wrap}>
          <table className="w-full text-sm">
            <caption className="sr-only">Load agents by name</caption>
            <thead className={table.head}>
              <tr>
                <th scope="col" className={`${table.th} text-left`}>Agent</th>
                <th scope="col" className={`${table.th} text-left`}>Status</th>
                <th scope="col" className={`${table.th} text-right`}>CPU</th>
                <th scope="col" className={`${table.th} text-right`}>Memory</th>
                <th scope="col" className={`${table.th} text-right`}>Sockets</th>
                <th scope="col" className={`${table.th} text-left`}>Last heartbeat</th>
                <th scope="col" className={table.th}><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {agents.data.map((a) => (
                <tr key={a.id} className={table.row}>
                  <th scope="row" className={`${table.td} text-left font-medium text-ink`}>
                    {a.name}
                    <span className="mt-0.5 block text-xs font-normal text-muted">{[a.region, shortVersion(a.version)].filter(Boolean).join(', ')}</span>
                  </th>
                  <td className={table.td}><AgentStatus agent={a} /></td>
                  {/* An offline agent's last numbers say nothing about now. */}
                  <td className={`${table.td} text-right whitespace-nowrap text-ink-soft tabular-nums`}>{a.online && a.cpuPercent !== null ? `${Math.round(a.cpuPercent)} %` : '—'}</td>
                  <td className={`${table.td} text-right whitespace-nowrap text-ink-soft tabular-nums`}>{a.online && a.memoryMb !== null ? `${formatCount(a.memoryMb)} MB` : '—'}</td>
                  <td className={`${table.td} text-right text-ink-soft tabular-nums`}>{a.online && a.openSockets !== null ? formatCount(a.openSockets) : '—'}</td>
                  <td className={`${table.td} text-xs whitespace-nowrap text-muted`}>{a.lastHeartbeatAt ? formatDateTime(a.lastHeartbeatAt) : 'Never'}</td>
                  <td className={table.td}>
                    <span className="flex justify-end gap-2">
                      <Button
                        variant="secondary"
                        aria-label={`Rotate secret of ${a.name}`}
                        disabled={busy}
                        onClick={() => {
                          if (window.confirm(`Replace the secret of "${a.name}"? The current one stops working at once, and the agent stays offline until it gets the new one.`)) {
                            rotate.mutate(a.id, { onSuccess: setCredentials })
                          }
                        }}
                      >
                        Rotate secret
                      </Button>
                      {a.isEnabled ? (
                        <Button
                          variant="danger"
                          aria-label={`Disable ${a.name}`}
                          disabled={busy}
                          onClick={() => {
                            if (window.confirm(`Disable "${a.name}"? It gets no more jobs, and a run it is executing now stops.`)) {
                              setEnabled.mutate({ id: a.id, enabled: false })
                            }
                          }}
                        >
                          Disable
                        </Button>
                      ) : (
                        <Button variant="secondary" aria-label={`Enable ${a.name}`} disabled={busy} onClick={() => setEnabled.mutate({ id: a.id, enabled: true })}>
                          Enable
                        </Button>
                      )}
                    </span>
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

/** "1.0.0+<40-character commit>" with the commit cut to 7, as git shows it. */
const shortVersion = (version: string | null) => version?.replace(/(\+[0-9a-f]{7})[0-9a-f]+$/, '$1')

function AgentStatus({ agent }: { agent: Agent }) {
  if (!agent.isEnabled) return <Badge tone="neutral">Disabled</Badge>
  if (!agent.online) return <Badge tone="fail">Offline</Badge>
  return agent.currentRunId === null ? <Badge tone="pass">Online</Badge> : <Badge tone="live" pulse>Running a test</Badge>
}

/** FR-11 AC1: the secret is on screen once, inside the file the VM needs (§14). */
function CredentialsCard({ credentials, onDone }: { credentials: AgentCredentials; onDone: () => void }) {
  return (
    <section className="animate-rise space-y-4 rounded-xl border border-pass/30 bg-surface p-5 ring-4 ring-pass-soft">
      <Alert tone="success">
        New secret for <strong>{credentials.agent.name}</strong>. Copy it now: it is shown only once. Save it on the agent's machine as{' '}
        <code className="font-mono text-xs">/etc/breakpoint-agent/agent.env</code>, then restart the agent.
      </Alert>
      <div className="flex items-start gap-2">
        <pre aria-label="Agent settings file" className="min-w-0 flex-1 overflow-x-auto rounded-lg border border-rule-soft bg-sunken px-3 py-2.5 font-mono text-xs leading-relaxed text-ink">{credentials.envFile}</pre>
        <CopyButton text={credentials.envFile} label="Copy agent settings file" />
      </div>
      <Button variant="secondary" onClick={onDone}>Done</Button>
    </section>
  )
}
