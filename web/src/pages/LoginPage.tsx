import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, Navigate, useLocation, useNavigate } from 'react-router'
import { z } from 'zod'
import { useMe } from '../auth/me'
import { useLogin, useRegistration } from '../auth/session'
import { errorMessage } from '../components/format'
import { AuthLayout } from '../components/AuthLayout'
import { Alert, Button, Field, inputClass, textLinkClass } from '../components/ui'

const schema = z.object({
  email: z.email('Enter a valid email address.'),
  password: z.string().min(1, 'Enter your password.'),
})

type LoginForm = z.infer<typeof schema>

export function LoginPage() {
  const me = useMe()
  const login = useLogin()
  const registration = useRegistration()
  const navigate = useNavigate()
  const location = useLocation()
  const from = (location.state as { from?: string } | null)?.from ?? '/'
  const { register, handleSubmit, formState } = useForm<LoginForm>({ resolver: zodResolver(schema), defaultValues: { email: '', password: '' } })

  if (me.data) {
    return <Navigate to={from} replace />
  }

  const onSubmit = handleSubmit((values) => login.mutate(values, { onSuccess: () => navigate(from, { replace: true }) }))

  return (
    <AuthLayout>
      <h1 className="text-[1.75rem] leading-[1.1] sm:text-[2rem] font-semibold tracking-tight font-stretch-semi-expanded">Sign in to Breakpoint</h1>
      <p className="mt-3 text-sm text-muted">
        {registration.data?.enabled ? <>No account yet? <Link className={textLinkClass} to="/register">Create one</Link>.</> : 'Accounts are created by an administrator.'}
      </p>
      <form onSubmit={onSubmit} noValidate className="mt-8 space-y-5">
        <Field label="Email" error={formState.errors.email?.message}>
          <input type="email" autoComplete="username" className={`${inputClass} h-11`} aria-invalid={!!formState.errors.email} {...register('email')} />
        </Field>
        <Field label="Password" error={formState.errors.password?.message}>
          <input type="password" autoComplete="current-password" className={`${inputClass} h-11`} aria-invalid={!!formState.errors.password} {...register('password')} />
        </Field>
        {login.isError ? <Alert>{errorMessage(login.error)}</Alert> : null}
        <Button type="submit" className="h-11 w-full text-[15px]" disabled={login.isPending}>
          {login.isPending ? 'Signing in…' : 'Sign in'}
        </Button>
      </form>
      <p className="mt-6 text-sm text-muted"><Link className={textLinkClass} to="/reset-password">Forgot your password?</Link></p>
    </AuthLayout>
  )
}
