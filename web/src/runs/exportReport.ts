import type { Run, RunReport, SharedRun } from '../api/types'
import { formatCount, formatDateTime, formatMs, formatPercent } from '../components/format'
import { formatDuration, peakLoad } from '../scenarios/loadProfile'
import { formatMetric, inconclusiveReason, measured, methodNote, metricLabel, verdictTitle } from './reportText'

/** What the owner's run page and the shared page both have. */
export type ExportedRun = Pick<
  Run & SharedRun,
  'scenarioName' | 'targetOrigin' | 'label' | 'status' | 'queuedAt' | 'startedAt' | 'plannedDurationSeconds' | 'peakVirtualUsers' | 'peakArrivalsPerSecond'
>

/** F-23: the report as Markdown, for an issue, a pull request or a wiki. */
export function reportMarkdown(run: ExportedRun, report: RunReport): string {
  const { summary } = report
  const { overall } = summary
  const verdict = report.verdict ?? 'Inconclusive'
  const blocks = [
    `# ${escape(run.scenarioName)}`,
    `**${verdictTitle[verdict]}.** ${escape(summary.sentence)}`,
  ]
  if (verdict === 'Inconclusive') blocks.push(inconclusiveReason(run.status, report.agentSaturated))

  const facts = [
    `- Target: ${escape(run.targetOrigin)}`,
    `- Ran: ${formatDateTime(run.startedAt ?? run.queuedAt)}, ${formatDuration(run.plannedDurationSeconds)} planned`,
    `- Load: ${peakLoad(run)}`,
  ]
  if (run.label) facts.push(`- Label: ${escape(run.label)}`)
  blocks.push(facts.join('\n'))

  if (summary.checks.length > 0) {
    blocks.push('## Thresholds', table(
      ['Metric', 'Measured', 'Limit', 'Result'],
      summary.checks.map((c) => [
        c.stepName == null ? metricLabel[c.metric] : `${escape(c.stepName)}: ${metricLabel[c.metric]}`,
        measured(c), formatMetric(c.metric, c.limit), c.passed ? 'within' : c.noData ? '**not measured**' : '**over**',
      ]),
    ))
  }

  blocks.push('## Totals', table(
    ['Requests', 'Requests/s (avg / max)', 'Errors', 'p50', 'p95', 'p99', 'Slowest'],
    [[
      formatCount(overall.requests),
      `${formatCount(overall.averageRequestsPerSecond)} / ${formatCount(overall.maxRequestsPerSecond)}`,
      `${formatCount(overall.errors)} (${formatPercent(overall.errorRatePercent)})`,
      formatMs(overall.p50Ms), formatMs(overall.p95Ms), formatMs(overall.p99Ms), formatMs(overall.maxMs),
    ]],
  ))

  if (summary.steps.length > 0) {
    blocks.push('## Steps, slowest first', table(
      ['Step', 'Request', 'Requests', 'Errors', 'p50', 'p95', 'p99'],
      summary.steps.map(({ name, method, path, stats }) => [
        escape(name), escape(`${method} ${path}`), formatCount(stats.requests), formatPercent(stats.errorRatePercent),
        formatMs(stats.p50Ms), formatMs(stats.p95Ms), formatMs(stats.p99Ms),
      ]),
    ))
  }

  blocks.push('## Errors', summary.errors.length === 0 ? 'No errors.' : table(
    ['What', 'Step', 'Count', 'First seen'],
    summary.errors.map((e) => [escape(e.description), escape(e.stepName), formatCount(e.count), `${e.firstSecond} s`]),
  ))
  blocks.push(`_${methodNote(summary)}_`)
  return blocks.join('\n\n') + '\n'
}

/** "breakpoint-checkout-2026-12-29.md" */
export function reportFileName(run: ExportedRun): string {
  // Letters of any script stay; everything a file system could object to becomes a dash.
  const name = run.scenarioName.toLowerCase().replace(/[^\p{L}\p{N}]+/gu, '-').replace(/^-+|-+$/g, '').slice(0, 60)
  return ['breakpoint', name, (run.startedAt ?? run.queuedAt).slice(0, 10)].filter(Boolean).join('-') + '.md'
}

export function downloadText(fileName: string, text: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'text/markdown;charset=utf-8' }))
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  link.click()
  // Not at once: some browsers start reading the blob only after the click handler returns.
  setTimeout(() => URL.revokeObjectURL(url), 10_000)
}

const table = (head: string[], rows: string[][]) =>
  [head, head.map(() => '---'), ...rows].map((cells) => `| ${cells.join(' | ')} |`).join('\n')

/** Names and paths are the user's text: they must neither break a table nor turn into markup, links or mentions. */
const escape = (text: string) => text.replace(/\s+/g, ' ').replace(/[\\`*_{}[\]<>|~#]/g, '\\$&').replace(/@/g, '@\u200b')
