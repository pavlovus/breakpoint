import { useState } from 'react'
import { formatDateTime } from '../components/format'
import { table } from '../components/table'
import { Button, EmptyState, QueryState } from '../components/ui'
import { detailPairs } from './audit'
import { useAudit, useUsers } from './hooks'

/** §17: who did what on the platform, newest first. Append-only, so there is nothing to edit here. */
export function AuditPage() {
  const [page, setPage] = useState(1)
  const audit = useAudit(page)
  const users = useUsers()
  const data = audit.data
  const pages = data ? Math.max(1, Math.ceil(data.total / data.pageSize)) : 1
  // The log holds ids only. If the users can't be read, the id is still worth showing.
  const who = (userId: string | null) => (userId === null ? 'Platform' : (users.data?.find((u) => u.id === userId)?.email ?? userId))

  return (
    <div className="animate-fade space-y-4">
      <QueryState isPending={audit.isPending} error={audit.error} />
      {data?.total === 0 ? <EmptyState>Nothing has been recorded yet.</EmptyState> : null}
      {data && data.items.length > 0 ? (
        <div className={table.wrap}>
          <table className="w-full text-sm">
            <caption className="sr-only">Audit log, newest first</caption>
            <thead className={table.head}>
              <tr>
                <th scope="col" className={`${table.th} text-left`}>When</th>
                <th scope="col" className={`${table.th} text-left`}>Who</th>
                <th scope="col" className={`${table.th} text-left`}>Action</th>
                <th scope="col" className={`${table.th} text-left`}>Object</th>
                <th scope="col" className={`${table.th} text-left`}>Details</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((e) => (
                <tr key={e.id} className={`${table.row} align-top`}>
                  <td className={`${table.td} text-xs whitespace-nowrap text-muted`}>{formatDateTime(e.at)}</td>
                  <td className={`${table.td} text-ink-soft`}>{who(e.userId)}</td>
                  <th scope="row" className={`${table.td} text-left font-mono text-xs font-medium whitespace-nowrap text-ink`}>{e.action}</th>
                  <td className={`${table.td} text-xs text-muted`}>
                    {e.entityType}
                    <span className="block font-mono text-[11px] break-all">{e.entityId}</span>
                  </td>
                  <td className={`${table.td} text-xs text-ink-soft`}>
                    {detailPairs(e.details).map(([name, value]) => (
                      <span key={name} className="block break-all"><span className="text-muted">{name}:</span> {value}</span>
                    ))}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
      {pages > 1 ? (
        <nav className="flex items-center justify-end gap-2 text-sm" aria-label="Pages">
          <Button variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>Newer</Button>
          <span className="px-2 text-muted tabular-nums">Page {page} of {pages}</span>
          <Button variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>Older</Button>
        </nav>
      ) : null}
    </div>
  )
}
