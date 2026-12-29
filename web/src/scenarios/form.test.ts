import { describe, expect, it } from 'vitest'
import type { ScenarioDefinition } from '../api/types'
import { defaultDefinition, newHeader, scenarioFormSchema, toDefinition, toForm, toFormPath, type ScenarioForm } from './form'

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
    form.definition.stages = [{ durationSeconds: 300, targetVirtualUsers: 201 }, { durationSeconds: 301, targetVirtualUsers: 10 }]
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

describe('form ↔ API conversion', () => {
  it('round-trips a definition, mapping empty strings to null', () => {
    const definition: ScenarioDefinition = {
      steps: [
        { name: 'List', method: 'GET', path: '/api/products', headers: [], body: null, expectedStatus: null, thinkTimeMs: 0 },
        { name: 'Order', method: 'POST', path: '/api/orders', headers: [{ name: 'Content-Type', value: 'application/json' }], body: '{}', expectedStatus: 201, thinkTimeMs: 250 },
      ],
      stages: [{ durationSeconds: 60, targetVirtualUsers: 50 }],
      requestTimeoutSeconds: 10,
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

  it('maps server error keys onto form paths', () => {
    expect(toFormPath('definition.steps[2].headers[0].name')).toBe('definition.steps.2.headers.0.name')
    expect(toFormPath('targetId')).toBe('targetId')
  })
})
