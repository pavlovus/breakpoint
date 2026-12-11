import { useMe } from '../auth/me'

export function ProjectsPage() {
  const me = useMe()
  return (
    <main className="p-6">
      <h1 className="text-2xl font-semibold">Projects</h1>
      <p className="mt-2 text-slate-600">Signed in as {me.data?.email}.</p>
    </main>
  )
}
