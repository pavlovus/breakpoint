import { zodResolver } from '@hookform/resolvers/zod'
import { useMemo, useState, type ReactNode } from 'react'
import { useFieldArray, useForm, useWatch, type Control, type FieldErrors, type Path, type UseFormRegister, type UseFormSetValue } from 'react-hook-form'
import { Link, useNavigate, useParams } from 'react-router'
import { ApiError } from '../api/client'
import type { LoadModel } from '../api/types'
import { useDeleteScenario, useScenario, useStartRun, useTargets, useUpdateScenario } from '../api/hooks'
import { errorMessage } from '../components/format'
import { ArrowDownIcon, ArrowUpIcon, ChevronDownIcon, PlayIcon, PlusIcon, TrashIcon } from '../components/icons'
import { Alert, BackLink, Button, Card, Field, FieldMessage, inputClass, pageTitleClass, QueryState, TargetStatusBadge, textLinkClass } from '../components/ui'
import { METHODS, CAPS, maxArrivalsPerSecond, newExtraction, newHeader, newStage, newStep, scenarioFormSchema, toDefinition, toForm, toFormPath, type ScenarioForm } from '../scenarios/form'
import { ScenarioTrend } from '../scenarios/ScenarioTrend'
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
  const { register, control, handleSubmit, setError, setValue, reset, resetField, formState } = useForm<ScenarioForm>({
    resolver: zodResolver(scenarioFormSchema),
    values,
    // A background refetch must not wipe what the user is typing.
    resetOptions: { keepDirtyValues: true },
    mode: 'onBlur',
  })
  const steps = useFieldArray({ control, name: 'definition.steps' })
  const stages = useFieldArray({ control, name: 'definition.stages' })
  const watchedStages = useWatch({ control, name: 'definition.stages' })
  const loadModel = useWatch({ control, name: 'definition.loadModel' })
  const open = loadModel === 'Open'
  const targetId = useWatch({ control, name: 'targetId' })
  const target = targets.data?.find((t) => t.id === targetId)
  const errors = formState.errors
  const stageTarget = open ? 'targetArrivalsPerSecond' : 'targetVirtualUsers'

  const onSubmit = handleSubmit((form) => {
    setConflict(false)
    update.mutate(
      { name: form.name.trim(), targetId: form.targetId, definition: toDefinition(form), version: data.version },
      {
        onSuccess: (saved) => {
          // The answer has ids instead of secret values, and keepDirtyValues would leave the typed value, and for a
          // header added since the last save also the missing id, in the form.
          form.definition.steps.forEach((step, i) =>
            step.headers.forEach((header, h) => {
              if (!header.isSecret) return
              const path = `definition.steps.${i}.headers.${h}` as const
              resetField(`${path}.value`, { defaultValue: '' })
              // Not an input, so resetField would skip it.
              setValue(`${path}.secretId`, saved.definition.steps[i]?.headers[h]?.secretId ?? null)
            }),
          )
        },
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
      <BackLink to={`/projects/${data.projectId}?tab=scenarios`}>Scenarios</BackLink>
      {/* The title on the screen is an input, which is no heading for a screen reader. */}
      <h1 className="sr-only">Scenario {data.name}</h1>
      {/* Sticky under the app header: Save and Start stay in reach however long the scenario gets. */}
      <div className="sticky top-14 z-30 -mx-6 flex flex-wrap items-start justify-between gap-4 bg-paper px-6 py-3">
        <div className="min-w-64 flex-1">
          <input
            aria-label="Scenario name"
            className={`-mx-2 block w-full rounded-lg border border-transparent bg-transparent px-2 py-0.5 outline-none transition-colors hover:border-rule focus:border-signal focus:bg-surface focus:ring-4 focus:ring-signal/15 ${pageTitleClass}`}
            aria-invalid={!!errors.name}
            {...register('name')}
          />
          {errors.name ? <FieldMessage>{errors.name.message}</FieldMessage> : null}
          <p className="mt-1 flex items-center gap-2 text-xs text-muted">
            <span>Version {data.version}</span>
            {formState.isDirty ? (
              <span className="inline-flex animate-fade items-center gap-1.5 font-medium text-warn">
                <span aria-hidden className="h-1.5 w-1.5 rounded-full bg-warn" />
                Unsaved changes
              </span>
            ) : null}
          </p>
        </div>
        <div className="flex gap-2 pt-1">
          <Button
            variant="signal"
            disabled={start.isPending || formState.isDirty || target?.status !== 'Verified'}
            title={formState.isDirty ? 'Save your changes first: a run uses the saved scenario.' : target?.status !== 'Verified' ? 'Verify the target first.' : undefined}
            onClick={() => start.mutate(null, { onSuccess: (run) => navigate(`/runs/${run.id}`, { viewTransition: true }) })}
          >
            <PlayIcon />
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
            className="cursor-pointer font-medium underline underline-offset-2"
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
        <SectionTitle title="Target" />
        <div className="flex flex-wrap items-center gap-3">
          <select aria-label="Target" className={`${inputClass} max-w-md font-mono`} {...register('targetId')}>
            {targets.data?.map((t) => <option key={t.id} value={t.id}>{t.origin}</option>)}
          </select>
          {target ? <TargetStatusBadge status={target.status} /> : null}
          {target && target.status !== 'Verified' ? <Link className={`text-sm ${textLinkClass}`} to={`/targets/${target.id}`} viewTransition>Verify it before running</Link> : null}
        </div>
        {errors.targetId ? <FieldMessage>{errors.targetId.message}</FieldMessage> : null}
      </Card>

      <Card className="space-y-4">
        <SectionTitle title="Steps" hint={open ? 'Each new user goes through them once, in order.' : 'Each virtual user repeats them in order.'}>
          <Button variant="secondary" disabled={steps.fields.length >= 10} onClick={() => steps.append(newStep())}><PlusIcon />Add step</Button>
        </SectionTitle>
        <ArrayError errors={errors.definition?.steps} />
        <ol className="space-y-3">
          {steps.fields.map((field, index) => (
            <StepEditor
              key={field.id}
              index={index}
              count={steps.fields.length}
              control={control}
              register={register}
              setValue={setValue}
              errors={errors}
              onMove={(to) => steps.move(index, to)}
              onRemove={() => steps.remove(index)}
            />
          ))}
        </ol>
      </Card>

      <Card className="space-y-4">
        <SectionTitle title="Load profile" hint="The load ramps linearly from one stage's level to the next.">
          <Button variant="secondary" disabled={stages.fields.length >= 10} onClick={() => stages.append(newStage(watchedStages?.at(-1)))}><PlusIcon />Add stage</Button>
        </SectionTitle>
        <fieldset className="grid gap-3 md:grid-cols-2">
          <legend className="sr-only">Load model</legend>
          <LoadModelOption value="Closed" title="Fixed number of users" register={register}>
            Every virtual user waits for its answer before the next request, so a slow target gets fewer requests.
          </LoadModelOption>
          <LoadModelOption value="Open" title="Fixed arrival rate" register={register}>
            New users keep arriving, however slow the target is, like real traffic. Waiting counts as latency.
          </LoadModelOption>
        </fieldset>
        <LoadProfileChart stages={watchedStages ?? []} model={loadModel} cap={open ? maxArrivalsPerSecond(steps.fields.length) : CAPS.maxVirtualUsers} />
        <ArrayError errors={errors.definition?.stages} />
        <table className="w-full text-sm">
          <thead className="text-left text-xs text-muted">
            <tr><th className="w-14 pb-2 font-medium">Stage</th><th className="pb-2 font-medium">Duration (s)</th><th className="pb-2 pl-3 font-medium">{open ? 'Ramp to new users per second' : 'Ramp to virtual users'}</th><th><span className="sr-only">Actions</span></th></tr>
          </thead>
          <tbody>
            {stages.fields.map((field, index) => (
              <tr key={field.id} className="animate-rise align-top">
                <td className="py-1.5 pr-3"><StepNumber n={index + 1} /></td>
                <td className="py-1.5">
                  <input type="number" aria-label={`Stage ${index + 1} duration`} className={`${inputClass} tabular-nums`} aria-invalid={!!errors.definition?.stages?.[index]?.durationSeconds} {...register(`definition.stages.${index}.durationSeconds`, { valueAsNumber: true })} />
                  <FieldError message={errors.definition?.stages?.[index]?.durationSeconds?.message} />
                </td>
                <td className="py-1.5 pl-3">
                  {/* Keyed: these are two different fields, not one input that changes its name. */}
                  <input
                    key={loadModel}
                    type="number"
                    aria-label={`Stage ${index + 1} ${open ? 'new users per second' : 'virtual users'}`}
                    className={`${inputClass} tabular-nums`}
                    aria-invalid={!!errors.definition?.stages?.[index]?.[stageTarget]}
                    {...register(`definition.stages.${index}.${stageTarget}`, { valueAsNumber: true })}
                  />
                  <FieldError message={errors.definition?.stages?.[index]?.[stageTarget]?.message} />
                </td>
                <td className="py-1.5 pl-2 text-right">
                  <Button variant="ghost" disabled={stages.fields.length <= 1} onClick={() => stages.remove(index)} aria-label={`Remove stage ${index + 1}`}><TrashIcon /><span className="max-sm:sr-only">Remove</span></Button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </Card>

      <Card className="space-y-4">
        <SectionTitle title="Pass/fail thresholds and requests" hint="For the whole run; a step can have its own limits above. Leave a threshold empty to not check it." />
        <div className="grid grid-cols-2 gap-4 md:grid-cols-4">
          <Field label="p95 latency (ms)" error={errors.definition?.thresholds?.p95LatencyMs?.message}>
            <input inputMode="decimal" className={`${inputClass} tabular-nums`} {...register('definition.thresholds.p95LatencyMs')} />
          </Field>
          <Field label="p99 latency (ms)" error={errors.definition?.thresholds?.p99LatencyMs?.message}>
            <input inputMode="decimal" className={`${inputClass} tabular-nums`} {...register('definition.thresholds.p99LatencyMs')} />
          </Field>
          <Field label="Max error rate (%)" error={errors.definition?.thresholds?.maxErrorRatePercent?.message}>
            <input inputMode="decimal" className={`${inputClass} tabular-nums`} {...register('definition.thresholds.maxErrorRatePercent')} />
          </Field>
          <Field label="Request timeout (s)" error={errors.definition?.requestTimeoutSeconds?.message}>
            <input type="number" className={`${inputClass} tabular-nums`} {...register('definition.requestTimeoutSeconds', { valueAsNumber: true })} />
          </Field>
        </div>
        <label className="flex cursor-pointer items-start gap-3 text-sm">
          <input type="checkbox" className="mt-0.5 accent-ink" {...register('definition.http2')} />
          <span>
            <span className="block font-medium text-ink">Send over HTTP/2</span>
            <span className="mt-0.5 block text-xs text-muted">Virtual users share connections. The run stops if the target only speaks HTTP/1.1.</span>
          </span>
        </label>
      </Card>

      <ScenarioTrend scenarioId={id} p95LimitMs={data.definition.thresholds?.p95LatencyMs ?? null} />

      <details className="group rounded-xl border border-rule bg-surface text-sm">
        <summary className="flex cursor-pointer items-center gap-2 rounded-xl px-4 py-3 font-medium text-ink-soft transition-colors select-none hover:text-ink">
          <ChevronDownIcon className="-rotate-90 text-faint transition-transform duration-200 group-open:rotate-0" />
          JSON (saved version, read-only)
        </summary>
        <pre className="mx-4 mb-4 overflow-x-auto rounded-lg bg-[#131b2c] p-4 font-mono text-xs leading-relaxed text-[#e8ecf3]">{JSON.stringify(data.definition, null, 2)}</pre>
      </details>

      <div className="flex flex-wrap items-center justify-between gap-3 border-t border-rule pt-6">
        <p className="text-sm text-muted">Deleting keeps its past runs and their reports.</p>
        <Button
          variant="danger"
          disabled={remove.isPending}
          onClick={() => {
            if (window.confirm(`Delete scenario "${data.name}"?`)) {
              remove.mutate(undefined, { onSuccess: () => navigate(`/projects/${data.projectId}?tab=scenarios`) })
            }
          }}
        >
          <TrashIcon />
          Delete scenario
        </Button>
        {remove.isError ? <div className="basis-full"><Alert>{errorMessage(remove.error)}</Alert></div> : null}
      </div>
    </form>
  )
}

/** A card's heading, an optional one-line hint under it, and its action on the right. */
function SectionTitle({ title, hint, children }: { title: string; hint?: string; children?: ReactNode }) {
  return (
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <h2 className="text-[15px] font-semibold text-ink">{title}</h2>
        {hint ? <p className="mt-0.5 text-xs text-muted">{hint}</p> : null}
      </div>
      {children}
    </div>
  )
}

function LoadModelOption({ value, title, register, children }: { value: LoadModel; title: string; register: UseFormRegister<ScenarioForm>; children: ReactNode }) {
  return (
    <label className="flex cursor-pointer items-start gap-3 rounded-xl border border-rule p-4 transition-colors has-checked:border-ink has-checked:bg-paper/60">
      <input type="radio" value={value} className="mt-0.5 accent-ink" {...register('definition.loadModel')} />
      <span>
        <span className="block text-sm font-medium text-ink">{title}</span>
        <span className="mt-0.5 block text-xs text-muted">{children}</span>
      </span>
    </label>
  )
}

/** Steps and stages are sequences, so they carry their position. */
function StepNumber({ n }: { n: number }) {
  return <span className="grid h-7 w-7 place-items-center rounded-full bg-ink/[0.07] text-xs font-semibold text-ink-soft tabular-nums">{n}</span>
}

function FieldError({ message }: { message?: string }) {
  return message ? <FieldMessage>{message}</FieldMessage> : null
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
  setValue: UseFormSetValue<ScenarioForm>
  errors: FieldErrors<ScenarioForm>
  onMove: (to: number) => void
  onRemove: () => void
}

function StepEditor({ index, count, control, register, setValue, errors, onMove, onRemove }: StepEditorProps) {
  const headers = useFieldArray({ control, name: `definition.steps.${index}.headers` })
  const extract = useFieldArray({ control, name: `definition.steps.${index}.extract` })
  const method = useWatch({ control, name: `definition.steps.${index}.method` })
  const e = errors.definition?.steps?.[index]

  return (
    <li className="animate-rise">
      <fieldset className="rounded-xl border border-rule bg-paper/40 p-4 transition-colors focus-within:border-faint/70 sm:p-5">
        <legend className="sr-only">Step {index + 1}</legend>
        <div className="mb-4 flex items-center justify-between gap-3">
          <span aria-hidden className="flex items-center gap-2.5 text-sm font-medium whitespace-nowrap text-ink-soft">
            <StepNumber n={index + 1} />
            Step {index + 1}
          </span>
          <div className="flex gap-0.5">
            <Button variant="ghost" className="w-9 px-0" disabled={index === 0} onClick={() => onMove(index - 1)} aria-label={`Move step ${index + 1} up`}><ArrowUpIcon /></Button>
            <Button variant="ghost" className="w-9 px-0" disabled={index === count - 1} onClick={() => onMove(index + 1)} aria-label={`Move step ${index + 1} down`}><ArrowDownIcon /></Button>
            <Button variant="ghost" disabled={count <= 1} onClick={onRemove}><TrashIcon /><span className="max-sm:sr-only">Remove step</span></Button>
          </div>
        </div>
        <div className="grid grid-cols-12 gap-3">
          <Field label="Name" error={e?.name?.message} className="col-span-12 md:col-span-4">
            <input className={inputClass} aria-invalid={!!e?.name} {...register(`definition.steps.${index}.name`)} />
          </Field>
          <Field label="Method" className="col-span-4 md:col-span-2">
            <select className={`${inputClass} font-mono font-semibold`} {...register(`definition.steps.${index}.method`)}>
              {METHODS.map((m) => <option key={m}>{m}</option>)}
            </select>
          </Field>
          <Field label="Path and query" error={e?.path?.message} className="col-span-8 md:col-span-6">
            <input className={`${inputClass} font-mono`} placeholder="/api/products?page=1" aria-invalid={!!e?.path} {...register(`definition.steps.${index}.path`)} />
          </Field>
          <Field label="Expected status" error={e?.expectedStatus?.message} hint="Empty = any 2xx/3xx" className="col-span-6 md:col-span-3">
            <input inputMode="numeric" className={`${inputClass} tabular-nums`} {...register(`definition.steps.${index}.expectedStatus`)} />
          </Field>
          <Field label="Think time (ms)" error={e?.thinkTimeMs?.message} hint="Pause after this step" className="col-span-6 md:col-span-3">
            <input type="number" className={`${inputClass} tabular-nums`} {...register(`definition.steps.${index}.thinkTimeMs`, { valueAsNumber: true })} />
          </Field>
          <Field label="Max p95 (ms)" error={e?.thresholds?.p95LatencyMs?.message} hint="This step only" className="col-span-4 md:col-span-2">
            <input inputMode="decimal" className={`${inputClass} tabular-nums`} aria-invalid={!!e?.thresholds?.p95LatencyMs} {...register(`definition.steps.${index}.thresholds.p95LatencyMs`)} />
          </Field>
          <Field label="Max p99 (ms)" error={e?.thresholds?.p99LatencyMs?.message} hint="This step only" className="col-span-4 md:col-span-2">
            <input inputMode="decimal" className={`${inputClass} tabular-nums`} aria-invalid={!!e?.thresholds?.p99LatencyMs} {...register(`definition.steps.${index}.thresholds.p99LatencyMs`)} />
          </Field>
          <Field label="Max errors (%)" error={e?.thresholds?.maxErrorRatePercent?.message} hint="This step only" className="col-span-4 md:col-span-2">
            <input inputMode="decimal" className={`${inputClass} tabular-nums`} aria-invalid={!!e?.thresholds?.maxErrorRatePercent} {...register(`definition.steps.${index}.thresholds.maxErrorRatePercent`)} />
          </Field>
        </div>

        <div className="mt-4 space-y-2">
          {headers.fields.map((field, h) => (
            <HeaderRow
              key={field.id}
              step={index}
              index={h}
              control={control}
              register={register}
              setValue={setValue}
              errors={e?.headers?.[h]}
              onRemove={() => headers.remove(h)}
            />
          ))}
          <FieldError message={e?.headers?.root?.message ?? e?.headers?.message} />
          <Button variant="ghost" className="-ml-2" disabled={headers.fields.length >= 10} onClick={() => headers.append(newHeader())}><PlusIcon />Header</Button>
        </div>

        {(method !== 'GET' && method !== 'DELETE') || e?.body ? (
          <Field label="Body" error={e?.body?.message} hint="JSON or text, max 16 KB. Set Content-Type in the headers." className="mt-3 animate-rise">
            <textarea rows={4} className={`${inputClass} font-mono`} {...register(`definition.steps.${index}.body`)} />
          </Field>
        ) : null}

        <div className="mt-3 space-y-2">
          {extract.fields.length > 0 ? (
            <p className="text-xs text-muted">
              Taken from this step's response. Later steps use a value as <code className="font-mono">{'{{name}}'}</code> in their path, headers or body.
            </p>
          ) : null}
          {extract.fields.map((field, x) => (
            <ExtractionRow key={field.id} step={index} index={x} control={control} register={register} errors={e?.extract?.[x]} onRemove={() => extract.remove(x)} />
          ))}
          <FieldError message={e?.extract?.root?.message ?? e?.extract?.message} />
          <Button variant="ghost" className="-ml-2" disabled={extract.fields.length >= 5} onClick={() => extract.append(newExtraction())}><PlusIcon />Extract a value</Button>
        </div>
      </fieldset>
    </li>
  )
}

interface ExtractionRowProps {
  step: number
  index: number
  control: Control<ScenarioForm>
  register: UseFormRegister<ScenarioForm>
  errors?: { name?: { message?: string }; expression?: { message?: string } }
  onRemove: () => void
}

/** A value for later steps (F-16): its name, and where in the response it is. */
function ExtractionRow({ step, index, control, register, errors, onRemove }: ExtractionRowProps) {
  const path = `definition.steps.${step}.extract.${index}` as const
  const source = useWatch({ control, name: `${path}.source` })
  const label = `Step ${step + 1} value ${index + 1}`

  return (
    <div className="flex animate-rise flex-wrap items-start gap-2">
      <div className="w-1/4 min-w-28">
        <input aria-label={`${label} name`} placeholder="token" className={`${inputClass} font-mono`} aria-invalid={!!errors?.name} {...register(`${path}.name`)} />
        <FieldError message={errors?.name?.message} />
      </div>
      <div className="w-32 shrink-0">
        <select aria-label={`${label} source`} className={inputClass} {...register(`${path}.source`)}>
          <option value="JsonBody">JSON body</option>
          <option value="Header">Header</option>
        </select>
      </div>
      <div className="min-w-40 flex-1">
        <input
          aria-label={`${label} expression`}
          placeholder={source === 'Header' ? 'X-Request-Id' : 'data.items[0].id'}
          className={`${inputClass} font-mono`}
          aria-invalid={!!errors?.expression}
          {...register(`${path}.expression`)}
        />
        <FieldError message={errors?.expression?.message} />
      </div>
      <Button variant="ghost" onClick={onRemove} aria-label={`Remove value ${index + 1}`}>Remove</Button>
    </div>
  )
}

interface HeaderRowProps {
  step: number
  index: number
  control: Control<ScenarioForm>
  register: UseFormRegister<ScenarioForm>
  setValue: UseFormSetValue<ScenarioForm>
  errors?: { name?: { message?: string }; value?: { message?: string } }
  onRemove: () => void
}

/** Name, value, and whether the value is a secret: stored encrypted and never shown again (F-18). */
function HeaderRow({ step, index, control, register, setValue, errors, onRemove }: HeaderRowProps) {
  const path = `definition.steps.${step}.headers.${index}` as const
  const isSecret = useWatch({ control, name: `${path}.isSecret` })
  const stored = useWatch({ control, name: `${path}.secretId` }) !== null
  const label = `Step ${step + 1} header ${index + 1}`

  return (
    <div className="flex animate-rise flex-wrap items-start gap-2">
      <div className="w-1/3">
        <input aria-label={`${label} name`} placeholder="Header" className={`${inputClass} font-mono`} aria-invalid={!!errors?.name} {...register(`${path}.name`)} />
        <FieldError message={errors?.name?.message} />
      </div>
      <div className="min-w-40 flex-1">
        <input
          aria-label={`${label} value`}
          type={isSecret ? 'password' : 'text'}
          // A target's token is not this site's password: keep password managers from offering or saving one.
          autoComplete={isSecret ? 'new-password' : 'off'}
          placeholder={isSecret && stored ? 'Saved. Type to replace it' : 'Value'}
          className={`${inputClass} font-mono`}
          aria-invalid={!!errors?.value}
          {...register(`${path}.value`)}
        />
        <FieldError message={errors?.value?.message} />
      </div>
      <label className="flex h-9 cursor-pointer items-center gap-1.5 text-sm text-ink-soft" title="Stored encrypted and never shown again">
        <input
          type="checkbox"
          aria-label={`${label} is secret`}
          className="accent-ink"
          {...register(`${path}.isSecret`, {
            // A stored secret can't become readable: unticking it starts over with an empty value.
            onChange: (event: { target: { checked: boolean } }) => {
              if (!event.target.checked && stored) setValue(`${path}.secretId`, null, { shouldDirty: true })
            },
          })}
        />
        Secret
      </label>
      <Button variant="ghost" onClick={onRemove} aria-label={`Remove header ${index + 1}`}>Remove</Button>
    </div>
  )
}
