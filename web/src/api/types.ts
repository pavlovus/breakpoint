// Mirrors the API's DTOs (Breakpoint.Api Features/*). Hand-written for Phase A; to be generated with
// openapi-typescript from the OpenAPI document (§6.3).

export interface Project {
  id: string
  name: string
  createdAt: string
}

export type TargetStatus = 'Unverified' | 'Verified' | 'Expired'

export type VerificationMethod = 'HttpFile' | 'DnsTxt'

export interface Target {
  id: string
  projectId: string
  origin: string
  status: TargetStatus
  verifiedAt: string | null
  verificationExpiresAt: string | null
  lastVerificationAttemptAt: string | null
  lastVerificationError: string | null
  /** `method`: the one used last. `dnsName` is null when the origin is an IP address. */
  verification: { method: VerificationMethod; fileUrl: string; fileContent: string; dnsName: string | null }
  /** F-14: ARM id of the target's App Insights component, if the owner set one. */
  appInsightsResourceId: string | null
}

export type HttpMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'

/** A secret header arrives with an empty value; `secretId` sent back with an empty value keeps it (ADR-046). */
export interface StepHeader {
  name: string
  value: string
  isSecret?: boolean
  secretId?: string | null
}

export interface ScenarioStep {
  name: string
  method: HttpMethod
  path: string
  headers: StepHeader[]
  body: string | null
  expectedStatus: number | null
  thinkTimeMs: number
  /** Values taken from the response, for {{name}} in later steps. */
  extract: StepExtraction[]
  /** Limits for this step alone, besides those of the whole run. Missing in scenarios saved before they existed. */
  thresholds?: ScenarioThresholds | null
}

export interface StepExtraction {
  name: string
  source: 'JsonBody' | 'Header'
  /** A JSON path like data.items[0].id, or a header name. */
  expression: string
}

/** Closed: a planned number of virtual users. Open: a planned rate of new users, each running the steps once. */
export type LoadModel = 'Closed' | 'Open'

/** The load model decides which target counts. */
export interface LoadStage {
  durationSeconds: number
  targetVirtualUsers: number
  targetArrivalsPerSecond: number
}

export interface ScenarioThresholds {
  p95LatencyMs: number | null
  p99LatencyMs: number | null
  maxErrorRatePercent: number | null
}

export interface ScenarioDefinition {
  steps: ScenarioStep[]
  loadModel: LoadModel
  stages: LoadStage[]
  requestTimeoutSeconds: number
  /** Missing in scenarios saved before the option existed. */
  http2?: boolean
  thresholds: ScenarioThresholds | null
}

export interface ScenarioSummary {
  id: string
  name: string
  targetId: string
  targetOrigin: string
  version: number
  updatedAt: string
}

export interface Scenario {
  id: string
  projectId: string
  targetId: string
  name: string
  version: number
  createdAt: string
  updatedAt: string
  totalDurationSeconds: number
  peakVirtualUsers: number
  /** Open model only; peakVirtualUsers is then 0. */
  peakArrivalsPerSecond: number | null
  definition: ScenarioDefinition
}

export type RunStatus = 'Queued' | 'Assigned' | 'Running' | 'Completed' | 'Failed' | 'Cancelled' | 'TimedOut'

export type RunVerdict = 'Passed' | 'Failed' | 'Inconclusive'

/** F-21: one completed run in its scenario's trend. */
export interface TrendPoint {
  runId: string
  label: string | null
  queuedAt: string
  verdict: RunVerdict | null
  isBaseline: boolean
  agentSaturated: boolean
  peakVirtualUsers: number
  /** Open model only; peakVirtualUsers is then 0. */
  peakArrivalsPerSecond: number | null
  p95Ms: number
  requestsPerSecond: number
  errorRatePercent: number
}

export interface Run {
  id: string
  projectId: string
  scenarioId: string | null
  scenarioName: string
  targetOrigin: string
  status: RunStatus
  cancelRequested: boolean
  trigger: 'Manual' | 'CI'
  label: string | null
  queuedAt: string
  startedAt: string | null
  endedAt: string | null
  plannedDurationSeconds: number
  peakVirtualUsers: number
  /** Open model only; peakVirtualUsers is then 0. */
  peakArrivalsPerSecond: number | null
  failureReason: 'AgentDidNotStart' | 'AgentLost' | 'AgentError' | null
  error: string | null
  agentSaturated: boolean
  verdict: RunVerdict | null
  /** The reference its scenario's later runs are compared with (FR-09). */
  isBaseline: boolean
}

export interface RunPage {
  items: Run[]
  page: number
  pageSize: number
  total: number
}

/** One second of a run (whole scenario); latencies in ms. Same shape over REST and live. */
export interface RunPoint {
  second: number
  activeVirtualUsers: number
  requests: number
  errors: number
  errorRatePercent: number
  p50Ms: number
  p95Ms: number
  p99Ms: number
  maxMs: number
}

/** One step during one second, live only. */
export interface StepPoint {
  stepIndex: number
  requests: number
  p95Ms: number
}

export interface ReportStats {
  requests: number
  successes: number
  httpErrors: number
  timeouts: number
  connectionErrors: number
  bodyTooLarge: number
  extractionErrors: number
  errors: number
  errorRatePercent: number
  seconds: number
  averageRequestsPerSecond: number
  maxRequestsPerSecond: number
  peakVirtualUsers: number
  p50Ms: number
  p90Ms: number
  p95Ms: number
  p99Ms: number
  maxMs: number
  statusCodes: Record<string, number>
}

export interface ReportWindow {
  startSecond: number
  seconds: number
  averageVirtualUsers: number
  requestsPerSecond: number
  errorRatePercent: number
  p95Ms: number
  p99Ms: number
  topError: string | null
  meetsThresholds: boolean | null
  /** Open model only: planned new users per second. */
  arrivalsPerSecond: number | null
}

export interface RunReport {
  runId: string
  status: RunStatus
  verdict: RunVerdict | null
  agentSaturated: boolean
  computedAt: string
  summary: {
    sentence: string
    hasThresholds: boolean
    overall: ReportStats
    steps: { stepIndex: number; name: string; method: string; path: string; stats: ReportStats }[]
    errors: {
      stepIndex: number
      stepName: string
      kind: 'HttpError' | 'Timeout' | 'ConnectionError' | 'ExtractionError'
      statusCode: number | null
      count: number
      firstSecond: number
      description: string
    }[]
    checks: {
      metric: 'P95LatencyMs' | 'P99LatencyMs' | 'ErrorRatePercent'
      limit: number
      measured: number
      passed: boolean
      /** Missing or null: a limit of the whole run. */
      stepIndex?: number | null
      stepName?: string | null
      /** The step never sent a request, so its limit counts as missed. */
      noData?: boolean
    }[]
    windows: ReportWindow[]
    capacityPoint: ReportWindow | null
    firstBreach: ReportWindow | null
    saturation: {
      plateauRequestsPerSecond: number
      fromVirtualUsers: number
      toVirtualUsers: number
      fromSecond: number
      atRateCap: boolean
      rateCap: number
    } | null
    loadModel: LoadModel
    arrivals: { planned: number; served: number } | null
  }
}

/** A project's CI token (FR-10 AC1). The token itself is only in {@link CiTokenCreated}, once. */
export interface CiToken {
  id: string
  projectId: string
  name: string
  /** The 12 hex characters after "bp_": how tokens are told apart; not secret. */
  prefix: string
  createdAt: string
  lastUsedAt: string | null
  revokedAt: string | null
}

export interface CiTokenCreated {
  ciToken: CiToken
  token: string
}

export type ComparedMetric = 'P50Ms' | 'P95Ms' | 'P99Ms' | 'RequestsPerSecond' | 'ErrorRatePercent'

/** One metric, baseline vs compared run; `changePercent` is null when the baseline value is 0. */
export interface MetricChange {
  metric: ComparedMetric
  baseline: number
  current: number
  changePercent: number | null
  regression: boolean
  improvement: boolean
}

export interface StepChange {
  name: string
  inBaseline: boolean
  inCurrent: boolean
  changes: MetricChange[] | null
}

export interface ComparedRun {
  id: string
  scenarioName: string
  label: string | null
  queuedAt: string
  status: RunStatus
  verdict: RunVerdict | null
  isBaseline: boolean
  peakVirtualUsers: number
  /** Open model only; peakVirtualUsers is then 0. */
  peakArrivalsPerSecond: number | null
  requests: number
  sentence: string
}

/** GET /api/runs/{baseline}/compare/{current} (FR-09 AC2). */
export interface RunComparison {
  baseline: ComparedRun
  current: ComparedRun
  sameScenario: boolean
  hasRegression: boolean
  overall: MetricChange[]
  steps: StepChange[]
}

/** F-15: the answer to creating a share link; the token is shown this once. */
export interface ShareLinkCreated {
  token: string
  url: string
  createdAt: string
}

/** F-15: what anyone with the link sees (ADR-041): an allow-list, nothing of the scenario but its name and thresholds. */
export interface SharedRun {
  scenarioName: string
  targetOrigin: string
  label: string | null
  status: RunStatus
  verdict: RunVerdict | null
  queuedAt: string
  startedAt: string | null
  endedAt: string | null
  plannedDurationSeconds: number
  peakVirtualUsers: number
  /** Open model only; peakVirtualUsers is then 0. */
  peakArrivalsPerSecond: number | null
  thresholds: ScenarioThresholds | null
  /** Null while the run is active. */
  report: RunReport | null
  series: RunPoint[]
}

/** GET /api/admin/agents (FR-11). Live numbers come from the last heartbeat; null when there was none. */
export interface Agent {
  id: string
  name: string
  region: string | null
  isEnabled: boolean
  online: boolean
  lastHeartbeatAt: string | null
  version: string | null
  cpuPercent: number | null
  memoryMb: number | null
  openSockets: number | null
  currentRunId: string | null
}

/** The answer to registering an agent or rotating its secret; the secret is shown this once. */
export interface AgentCredentials {
  agent: Agent
  secret: string
  envFile: string
  authorizationHeader: string
}

export interface AuditEntry {
  id: string
  at: string
  /** Null when the platform itself acted (an agent reported the end of a run). */
  userId: string | null
  action: string
  entityType: string
  entityId: string
  /** A JSON object. */
  details: string
}

export interface AuditPage {
  items: AuditEntry[]
  page: number
  pageSize: number
  total: number
}
