import { useState } from 'react'
import { Link } from 'react-router'
import { useCreateProject, useProjects } from '../api/hooks'
import { errorMessage, formatDateTime } from '../components/format'
import { Alert, Button, Card, inputClass, QueryState } from '../components/ui'

export function ProjectsPage() {
  const projects = useProjects()
  const create = useCreateProject()
  const [name, setName] = useState('')

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold">Projects</h1>

      <Card>
        <form
          className="flex items-end gap-3"
          onSubmit={(e) => {
            e.preventDefault()
            create.mutate(name.trim(), { onSuccess: () => setName('') })
          }}
        >
          <label className="flex-1 text-sm">
            <span className="mb-1 block font-medium text-slate-700">New project</span>
            <input className={inputClass} value={name} maxLength={100} placeholder="e.g. Shop checkout" onChange={(e) => setName(e.target.value)} />
          </label>
          <Button type="submit" disabled={name.trim() === '' || create.isPending}>
            Create
          </Button>
        </form>
        {create.isError ? <div className="mt-3"><Alert>{errorMessage(create.error)}</Alert></div> : null}
      </Card>

      <QueryState isPending={projects.isPending} error={projects.error} />
      {projects.data?.length === 0 ? <p className="text-sm text-slate-600">No projects yet. Create one to add a target.</p> : null}
      <ul className="divide-y divide-slate-200 overflow-hidden rounded-lg border border-slate-200 bg-white">
        {projects.data?.map((p) => (
          <li key={p.id}>
            <Link to={`/projects/${p.id}`} className="flex items-center justify-between px-5 py-3 hover:bg-slate-50">
              <span className="font-medium">{p.name}</span>
              <span className="text-xs text-slate-500">created {formatDateTime(p.createdAt)}</span>
            </Link>
          </li>
        ))}
      </ul>
    </div>
  )
}
