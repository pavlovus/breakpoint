import { describe, expect, it } from 'vitest'
import type { ScenarioDefinition } from '../api/types'
import { defaultDefinition, newHeader, newStep, scenarioFormSchema, toDefinition, toForm, toFormPath, type ScenarioForm } from './form'

const valid = (): ScenarioForm => toForm('Browse', 'target-1', defaultDefinition())

function errorPaths(form: ScenarioForm): string[] {
  const result = scenarioFormSchema.safeParse(form)
  return result.success ? [] : result.error.issues.map((i) => i.path.join('.'))
}

describe('scenario form schema', () => {
  it('accepts the default scenario', () => {
    expect(errorPaths(valid())).toEqual([])
  })

  it.each(['api/x', '//evil.example', '/\\evil', '/a b', '/page#top'])('rejects path %s', (path) => {
    const form = valid()
    form.definition.steps[0]!.path = path
    expect(errorPaths(form)).toContain('definition.steps.0.path')
  })

  it('checks the limits of a step like those of the run', () => {
    const form = valid()
    form.definition.steps[0]!.thresholds = { p95LatencyMs: '0', p99LatencyMs: '', maxErrorRatePercent: '0' }
    expect(errorPaths(form)).toEqual(['definition.steps.0.thresholds.p95LatencyMs'])
  })

  it.each(['Host', 'content-length', 'Bad Header'])('rejects header name %s', (name) => {
    const form = valid()
    form.definition.steps[0]!.headers = [{ ...newHeader(), name, value: 'x' }]
    expect(errorPaths(form)).toContain('definition.steps.0.headers.0.name')
  })

  it('rejects duplicate headers regardless of case', () => {
    const form = valid()
    form.definition.steps[0]!.headers = [{ ...newHeader(), name: 'X-A', value: '1' }, { ...newHeader(), name: 'x-a', value: '2' }]
    expect(errorPaths(form)).toContain('definition.steps.0.headers.1.name')
  })

  it('needs a value for a new secret, but not for a stored one', () => {
    const form = valid()
    form.definition.steps[0]!.headers = [
      { name: 'X-New', value: '', isSecret: true, secretId: null },
      { name: 'X-Stored', value: '', isSecret: true, secretId: 'id-1' },
      { name: 'X-Plain', value: '', isSecret: false, secretId: null },
    ]
    expect(errorPaths(form)).toEqual(['definition.steps.0.headers.0.value'])
  })

  it('enforces the 200 VU and 600 s caps', () => {
    const form = valid()
    form.definition.stages = [{ durationSeconds: 300, targetVirtualUsers: 201, targetArrivalsPerSecond: 0 }, { durationSeconds: 301, targetVirtualUsers: 10, targetArrivalsPerSecond: 0 }]
    const paths = errorPaths(form)
    expect(paths).toContain('definition.stages.0.targetVirtualUsers')
    expect(paths).toContain('definition.stages')
  })

  it('treats an empty number input (NaN) as a field error', () => {
    const form = valid()
    form.definition.stages[0]!.durationSeconds = Number.NaN
    expect(errorPaths(form)).toContain('definition.stages.0.durationSeconds')
  })

  it('allows empty optional thresholds but not nonsense', () => {
    const form = valid()
    form.definition.thresholds = { p95LatencyMs: '', p99LatencyMs: 'abc', maxErrorRatePercent: '101' }
    expect(errorPaths(form)).toEqual(['definition.thresholds.p99LatencyMs', 'definition.thresholds.maxErrorRatePercent'])
  })
})

describe('open load model', () => {
  const open = (arrivals: number, steps: number, thinkTimeMs = 0): ScenarioForm => {
    const form = valid()
    form.definition.loadModel = 'Open'
    form.definition.steps = Array.from({ length: steps }, () => ({ ...newStep(), thinkTimeMs }))
    form.definition.stages = [{ durationSeconds: 60, targetVirtualUsers: 0, targetArrivalsPerSecond: arrivals }]
    return form
  }

  it('divides the requests/s cap by the number of steps', () => {
    expect(errorPaths(open(150, 2))).toEqual([])
    expect(errorPaths(open(151, 2))).toEqual(['definition.stages.0.targetArrivalsPerSecond'])
  })

  it('needs arrivals, not virtual users', () => {
    expect(errorPaths(open(0, 1))).toEqual(['definition.stages'])
  })

  it('ignores the target of the other model, also when it was left empty', () => {
    const form = open(5, 1)
    form.definition.stages[0]!.targetVirtualUsers = Number.NaN
    expect(errorPaths(form)).toEqual([])
    expect(toDefinition(form).stages).toEqual([{ durationSeconds: 60, targetVirtualUsers: 0, targetArrivalsPerSecond: 5 }])
    form.definition.stages[0]!.targetArrivalsPerSecond = Number.NaN
    expect(errorPaths(form)).toContain('definition.stages.0.targetArrivalsPerSecond')
  })

  it('refuses users that would only be thinking', () => {
    expect(errorPaths(open(39, 2, 5_000))).toEqual([])
    expect(errorPaths(open(40, 2, 5_000))).toEqual(['definition.stages'])
  })
})

describe('extracted values', () => {
  const twoSteps = (): ScenarioForm => {
    const form = valid()
    form.definition.steps = [
      { ...newStep(), extract: [{ name: 'token', source: 'JsonBody', expression: 'data.token' }] },
      { ...newStep(), method: 'POST', path: '/me/{{token}}', headers: [{ ...newHeader(), name: 'Authorization', value: 'Bearer {{ token }}' }], body: '{"t":"{{token}}"}' },
    ]
    return form
  }

  it('can be used by later steps', () => {
    expect(errorPaths(twoSteps())).toEqual([])
  })

  it('cannot be used by the step itself or an earlier one', () => {
    const form = twoSteps()
    form.definition.steps.reverse()
    expect(errorPaths(form)).toEqual(['definition.steps.0.path', 'definition.steps.0.headers.0.value', 'definition.steps.0.body'])
  })

  it.each(['token', '$.token', 'data.items[0].id', '[0].id', '$[0][1]', 'data.access-token'])('accepts JSON path %s', (expression) => {
    const form = twoSteps()
    form.definition.steps[0]!.extract[0]!.expression = expression
    expect(errorPaths(form)).toEqual([])
  })

  // Same list as the server's JsonValuePath tests.
  it.each(['', ' ', '$.', 'a.', '.a', 'a..b', 'a[', 'a[]', 'a[-1]', 'a[*]', 'a[0]b', 'a]'])('rejects JSON path "%s"', (expression) => {
    const form = twoSteps()
    form.definition.steps[0]!.extract[0]!.expression = expression
    expect(errorPaths(form)).toEqual(['definition.steps.0.extract.0.expression'])
  })

  it('rejects bad names, duplicates and bad header names', () => {
    const form = twoSteps()
    form.definition.steps[0]!.extract = [
      { name: 'token', source: 'Header', expression: 'X Bad' },
      { name: 'token', source: 'Header', expression: 'X-Ok' },
      { name: '1a', source: 'Header', expression: 'X-Ok' },
    ]
    expect(errorPaths(form).sort()).toEqual(['definition.steps.0.extract.0.expression', 'definition.steps.0.extract.1.name', 'definition.steps.0.extract.2.name'])
  })
})

describe('form ↔ API conversion', () => {
  it('round-trips a definition, mapping empty strings to null', () => {
    const definition: ScenarioDefinition = {
      steps: [
        { name: 'List', method: 'GET', path: '/api/products', headers: [], body: null, expectedStatus: null, thinkTimeMs: 0, extract: [{ name: 'id', source: 'JsonBody', expression: 'items[0].id' }], thresholds: { p95LatencyMs: 200.5, p99LatencyMs: null, maxErrorRatePercent: 0 } },
        { name: 'Order', method: 'POST', path: '/api/orders', headers: [{ name: 'Content-Type', value: 'application/json' }], body: '{}', expectedStatus: 201, thinkTimeMs: 250, extract: [], thresholds: null },
      ],
      loadModel: 'Open',
      stages: [{ durationSeconds: 60, targetVirtualUsers: 50, targetArrivalsPerSecond: 5 }],
      requestTimeoutSeconds: 10,
      http2: true,
      thresholds: { p95LatencyMs: 500, p99LatencyMs: null, maxErrorRatePercent: 1 },
    }

    const form = toForm('S', 't', definition)

    expect(form.definition.steps[0]!.expectedStatus).toBe('')
    expect(form.definition.thresholds.p99LatencyMs).toBe('')
    expect(toDefinition(form)).toEqual(definition)
  })

  it('sends a stored secret back by its id, and a normal header without secret fields', () => {
    const definition = defaultDefinition()
    definition.steps[0]!.headers = [
      { name: 'Authorization', value: '', isSecret: true, secretId: 'id-1' },
      { name: 'Accept', value: 'text/html' },
    ]
    expect(toDefinition(toForm('S', 't', definition)).steps[0]!.headers).toEqual(definition.steps[0]!.headers)
  })

  it('sends no thresholds object when every threshold is empty', () => {
    const form = valid()
    form.definition.thresholds = { p95LatencyMs: '', p99LatencyMs: '', maxErrorRatePercent: '' }
    expect(toDefinition(form).thresholds).toBeNull()
  })

  it('opens a scenario saved before steps had limits', () => {
    const definition = defaultDefinition()
    delete definition.steps[0]!.thresholds
    const form = toForm('S', 't', definition)
    expect(errorPaths(form)).toEqual([])
    expect(toDefinition(form).steps[0]!.thresholds).toBeNull()
  })

  it('maps server error keys onto form paths', () => {
    expect(toFormPath('definition.steps[2].headers[0].name')).toBe('definition.steps.2.headers.0.name')
    expect(toFormPath('targetId')).toBe('targetId')
  })
})
