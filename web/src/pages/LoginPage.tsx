import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Navigate, useLocation, useNavigate } from 'react-router'
import { z } from 'zod'
import { useMe } from '../auth/me'
import { useLogin } from '../auth/session'
import { errorMessage } from '../components/format'
import { Alert, Button, Field, inputClass } from '../components/ui'

const schema = z.object({
  email: z.email('Enter a valid email address.'),
  password: z.string().min(1, 'Enter your password.'),
})

type LoginForm = z.infer<typeof schema>

export function LoginPage() {
  const me = useMe()
  const login = useLogin()
  const navigate = useNavigate()
  const location = useLocation()
  const from = (location.state as { from?: string } | null)?.from ?? '/'
  const { register, handleSubmit, formState } = useForm<LoginForm>({ resolver: zodResolver(schema), defaultValues: { email: '', password: '' } })

  if (me.data) {
    return <Navigate to={from} replace />
  }

  const onSubmit = handleSubmit((values) => login.mutate(values, { onSuccess: () => navigate(from, { replace: true }) }))

  return (
    <main className="flex min-h-screen items-center justify-center bg-slate-50 px-6">
      <div className="w-full max-w-sm">
        <div className="mb-6 flex items-center gap-2 text-lg font-semibold tracking-tight">
          <span aria-hidden className="inline-block h-3 w-3 rotate-45 bg-orange-600" />
          Breakpoint
        </div>
        <h1 className="text-2xl font-semibold">Sign in to Breakpoint</h1>
        <p className="mt-1 text-sm text-slate-600">Accounts are created by an administrator.</p>
        <form onSubmit={onSubmit} noValidate className="mt-6 space-y-4 rounded-lg border border-slate-200 bg-white p-5 shadow-xs">
          <Field label="Email" error={formState.errors.email?.message}>
            <input type="email" autoComplete="username" className={inputClass} aria-invalid={!!formState.errors.email} {...register('email')} />
          </Field>
          <Field label="Password" error={formState.errors.password?.message}>
            <input type="password" autoComplete="current-password" className={inputClass} aria-invalid={!!formState.errors.password} {...register('password')} />
          </Field>
          {login.isError ? <Alert>{errorMessage(login.error)}</Alert> : null}
          <Button type="submit" className="w-full" disabled={login.isPending}>
            {login.isPending ? 'Signing in…' : 'Sign in'}
          </Button>
        </form>
      </div>
    </main>
  )
}
