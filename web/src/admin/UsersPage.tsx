import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { z } from 'zod'
import { ApiError } from '../api/client'
import { errorMessage } from '../components/format'
import { PlusIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, Badge, Button, Card, Field, inputClass, QueryState } from '../components/ui'
import { useCreateUser, useUsers } from './hooks'

const schema = z.object({
  email: z.email('Enter a valid email address.').max(256),
  displayName: z.string().trim().min(1, 'Enter a name.').max(100),
  // The length only; the server has the full password policy and names what is missing.
  password: z.string().min(12, 'Use at least 12 characters.').max(256),
  isAdmin: z.boolean(),
})

type UserForm = z.infer<typeof schema>

/** FR-01 AC2: registration is closed (ADR-027), so an admin creates every account. */
export function UsersPage() {
  const users = useUsers()
  const create = useCreateUser()
  const { register, handleSubmit, reset, formState } = useForm<UserForm>({
    resolver: zodResolver(schema),
    defaultValues: { email: '', displayName: '', password: '', isAdmin: false },
  })
  const rejected = create.error instanceof ApiError ? create.error.problem.errors : undefined
  // A taken email is reported as a user name and as an email; the last one names the field people see.
  const emailError = formState.errors.email?.message ?? rejected?.email?.at(-1)
  const passwordError = formState.errors.password?.message ?? rejected?.password?.join(' ')
  const shownInline = rejected?.email !== undefined || rejected?.password !== undefined

  return (
    <div className="animate-fade space-y-4">
      <Card>
        <form noValidate className="space-y-4" onSubmit={handleSubmit((values) => create.mutate(values, { onSuccess: () => reset() }))}>
          <div className="grid gap-4 sm:grid-cols-3">
            <Field label="Email" error={emailError}>
              <input type="email" autoComplete="off" className={inputClass} aria-invalid={!!emailError} {...register('email')} />
            </Field>
            <Field label="Name" error={formState.errors.displayName?.message}>
              <input autoComplete="off" className={inputClass} aria-invalid={!!formState.errors.displayName} {...register('displayName')} />
            </Field>
            <Field label="Password" error={passwordError} hint="At least 12 characters with upper and lower case, a digit and a symbol.">
              <input type="password" autoComplete="new-password" className={inputClass} aria-invalid={!!passwordError} {...register('password')} />
            </Field>
          </div>
          <div className="flex flex-wrap items-center justify-between gap-3">
            <label className="flex items-center gap-2 text-sm text-ink-soft">
              <input type="checkbox" className="h-4 w-4 accent-ink" {...register('isAdmin')} />
              Administrator: manages agents and users, and can stop all traffic
            </label>
            <Button type="submit" disabled={create.isPending}><PlusIcon />Create user</Button>
          </div>
          {create.isError && !shownInline ? <Alert>{errorMessage(create.error)}</Alert> : null}
          {create.isSuccess ? (
            <Alert tone="success">
              Account for <strong>{create.data.email}</strong> created. Breakpoint sends no email: give them the password yourself.
            </Alert>
          ) : null}
        </form>
      </Card>

      <QueryState isPending={users.isPending} error={users.error} />
      {users.data ? (
        <div className={table.wrap}>
          <table className="w-full text-sm">
            <caption className="sr-only">Users by email</caption>
            <thead className={table.head}>
              <tr>
                <th scope="col" className={`${table.th} text-left`}>Email</th>
                <th scope="col" className={`${table.th} text-left`}>Name</th>
                <th scope="col" className={`${table.th} text-left`}>Role</th>
              </tr>
            </thead>
            <tbody>
              {users.data.map((u) => (
                <tr key={u.id} className={table.row}>
                  <th scope="row" className={`${table.td} text-left font-medium text-ink`}>{u.email}</th>
                  <td className={`${table.td} text-ink-soft`}>{u.displayName}</td>
                  <td className={table.td}><Badge tone={u.roles.includes('Admin') ? 'accent' : 'neutral'} dot={false}>{u.roles.join(', ')}</Badge></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
    </div>
  )
}
