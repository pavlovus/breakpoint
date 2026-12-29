import { z } from 'zod'
import type { HttpMethod, LoadModel, LoadStage, ScenarioDefinition, ScenarioThresholds } from '../api/types'
import { peakTarget } from './loadProfile'

// Client-side mirror of the server rules (ScenarioValidator, FR-04 AC2) for instant feedback. The server
// stays the source of truth: its field errors are mapped back onto the same form paths.
export const CAPS = { maxVirtualUsers: 200, maxRequestsPerSecond: 300, maxDurationSeconds: 600 } as const
export const METHODS: HttpMethod[] = ['GET', 'POST', 'PUT', 'PATCH', 'DELETE']
const FORBIDDEN_HEADERS = new Set([
  'host', 'content-length', 'connection', 'transfer-encoding', 'keep-alive', 'upgrade', 'te', 'trailer', 'proxy-connection', 'expect',
])
const HEADER_TOKEN = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/

const int = (min: number, max: number, label: string) =>
  z.number({ error: `${label} is required.` }).int(`${label} must be a whole number.`).min(min, `${label} must be at least ${min}.`).max(max, `${label} must be at most ${max}.`)

/** Optional numbers are strings in the form ('' = not set), so an empty input never becomes NaN. */
const optionalNumber = (min: number, max: number, message: string) =>
  z.string().refine((s) => {
    if (s.trim() === '') return true
    const n = Number(s)
    return Number.isFinite(n) && n >= min && n <= max
  }, message)

/** The limits of the run and of a single step are the same three numbers. */
const thresholdsSchema = z.object({
  p95LatencyMs: optionalNumber(0.1, 60_000, 'Between 0 and 60 000 ms.'),
  p99LatencyMs: optionalNumber(0.1, 60_000, 'Between 0 and 60 000 ms.'),
  maxErrorRatePercent: optionalNumber(0, 100, 'Between 0 and 100 %.'),
})

const PLACEHOLDER = /\{\{\s*([A-Za-z_][A-Za-z0-9_]{0,49})\s*\}\}/g
const VARIABLE_NAME = /^[A-Za-z_][A-Za-z0-9_]{0,49}$/
const JSON_PATH = /^(?:[^.[\]]*[^.[\]\s][^.[\]]*|\[\d{1,9}\])(?:\.[^.[\]]*[^.[\]\s][^.[\]]*|\[\d{1,9}\])*$/

/** Same rules as the server's JsonValuePath; a leading "$." is allowed. */
const isJsonPath = (text: string) => JSON_PATH.test(text.replace(/^\$(?:\.|(?=\[))/, ''))

/** Names used as {{name}} in a text (F-16). */
const placeholders = (text: string): string[] => [...text.matchAll(PLACEHOLDER)].map((m) => m[1]!)

export function pathError(template: string): string | undefined {
  // A placeholder stands for an encoded value: check the path as it will look once it is filled in.
  const path = template.replace(PLACEHOLDER, 'x')
  if (!path.startsWith('/')) return 'Path must start with /.'
  if (path.startsWith('//') || path.includes('\\')) return 'Path cannot change the origin (no //host, no backslashes).'
  if (/[\s#]/.test(path) || [...path].some((c) => c.charCodeAt(0) < 32)) return 'No spaces, control characters or #fragment (use %20).'
  return undefined
}

const headerSchema = z.object({
  name: z.string().regex(HEADER_TOKEN, 'Invalid header name.').refine((n) => !FORBIDDEN_HEADERS.has(n.toLowerCase()), 'Set by Breakpoint; cannot be overridden.'),
  value: z.string().max(4096, 'At most 4096 characters.').refine((v) => !/[\r\n]/.test(v), 'No line breaks.'),
  isSecret: z.boolean(),
  /** Set for a stored secret, whose value the API never returns: saving it with an empty value keeps it (ADR-046). */
  secretId: z.string().nullable(),
}).refine((h) => !h.isSecret || h.value !== '' || h.secretId !== null, { message: 'Enter the secret value.', path: ['value'] })

const extractionSchema = z.object({
  name: z.string().regex(VARIABLE_NAME, 'Letters, digits and _ only; not starting with a digit.'),
  source: z.enum(['JsonBody', 'Header']),
  expression: z.string().max(200, 'At most 200 characters.'),
}).superRefine((e, ctx) => {
  if (e.source === 'JsonBody' ? !isJsonPath(e.expression) : !HEADER_TOKEN.test(e.expression)) {
    ctx.addIssue({ code: 'custom', path: ['expression'], message: e.source === 'JsonBody' ? 'Enter a JSON path like data.items[0].id.' : 'Enter the name of a response header.' })
  }
})

const stepSchema = z.object({
  name: z.string().trim().min(1, 'Name is required.').max(100, 'At most 100 characters.'),
  method: z.enum(['GET', 'POST', 'PUT', 'PATCH', 'DELETE']),
  path: z.string().max(2000, 'At most 2000 characters.').superRefine((path, ctx) => {
    const error = pathError(path)
    if (error) ctx.addIssue({ code: 'custom', message: error })
  }),
  headers: z.array(headerSchema).max(10, 'At most 10 headers.').superRefine((headers, ctx) => {
    const seen = new Set<string>()
    headers.forEach((h, i) => {
      const key = h.name.toLowerCase()
      if (seen.has(key)) ctx.addIssue({ code: 'custom', message: 'Duplicate header.', path: [i, 'name'] })
      seen.add(key)
    })
  }),
  body: z.string().refine((b) => new TextEncoder().encode(b).length <= 16 * 1024, 'Body must be at most 16 KB.'),
  expectedStatus: optionalNumber(100, 599, 'Status must be between 100 and 599.'),
  thinkTimeMs: int(0, 10_000, 'Think time'),
  extract: z.array(extractionSchema).max(5, 'At most 5 values.').superRefine((extract, ctx) => {
    extract.forEach((e, i) => {
      if (extract.findIndex((other) => other.name === e.name) < i) ctx.addIssue({ code: 'custom', message: 'Extracted twice in this step.', path: [i, 'name'] })
    })
  }),
  thresholds: thresholdsSchema,
})

/** Every {{name}} must be extracted by an earlier step; its own values don't exist yet when a step is sent. */
function checkPlaceholders(steps: z.infer<typeof stepSchema>[], ctx: z.RefinementCtx) {
  const known = new Set<string>()
  steps.forEach((step, i) => {
    const check = (text: string, ...path: (string | number)[]) => {
      const unknown = placeholders(text).find((name) => !known.has(name))
      if (unknown) ctx.addIssue({ code: 'custom', message: `{{${unknown}}} is not extracted by an earlier step.`, path: [i, ...path] })
    }
    check(step.path, 'path')
    step.headers.forEach((h, j) => check(h.value, 'headers', j, 'value'))
    check(step.body, 'body')
    step.extract.forEach((e) => known.add(e.name))
  })
}

const stageSchema = z.object({
  durationSeconds: int(1, CAPS.maxDurationSeconds, 'Duration'),
  // checkLoad judges the one the load model uses; the other is hidden, so its error could not be seen.
  targetVirtualUsers: z.number().or(z.nan()),
  targetArrivalsPerSecond: z.number().or(z.nan()),
})

/** Every new user sends each step once, so the requests/s cap limits how many may arrive. */
export const maxArrivalsPerSecond = (stepCount: number): number => Math.floor(CAPS.maxRequestsPerSecond / Math.max(1, stepCount))

export const scenarioFormSchema = z.object({
  name: z.string().trim().min(1, 'Name is required.').max(100, 'At most 100 characters.'),
  targetId: z.string().min(1, 'Choose a target.'),
  definition: z.object({
    loadModel: z.enum(['Closed', 'Open']),
    steps: z.array(stepSchema).min(1, 'Add at least one step.').max(10, 'At most 10 steps.').superRefine(checkPlaceholders),
    stages: z
      .array(stageSchema)
      .min(1, 'Add at least one stage.')
      .max(10, 'At most 10 stages.')
      .superRefine((stages, ctx) => {
        const total = stages.reduce((sum, s) => sum + (Number.isFinite(s.durationSeconds) ? s.durationSeconds : 0), 0)
        if (total > CAPS.maxDurationSeconds) {
          ctx.addIssue({ code: 'custom', message: `Total duration is ${total} s; the maximum is ${CAPS.maxDurationSeconds} s.` })
        }
      }),
    requestTimeoutSeconds: int(1, 30, 'Timeout'),
    http2: z.boolean(),
    thresholds: thresholdsSchema,
  }).superRefine(checkLoad),
})

/** The rules that depend on the load model: which target counts, and what the caps allow for these steps. */
function checkLoad(definition: { loadModel: LoadModel; steps: { thinkTimeMs: number }[]; stages: LoadStage[] }, ctx: z.RefinementCtx) {
  const { loadModel, steps, stages } = definition
  const peak = peakTarget(stages, loadModel)
  const max = maxArrivalsPerSecond(steps.length)
  const [field, rule] = loadModel === 'Closed'
    ? ['targetVirtualUsers', int(0, CAPS.maxVirtualUsers, 'Virtual users')] as const
    : ['targetArrivalsPerSecond', int(0, max, `New users per second (${CAPS.maxRequestsPerSecond} requests/s divided by the number of steps)`)] as const
  stages.forEach((s, i) => {
    const message = rule.safeParse(s[field]).error?.issues[0]?.message
    if (message) ctx.addIssue({ code: 'custom', message, path: ['stages', i, field] })
  })
  if (loadModel === 'Closed') {
    if (peak < 1) ctx.addIssue({ code: 'custom', message: 'At least one stage needs 1 or more virtual users.', path: ['stages'] })
    return
  }
  if (peak < 1) ctx.addIssue({ code: 'custom', message: 'At least one stage needs 1 or more new users per second.', path: ['stages'] })
  // Little's law: that many users would only be thinking. The pause after the last step is skipped.
  const thinkSeconds = steps.slice(0, -1).reduce((sum, s) => sum + s.thinkTimeMs, 0) / 1000
  if (peak * thinkSeconds >= CAPS.maxVirtualUsers) {
    ctx.addIssue({ code: 'custom', message: `${peak} new users per second who think for ${thinkSeconds} s need more than the ${CAPS.maxVirtualUsers} virtual users a run may have. Lower the rate or the think times.`, path: ['stages'] })
  }
}

/** A new stage goes on from the last one. */
export const newStage = (last?: LoadStage): LoadStage => ({ durationSeconds: 30, targetVirtualUsers: last?.targetVirtualUsers ?? 10, targetArrivalsPerSecond: last?.targetArrivalsPerSecond ?? 10 })

export type ScenarioForm = z.infer<typeof scenarioFormSchema>
export type StepForm = ScenarioForm['definition']['steps'][number]

export const newHeader = (): StepForm['headers'][number] => ({ name: '', value: '', isSecret: false, secretId: null })

export const newExtraction = (): StepForm['extract'][number] => ({ name: '', source: 'JsonBody', expression: '' })

export const newStep = (): StepForm => ({ name: 'Home page', method: 'GET', path: '/', headers: [], body: '', expectedStatus: '', thinkTimeMs: 0, extract: [], thresholds: toThresholdsForm(null) })

const fromOptional = (s: string): number | null => (s.trim() === '' ? null : Number(s))
const toOptional = (n: number | null | undefined): string => (n === null || n === undefined ? '' : String(n))

function toThresholdsForm(thresholds: ScenarioThresholds | null | undefined): z.infer<typeof thresholdsSchema> {
  return {
    p95LatencyMs: toOptional(thresholds?.p95LatencyMs),
    p99LatencyMs: toOptional(thresholds?.p99LatencyMs),
    maxErrorRatePercent: toOptional(thresholds?.maxErrorRatePercent),
  }
}

/** Null when nothing is limited. */
function toThresholds(form: z.infer<typeof thresholdsSchema>): ScenarioThresholds | null {
  const p95LatencyMs = fromOptional(form.p95LatencyMs)
  const p99LatencyMs = fromOptional(form.p99LatencyMs)
  const maxErrorRatePercent = fromOptional(form.maxErrorRatePercent)
  return p95LatencyMs === null && p99LatencyMs === null && maxErrorRatePercent === null ? null : { p95LatencyMs, p99LatencyMs, maxErrorRatePercent }
}

export function toForm(name: string, targetId: string, definition: ScenarioDefinition): ScenarioForm {
  return {
    name,
    targetId,
    definition: {
      loadModel: definition.loadModel ?? 'Closed',
      steps: definition.steps.map((s) => ({
        name: s.name,
        method: s.method,
        path: s.path,
        headers: (s.headers ?? []).map((h) => ({ name: h.name, value: h.value, isSecret: h.isSecret ?? false, secretId: h.secretId ?? null })),
        body: s.body ?? '',
        expectedStatus: toOptional(s.expectedStatus),
        thinkTimeMs: s.thinkTimeMs,
        extract: (s.extract ?? []).map((e) => ({ ...e })),
        thresholds: toThresholdsForm(s.thresholds),
      })),
      stages: definition.stages.map((s) => ({ ...s, targetArrivalsPerSecond: s.targetArrivalsPerSecond ?? 0 })),
      requestTimeoutSeconds: definition.requestTimeoutSeconds,
      http2: definition.http2 ?? false,
      thresholds: toThresholdsForm(definition.thresholds),
    },
  }
}

export function toDefinition(form: ScenarioForm): ScenarioDefinition {
  return {
    steps: form.definition.steps.map((s) => ({
      name: s.name.trim(),
      method: s.method,
      path: s.path,
      headers: s.headers.map((h) => (h.isSecret ? h : { name: h.name, value: h.value })),
      body: s.body === '' ? null : s.body,
      expectedStatus: fromOptional(s.expectedStatus),
      thinkTimeMs: s.thinkTimeMs,
      extract: s.extract,
      thresholds: toThresholds(s.thresholds),
    })),
    loadModel: form.definition.loadModel,
    stages: form.definition.stages.map((s) => ({
      durationSeconds: s.durationSeconds,
      // A half-typed value of the load model that is not used must not make the request invalid.
      targetVirtualUsers: Number.isInteger(s.targetVirtualUsers) ? s.targetVirtualUsers : 0,
      targetArrivalsPerSecond: Number.isInteger(s.targetArrivalsPerSecond) ? s.targetArrivalsPerSecond : 0,
    })),
    requestTimeoutSeconds: form.definition.requestTimeoutSeconds,
    http2: form.definition.http2,
    thresholds: toThresholds(form.definition.thresholds),
  }
}

/** A sensible starting point for "New scenario": a short ramp to 10 users, then hold. */
export const defaultDefinition = (): ScenarioDefinition => ({
  steps: [{ name: 'Home page', method: 'GET', path: '/', headers: [], body: null, expectedStatus: null, thinkTimeMs: 500, extract: [] }],
  loadModel: 'Closed',
  stages: [
    { durationSeconds: 30, targetVirtualUsers: 10, targetArrivalsPerSecond: 10 },
    { durationSeconds: 60, targetVirtualUsers: 10, targetArrivalsPerSecond: 10 },
  ],
  requestTimeoutSeconds: 10,
  thresholds: { p95LatencyMs: 500, p99LatencyMs: null, maxErrorRatePercent: 1 },
})

/** "definition.steps[0].path" (server) → "definition.steps.0.path" (react-hook-form). */
export const toFormPath = (serverKey: string): string => serverKey.replace(/\[(\d+)\]/g, '.$1')
