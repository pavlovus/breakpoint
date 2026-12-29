import { Outlet } from 'react-router'
import { AdminNav } from '../admin/AdminNav'
import { Alert } from '../components/ui'
import { isAdmin, useMe } from './me'

/** Frame of the admin pages. It only spares others a page of 403 errors: the API checks the role on every call. */
export function RequireAdmin() {
  const me = useMe()
  if (!isAdmin(me.data)) return <Alert>Only an administrator can open this page.</Alert>
  return (
    <div className="space-y-6">
      <AdminNav />
      <Outlet />
    </div>
  )
}
