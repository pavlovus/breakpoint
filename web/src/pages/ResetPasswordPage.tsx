import { zodResolver } from '@hookform/resolvers/zod'
import { useForm } from 'react-hook-form'
import { Link, useLocation } from 'react-router'
import { z } from 'zod'
import { ApiError } from '../api/client'
import { useAskToResetPassword, usePasswordReset, useSetNewPassword } from '../auth/session'
import { AuthLayout } from '../components/AuthLayout'
import { errorMessage } from '../components/format'
import { Alert, Button, Field, inputClass, QueryState, textLinkClass } from '../components/ui'

const titleClass = 'text-[1.75rem] leading-[1.1] sm:text-[2rem] font-semibold tracking-tight font-stretch-semi-expanded'

/** ADR-064: asks for a link by email, or says who can make one; the link comes back here with a token after the #. */
export function ResetPasswordPage() {
  const token = useLocation().hash.slice(1)

  return (
    <AuthLayout>
      {token ? <NewPasswordForm key={token} token={token} /> : <AskForLink />}
      <p className="mt-8 text-sm text-muted">
        <Link className={textLinkClass} to="/login">Go to sign in</Link>
      </p>
    </AuthLayout>
  )
}

function AskForLink() {
  const reset = usePasswordReset()

  if (!reset.data) {
    return <QueryState isPending={reset.isPending} error={reset.error} />
  }

  return reset.data.byEmail ? (
    <AskForm />
  ) : (
    <>
      <h1 className={titleClass}>Forgot your password?</h1>
      <p className="mt-3 text-sm text-ink-soft">Ask an administrator for a reset link. It lets you choose a new password yourself.</p>
    </>
  )
}

const askSchema = z.object({ email: z.email('Enter a valid email address.').max(256) })

function AskForm() {
  const ask = useAskToResetPassword()
  const { register, handleSubmit, formState } = useForm<z.infer<typeof askSchema>>({ resolver: zodResolver(askSchema), defaultValues: { email: '' } })
  const emailError = formState.errors.email?.message

  if (ask.isSuccess) {
    return (
      <div role="status">
        <h1 className={titleClass}>Check your email</h1>
        <p className="mt-3 text-sm text-ink-soft">
          If <strong className="font-semibold text-ink">{ask.variables}</strong> has an account, a link is on its way. It works for one hour. Nothing there
          after a few minutes? Look in the spam folder; you can ask again after five minutes.
        </p>
      </div>
    )
  }

  return (
    <>
      <h1 className={titleClass}>Forgot your password?</h1>
      <p className="mt-3 text-sm text-muted">We send you a link; you choose a new password there.</p>
      <form noValidate className="mt-8 space-y-5" onSubmit={handleSubmit(({ email }) => ask.mutate(email))}>
        <Field label="Email" error={emailError}>
          <input type="email" autoComplete="username" className={`${inputClass} h-11`} aria-invalid={!!emailError} {...register('email')} />
        </Field>
        {ask.isError ? <Alert>{errorMessage(ask.error)}</Alert> : null}
        <Button type="submit" className="h-11 w-full text-[15px]" disabled={ask.isPending}>{ask.isPending ? 'Sending…' : 'Send the link'}</Button>
      </form>
    </>
  )
}

const passwordSchema = z.object({
  // The length only; the server has the full password policy and names what is missing.
  password: z.string().min(12, 'Use at least 12 characters.').max(256),
})

function NewPasswordForm({ token }: { token: string }) {
  const save = useSetNewPassword()
  const { register, handleSubmit, formState } = useForm<z.infer<typeof passwordSchema>>({ resolver: zodResolver(passwordSchema), defaultValues: { password: '' } })
  const rejected = save.error instanceof ApiError ? save.error.problem.errors?.password : undefined
  const passwordError = formState.errors.password?.message ?? rejected?.join(' ')

  if (save.isSuccess) {
    return (
      <div role="status">
        <h1 className={titleClass}>Password changed</h1>
        <p className="mt-3 text-sm text-ink-soft">Sign in with the new one. Devices that were signed in are signed out within a minute.</p>
      </div>
    )
  }

  return (
    <>
      <h1 className={titleClass}>Choose a new password</h1>
      <form noValidate className="mt-8 space-y-5" onSubmit={handleSubmit(({ password }) => save.mutate({ token, password }))}>
        <Field label="New password" error={passwordError} hint="At least 12 characters with upper and lower case, a digit and a symbol.">
          <input type="password" autoComplete="new-password" className={`${inputClass} h-11`} aria-invalid={!!passwordError} {...register('password')} />
        </Field>
        {save.isError && !rejected ? <Alert>{errorMessage(save.error)}</Alert> : null}
        <Button type="submit" className="h-11 w-full text-[15px]" disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save the password'}</Button>
      </form>
      {save.isError && !rejected ? (
        <p className="mt-4 text-sm text-muted"><Link className={textLinkClass} to="/reset-password">Ask for a new link</Link></p>
      ) : null}
    </>
  )
}
