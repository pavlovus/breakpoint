import { useState } from 'react'
import { useCreateProject, useProjects } from '../api/hooks'
import { errorMessage, formatDateTime } from '../components/format'
import { PlusIcon } from '../components/icons'
import { Alert, Button, EmptyState, inputClass, LinkList, LinkRow, pageTitleClass, QueryState } from '../components/ui'

export function ProjectsPage() {
  const projects = useProjects()
  const create = useCreateProject()
  const [name, setName] = useState('')

  return (
    <div className="space-y-8">
      <div className="flex flex-wrap items-end justify-between gap-6">
        <div>
          <h1 className={pageTitleClass}>Projects</h1>
          <p className="mt-1.5 text-sm text-muted">Each project holds the targets you verified, their scenarios and every run.</p>
        </div>
        <form
          className="flex w-full max-w-md items-end gap-2"
          onSubmit={(e) => {
            e.preventDefault()
            create.mutate(name.trim(), { onSuccess: () => setName('') })
          }}
        >
          <label className="flex-1 text-sm">
            <span className="mb-1.5 block text-[13px] font-medium text-ink-soft">New project</span>
            <input className={inputClass} value={name} maxLength={100} placeholder="e.g. Shop checkout" onChange={(e) => setName(e.target.value)} />
          </label>
          <Button type="submit" disabled={name.trim() === '' || create.isPending}>
            <PlusIcon />
            Create
          </Button>
        </form>
      </div>
      {create.isError ? <Alert>{errorMessage(create.error)}</Alert> : null}

      <QueryState isPending={projects.isPending} error={projects.error} />
      {projects.data?.length === 0 ? <EmptyState>No projects yet. Create one to add a target.</EmptyState> : null}
      {projects.data && projects.data.length > 0 ? (
        <LinkList>
          {projects.data.map((p) => (
            <LinkRow key={p.id} to={`/projects/${p.id}`}>
              <span className="truncate text-[15px] font-medium">{p.name}</span>
              <span className="shrink-0 text-xs text-muted">Created {formatDateTime(p.createdAt)}</span>
            </LinkRow>
          ))}
        </LinkList>
      ) : null}
    </div>
  )
}
