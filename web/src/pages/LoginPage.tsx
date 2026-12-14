import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Navigate, useLocation, useNavigate } from 'react-router'
import { z } from 'zod'
import { useMe } from '../auth/me'
import { useLogin } from '../auth/session'
import { errorMessage } from '../components/format'
import { BrandMark } from '../components/icons'
import { KneeCurve } from '../components/KneeCurve'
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
    <main className="grid min-h-screen bg-paper text-ink lg:grid-cols-[minmax(0,1fr)_minmax(0,1.2fr)]">
      <div className="flex flex-col px-6 py-8 sm:px-12">
        <div className="flex items-center gap-2 text-[15px] font-semibold tracking-tight font-stretch-semi-expanded">
          <BrandMark className="h-6 w-6" />
          Breakpoint
        </div>

        <div className="my-auto w-full max-w-sm animate-rise py-12">
          <h1 className="text-[1.75rem] leading-[1.1] sm:text-[2rem] font-semibold tracking-tight font-stretch-semi-expanded">Sign in to Breakpoint</h1>
          <p className="mt-3 text-sm text-muted">Accounts are created by an administrator.</p>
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
        </div>

        <p className="max-w-sm text-xs leading-relaxed text-muted">
          Test only systems you own or are authorized to test. Every target proves its ownership first, and load stays within fixed caps.
        </p>
      </div>

      {/* The idea of the product in one picture; decorative, so it is hidden on small screens and from screen readers. */}
      <div className="relative m-3 hidden overflow-hidden rounded-2xl bg-[#131b2c] text-[#e8ecf3] ring-1 ring-white/5 lg:flex lg:flex-col">
        <KneeCurve className="mt-auto w-full px-6 pt-10" />
        <div className="px-12 pt-4 pb-12">
          <p className="max-w-[18ch] text-[2.6rem] leading-[1.05] font-semibold tracking-tight font-stretch-expanded">
            Find where your app breaks before your users do.
          </p>
          <p className="mt-4 max-w-md text-[15px] leading-relaxed text-[#e8ecf3]/65">
            Ramp up virtual users against your own app, watch latency live, and get a report that names the load it handled.
          </p>
        </div>
      </div>
    </main>
  )
}
