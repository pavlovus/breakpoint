import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, useLocation, useNavigate } from 'react-router'
import { z } from 'zod'
import { ApiError } from '../api/client'
import { useAskToRegister, useCompleteRegistration, useRegistration } from '../auth/session'
import { AuthLayout } from '../components/AuthLayout'
import { errorMessage } from '../components/format'
import { Alert, Button, Field, inputClass, QueryState, textLinkClass } from '../components/ui'

const titleClass = 'text-[1.75rem] leading-[1.1] sm:text-[2rem] font-semibold tracking-tight font-stretch-semi-expanded'

/** F-22: /register asks for a link by email; the link comes back here with a token after the # and finishes the account. */
export function RegisterPage() {
  const registration = useRegistration()
  const token = useLocation().hash.slice(1)

  return (
    <AuthLayout>
      {registration.data ? (
        !registration.data.enabled ? (
          <>
            <h1 className={titleClass}>Registration is closed</h1>
            <p className="mt-3 text-sm text-muted">Ask an administrator for an account.</p>
          </>
        ) : token ? (
          <CompleteForm key={token} token={token} />
        ) : (
          <AskForm />
        )
      ) : (
        <QueryState isPending={registration.isPending} error={registration.error} />
      )}
      <p className="mt-8 text-sm text-muted">
        Already have an account? <Link className={textLinkClass} to="/login">Sign in</Link>.
      </p>
    </AuthLayout>
  )
}

const askSchema = z.object({ email: z.email('Enter a valid email address.').max(256) })

function AskForm() {
  const ask = useAskToRegister()
  const { register, handleSubmit, formState } = useForm<z.infer<typeof askSchema>>({ resolver: zodResolver(askSchema), defaultValues: { email: '' } })
  const rejected = ask.error instanceof ApiError ? ask.error.problem.errors?.email?.[0] : undefined
  const emailError = formState.errors.email?.message ?? rejected

  if (ask.isSuccess) {
    return (
      <div role="status">
        <h1 className={titleClass}>Check your email</h1>
        <p className="mt-3 text-sm text-ink-soft">
          We sent a message to <strong className="font-semibold text-ink">{ask.variables}</strong>. Its link works for 24 hours. Nothing there after a few
          minutes? Look in the spam folder; you can ask again after five minutes.
        </p>
      </div>
    )
  }

  return (
    <>
      <h1 className={titleClass}>Create an account</h1>
      <p className="mt-3 text-sm text-muted">We send you a link; you choose your password there.</p>
      <form noValidate className="mt-8 space-y-5" onSubmit={handleSubmit(({ email }) => ask.mutate(email))}>
        <Field label="Email" error={emailError}>
          <input type="email" autoComplete="email" className={`${inputClass} h-11`} aria-invalid={!!emailError} {...register('email')} />
        </Field>
        {ask.isError && !rejected ? <Alert>{errorMessage(ask.error)}</Alert> : null}
        <Button type="submit" className="h-11 w-full text-[15px]" disabled={ask.isPending}>{ask.isPending ? 'Sending…' : 'Send the link'}</Button>
      </form>
    </>
  )
}

const completeSchema = z.object({
  displayName: z.string().trim().min(1, 'Enter your name.').max(100),
  // The length only; the server has the full password policy and names what is missing.
  password: z.string().min(12, 'Use at least 12 characters.').max(256),
})

function CompleteForm({ token }: { token: string }) {
  const complete = useCompleteRegistration()
  const navigate = useNavigate()
  const { register, handleSubmit, formState } = useForm<z.infer<typeof completeSchema>>({
    resolver: zodResolver(completeSchema),
    defaultValues: { displayName: '', password: '' },
  })
  const rejected = complete.error instanceof ApiError ? complete.error.problem.errors?.password : undefined
  const passwordError = formState.errors.password?.message ?? rejected?.join(' ')

  return (
    <>
      <h1 className={titleClass}>Finish your account</h1>
      <form
        noValidate
        className="mt-8 space-y-5"
        onSubmit={handleSubmit((values) => complete.mutate({ token, ...values }, { onSuccess: () => navigate('/', { replace: true }) }))}
      >
        <Field label="Name" error={formState.errors.displayName?.message}>
          <input autoComplete="name" className={`${inputClass} h-11`} aria-invalid={!!formState.errors.displayName} {...register('displayName')} />
        </Field>
        <Field label="Password" error={passwordError} hint="At least 12 characters with upper and lower case, a digit and a symbol.">
          <input type="password" autoComplete="new-password" className={`${inputClass} h-11`} aria-invalid={!!passwordError} {...register('password')} />
        </Field>
        {complete.isError && !rejected ? <Alert>{errorMessage(complete.error)}</Alert> : null}
        <Button type="submit" className="h-11 w-full text-[15px]" disabled={complete.isPending}>{complete.isPending ? 'Creating…' : 'Create account'}</Button>
      </form>
      {complete.isError && !rejected ? (
        <p className="mt-4 text-sm text-muted"><Link className={textLinkClass} to="/register">Ask for a new link</Link></p>
      ) : null}
    </>
  )
}
