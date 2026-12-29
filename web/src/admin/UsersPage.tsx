import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { z } from 'zod'
import { ApiError } from '../api/client'
import { errorMessage } from '../components/format'
import { PlusIcon } from '../components/icons'
import { table } from '../components/table'
import { Alert, Badge, Button, Card, CopyButton, Field, inputClass, QueryState } from '../components/ui'
import { useMe } from '../auth/me'
import { useCreatePasswordResetLink, useCreateUser, useSetUserEnabled, useUsers } from './hooks'

const schema = z.object({
  email: z.email('Enter a valid email address.').max(256),
  displayName: z.string().trim().min(1, 'Enter a name.').max(100),
  // The length only; the server has the full password policy and names what is missing.
  password: z.string().min(12, 'Use at least 12 characters.').max(256),
  isAdmin: z.boolean(),
})

type UserForm = z.infer<typeof schema>

/** Creates accounts (FR-01 AC2) and disables them, also those people registered themselves (F-22). */
export function UsersPage() {
  const users = useUsers()
  const create = useCreateUser()
  const setEnabled = useSetUserEnabled()
  const resetLink = useCreatePasswordResetLink()
  const me = useMe()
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
              Account for <strong>{create.data.email}</strong> created. No email was sent: give them the password yourself.
            </Alert>
          ) : null}
        </form>
      </Card>

      {setEnabled.isError ? <Alert>{errorMessage(setEnabled.error)}</Alert> : null}
      {resetLink.isError ? <Alert>{errorMessage(resetLink.error)}</Alert> : null}
      {resetLink.data ? (
        <ResetLinkCard email={resetLink.variables.email} url={`${window.location.origin}/reset-password#${resetLink.data.token}`} onDone={() => resetLink.reset()} />
      ) : null}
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
                <th scope="col" className={table.th}><span className="sr-only">Actions</span></th>
              </tr>
            </thead>
            <tbody>
              {users.data.map((u) => (
                <tr key={u.id} className={table.row}>
                  <th scope="row" className={`${table.td} text-left font-medium text-ink`}>{u.email}</th>
                  <td className={`${table.td} text-ink-soft`}>{u.displayName}</td>
                  <td className={table.td}><Badge tone={u.roles.includes('Admin') ? 'accent' : 'neutral'} dot={false}>{u.roles.join(', ')}</Badge>{u.isDisabled ? <span className="ml-2"><Badge tone="fail">Disabled</Badge></span> : null}</td>
                  <td className={`${table.td} text-right`}>
                    {u.isDisabled ? null : (
                      <Button
                        variant="ghost"
                        disabled={resetLink.isPending}
                        aria-label={`Reset password of ${u.email}`}
                        onClick={() => resetLink.mutate(u)}
                      >
                        Reset password
                      </Button>
                    )}
                    {u.id === me.data?.id ? null : (
                      <Button
                        variant="ghost"
                        disabled={setEnabled.isPending}
                        aria-label={`${u.isDisabled ? 'Enable' : 'Disable'} ${u.email}`}
                        onClick={() => {
                          if (u.isDisabled || window.confirm(`Disable ${u.email}? Their sessions, CI tokens and active runs stop. Their data stays.`)) {
                            setEnabled.mutate({ id: u.id, enabled: u.isDisabled })
                          }
                        }}
                      >
                        {u.isDisabled ? 'Enable' : 'Disable'}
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

/** Whoever opens the link gets the account, so it is on screen once and the text says how to pass it on. */
function ResetLinkCard({ email, url, onDone }: { email: string; url: string; onDone: () => void }) {
  return (
    <section className="animate-rise space-y-4 rounded-xl border border-pass/30 bg-surface p-5 ring-4 ring-pass-soft">
      <Alert tone="success">
        Reset link for <strong>{email}</strong>. Copy it now: it is shown only once. Send it to them privately: whoever opens it chooses the password. It works
        once, for 24 hours; until then the current password stays valid.
      </Alert>
      <div className="flex items-start gap-2">
        <pre aria-label="Password reset link" className="min-w-0 flex-1 rounded-lg break-all whitespace-pre-wrap border border-rule-soft bg-sunken px-3 py-2.5 font-mono text-xs leading-relaxed text-ink">{url}</pre>
        <CopyButton text={url} label="Copy password reset link" />
      </div>
      <Button variant="secondary" onClick={onDone}>Done</Button>
    </section>
  )
}
