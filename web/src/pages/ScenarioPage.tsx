import { zodResolver } from '@hookform/resolvers/zod'
import { useMemo, useState } from 'react'
import { useFieldArray, useForm, useWatch, type Control, type FieldErrors, type Path, type UseFormRegister } from 'react-hook-form'
import { Link, useNavigate, useParams } from 'react-router'
import { ApiError } from '../api/client'
import { useDeleteScenario, useScenario, useStartRun, useTargets, useUpdateScenario } from '../api/hooks'
import { errorMessage } from '../components/format'
import { Alert, Button, Card, Field, inputClass, QueryState, TargetStatusBadge } from '../components/ui'
import { METHODS, newStep, scenarioFormSchema, toDefinition, toForm, toFormPath, type ScenarioForm } from '../scenarios/form'
import { LoadProfileChart } from '../scenarios/LoadProfileChart'

/** /scenarios/:id: steps, load profile with live preview, thresholds, timeout (FR-04 AC4). */
export function ScenarioPage() {
  const { id = '' } = useParams()
  const scenario = useScenario(id)

  return (
    <div className="space-y-6">
      <QueryState isPending={scenario.isPending} error={scenario.error} />
      {scenario.data ? <ScenarioEditor key={scenario.data.id} id={id} /> : null}
    </div>
  )
}

function ScenarioEditor({ id }: { id: string }) {
  const scenario = useScenario(id)
  const data = scenario.data!
  const targets = useTargets(data.projectId)
  const update = useUpdateScenario(id)
  const remove = useDeleteScenario(data)
  const start = useStartRun(id)
  const navigate = useNavigate()
  const [conflict, setConflict] = useState(false)

  const values = useMemo(() => toForm(data.name, data.targetId, data.definition), [data])
  const { register, control, handleSubmit, setError, reset, formState } = useForm<ScenarioForm>({
    resolver: zodResolver(scenarioFormSchema),
    values,
    // A background refetch must not wipe what the user is typing.
    resetOptions: { keepDirtyValues: true },
    mode: 'onBlur',
  })
  const steps = useFieldArray({ control, name: 'definition.steps' })
  const stages = useFieldArray({ control, name: 'definition.stages' })
  const watchedStages = useWatch({ control, name: 'definition.stages' })
  const targetId = useWatch({ control, name: 'targetId' })
  const target = targets.data?.find((t) => t.id === targetId)
  const errors = formState.errors

  const onSubmit = handleSubmit((form) => {
    setConflict(false)
    update.mutate(
      { name: form.name.trim(), targetId: form.targetId, definition: toDefinition(form), version: data.version },
      {
        onError: (error) => {
          if (error instanceof ApiError && error.status === 409) {
            setConflict(true)
          }
          // The server wins (§12.2): its field errors land next to the same inputs.
          if (error instanceof ApiError && error.problem.errors) {
            for (const [key, messages] of Object.entries(error.problem.errors)) {
              setError(toFormPath(key) as Path<ScenarioForm>, { type: 'server', message: messages[0] })
            }
          }
        },
      },
    )
  })

  return (
    <form onSubmit={onSubmit} noValidate className="space-y-6">
      <div className="flex items-start justify-between gap-4">
        <div className="flex-1">
          <Link to={`/projects/${data.projectId}?tab=scenarios`} className="text-sm text-slate-500 hover:text-slate-800">← Scenarios</Link>
          <input
            aria-label="Scenario name"
            className="mt-1 block w-full border-0 bg-transparent p-0 text-2xl font-semibold focus:outline-none"
            aria-invalid={!!errors.name}
            {...register('name')}
          />
          {errors.name ? <p className="text-xs text-red-700">{errors.name.message}</p> : null}
          <p className="text-xs text-slate-500">Version {data.version}</p>
        </div>
        <div className="flex gap-2">
          <Button
            variant="secondary"
            disabled={start.isPending || formState.isDirty || target?.status !== 'Verified'}
            title={formState.isDirty ? 'Save your changes first: a run uses the saved scenario.' : target?.status !== 'Verified' ? 'Verify the target first.' : undefined}
            onClick={() => start.mutate(null, { onSuccess: (run) => navigate(`/runs/${run.id}`) })}
          >
            {start.isPending ? 'Starting…' : 'Start run'}
          </Button>
          <Button type="submit" disabled={update.isPending || !formState.isDirty}>{update.isPending ? 'Saving…' : 'Save'}</Button>
        </div>
      </div>

      {start.isError ? <Alert>{errorMessage(start.error)}</Alert> : null}
      {conflict ? (
        <Alert>
          This scenario was changed elsewhere.{' '}
          <button
            type="button"
            className="font-medium underline"
            onClick={() => void scenario.refetch().then((r) => { if (r.data) { reset(toForm(r.data.name, r.data.targetId, r.data.definition)); setConflict(false) } })}
          >
            Load the latest version
          </button>{' '}
          and apply your edits again.
        </Alert>
      ) : update.isError && !(update.error instanceof ApiError && update.error.problem.errors) ? (
        <Alert>{errorMessage(update.error)}</Alert>
      ) : null}
      {update.isSuccess && !formState.isDirty ? <Alert tone="success">Saved as version {data.version}.</Alert> : null}

      <Card className="space-y-3">
        <h2 className="font-semibold">Target</h2>
        <div className="flex items-center gap-3">
          <select className={`${inputClass} max-w-md`} {...register('targetId')}>
            {targets.data?.map((t) => <option key={t.id} value={t.id}>{t.origin}</option>)}
          </select>
          {target ? <TargetStatusBadge status={target.status} /> : null}
          {target && target.status !== 'Verified' ? <Link className="text-sm text-orange-700 underline" to={`/targets/${target.id}`}>Verify it before running</Link> : null}
        </div>
        {errors.targetId ? <p className="text-xs text-red-700">{errors.targetId.message}</p> : null}
      </Card>

      <Card className="space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="font-semibold">Steps <span className="font-normal text-slate-500">— each virtual user repeats them in order</span></h2>
          <Button variant="secondary" disabled={steps.fields.length >= 10} onClick={() => steps.append(newStep())}>Add step</Button>
        </div>
        <ArrayError errors={errors.definition?.steps} />
        {steps.fields.map((field, index) => (
          <StepEditor
            key={field.id}
            index={index}
            count={steps.fields.length}
            control={control}
            register={register}
            errors={errors}
            onMove={(to) => steps.move(index, to)}
            onRemove={() => steps.remove(index)}
          />
        ))}
      </Card>

      <Card className="space-y-4">
        <div className="flex items-center justify-between">
          <h2 className="font-semibold">Load profile</h2>
          <Button variant="secondary" disabled={stages.fields.length >= 10} onClick={() => stages.append({ durationSeconds: 30, targetVirtualUsers: 10 })}>Add stage</Button>
        </div>
        <LoadProfileChart stages={watchedStages ?? []} />
        <ArrayError errors={errors.definition?.stages} />
        <table className="w-full text-sm">
          <thead className="text-left text-xs text-slate-500">
            <tr><th className="pb-1 font-medium">Stage</th><th className="pb-1 font-medium">Duration (s)</th><th className="pb-1 font-medium">Ramp to virtual users</th><th /></tr>
          </thead>
          <tbody>
            {stages.fields.map((field, index) => (
              <tr key={field.id} className="align-top">
                <td className="py-1 pr-3 text-slate-500">{index + 1}</td>
                <td className="py-1 pr-3">
                  <input type="number" aria-label={`Stage ${index + 1} duration`} className={inputClass} aria-invalid={!!errors.definition?.stages?.[index]?.durationSeconds} {...register(`definition.stages.${index}.durationSeconds`, { valueAsNumber: true })} />
                  <FieldError message={errors.definition?.stages?.[index]?.durationSeconds?.message} />
                </td>
                <td className="py-1 pr-3">
                  <input type="number" aria-label={`Stage ${index + 1} virtual users`} className={inputClass} aria-invalid={!!errors.definition?.stages?.[index]?.targetVirtualUsers} {...register(`definition.stages.${index}.targetVirtualUsers`, { valueAsNumber: true })} />
                  <FieldError message={errors.definition?.stages?.[index]?.targetVirtualUsers?.message} />
                </td>
                <td className="py-1 text-right">
                  <Button variant="ghost" disabled={stages.fields.length <= 1} onClick={() => stages.remove(index)} aria-label={`Remove stage ${index + 1}`}>Remove</Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </Card>

      <Card className="space-y-4">
        <h2 className="font-semibold">Pass/fail thresholds and timeout</h2>
        <div className="grid grid-cols-2 gap-4 md:grid-cols-4">
          <Field label="p95 latency (ms)" error={errors.definition?.thresholds?.p95LatencyMs?.message}>
            <input inputMode="decimal" className={inputClass} {...register('definition.thresholds.p95LatencyMs')} />
          </Field>
          <Field label="p99 latency (ms)" error={errors.definition?.thresholds?.p99LatencyMs?.message}>
            <input inputMode="decimal" className={inputClass} {...register('definition.thresholds.p99LatencyMs')} />
          </Field>
          <Field label="Max error rate (%)" error={errors.definition?.thresholds?.maxErrorRatePercent?.message}>
            <input inputMode="decimal" className={inputClass} {...register('definition.thresholds.maxErrorRatePercent')} />
          </Field>
          <Field label="Request timeout (s)" error={errors.definition?.requestTimeoutSeconds?.message}>
            <input type="number" className={inputClass} {...register('definition.requestTimeoutSeconds', { valueAsNumber: true })} />
          </Field>
        </div>
        <p className="text-xs text-slate-500">Leave a threshold empty to not check it.</p>
      </Card>

      <details className="rounded-lg border border-slate-200 bg-white p-4 text-sm">
        <summary className="cursor-pointer font-medium">JSON (saved version, read-only)</summary>
        <pre className="mt-3 overflow-x-auto rounded bg-slate-900 p-3 text-xs text-slate-100">{JSON.stringify(data.definition, null, 2)}</pre>
      </details>

      <div>
        <Button
          variant="danger"
          disabled={remove.isPending}
          onClick={() => {
            if (window.confirm(`Delete scenario "${data.name}"?`)) {
              remove.mutate(undefined, { onSuccess: () => navigate(`/projects/${data.projectId}?tab=scenarios`) })
            }
          }}
        >
          Delete scenario
        </Button>
        {remove.isError ? <div className="mt-3"><Alert>{errorMessage(remove.error)}</Alert></div> : null}
      </div>
    </form>
  )
}

function FieldError({ message }: { message?: string }) {
  return message ? <span className="mt-1 block text-xs text-red-700">{message}</span> : null
}

/** Errors that belong to a whole list (e.g. "total duration over 600 s"), from zod or from the server. */
function ArrayError({ errors }: { errors?: { message?: string; root?: { message?: string } } }) {
  const message = errors?.root?.message ?? errors?.message
  return message ? <Alert>{message}</Alert> : null
}

interface StepEditorProps {
  index: number
  count: number
  control: Control<ScenarioForm>
  register: UseFormRegister<ScenarioForm>
  errors: FieldErrors<ScenarioForm>
  onMove: (to: number) => void
  onRemove: () => void
}

function StepEditor({ index, count, control, register, errors, onMove, onRemove }: StepEditorProps) {
  const headers = useFieldArray({ control, name: `definition.steps.${index}.headers` })
  const method = useWatch({ control, name: `definition.steps.${index}.method` })
  const e = errors.definition?.steps?.[index]

  return (
    <fieldset className="rounded-md border border-slate-200 p-4">
      <legend className="px-1 text-xs font-medium text-slate-500">Step {index + 1}</legend>
      <div className="grid grid-cols-12 gap-3">
        <Field label="Name" error={e?.name?.message} className="col-span-12 md:col-span-3">
          <input className={inputClass} aria-invalid={!!e?.name} {...register(`definition.steps.${index}.name`)} />
        </Field>
        <Field label="Method" className="col-span-4 md:col-span-2">
          <select className={inputClass} {...register(`definition.steps.${index}.method`)}>
            {METHODS.map((m) => <option key={m}>{m}</option>)}
          </select>
        </Field>
        <Field label="Path and query" error={e?.path?.message} className="col-span-8 md:col-span-7">
          <input className={`${inputClass} font-mono`} placeholder="/api/products?page=1" aria-invalid={!!e?.path} {...register(`definition.steps.${index}.path`)} />
        </Field>
        <Field label="Expected status" error={e?.expectedStatus?.message} hint="Empty = any 2xx/3xx" className="col-span-6 md:col-span-3">
          <input inputMode="numeric" className={inputClass} {...register(`definition.steps.${index}.expectedStatus`)} />
        </Field>
        <Field label="Think time (ms)" error={e?.thinkTimeMs?.message} hint="Pause after this step" className="col-span-6 md:col-span-3">
          <input type="number" className={inputClass} {...register(`definition.steps.${index}.thinkTimeMs`, { valueAsNumber: true })} />
        </Field>
      </div>

      <div className="mt-3 space-y-2">
        {headers.fields.map((field, h) => (
          <div key={field.id} className="flex items-start gap-2">
            <div className="w-1/3">
              <input aria-label={`Step ${index + 1} header ${h + 1} name`} placeholder="Header" className={`${inputClass} font-mono`} {...register(`definition.steps.${index}.headers.${h}.name`)} />
              <FieldError message={e?.headers?.[h]?.name?.message} />
            </div>
            <div className="flex-1">
              <input aria-label={`Step ${index + 1} header ${h + 1} value`} placeholder="Value" className={`${inputClass} font-mono`} {...register(`definition.steps.${index}.headers.${h}.value`)} />
              <FieldError message={e?.headers?.[h]?.value?.message} />
            </div>
            <Button variant="ghost" onClick={() => headers.remove(h)} aria-label={`Remove header ${h + 1}`}>Remove</Button>
          </div>
        ))}
        <FieldError message={e?.headers?.root?.message ?? e?.headers?.message} />
        <Button variant="ghost" disabled={headers.fields.length >= 10} onClick={() => headers.append({ name: '', value: '' })}>+ Header</Button>
      </div>

      {method !== 'GET' && method !== 'DELETE' ? (
        <Field label="Body" error={e?.body?.message} hint="JSON or text, max 16 KB. Set Content-Type in the headers." className="mt-3">
          <textarea rows={4} className={`${inputClass} font-mono`} {...register(`definition.steps.${index}.body`)} />
        </Field>
      ) : null}

      <div className="mt-3 flex justify-end gap-1">
        <Button variant="ghost" disabled={index === 0} onClick={() => onMove(index - 1)} aria-label={`Move step ${index + 1} up`}>↑</Button>
        <Button variant="ghost" disabled={index === count - 1} onClick={() => onMove(index + 1)} aria-label={`Move step ${index + 1} down`}>↓</Button>
        <Button variant="ghost" disabled={count <= 1} onClick={onRemove}>Remove step</Button>
      </div>
    </fieldset>
  )
}
