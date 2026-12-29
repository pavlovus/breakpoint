// Names for the API's DTOs. Their shapes come from schema.ts, which is generated from the OpenAPI document
// (`npm run generate:api`, ADR-060); only what the document can't say is written by hand here.
import type { components } from './schema'

type Schemas = components['schemas']

/** For JSON from the server: its serializer writes these members always, though a request may leave them out. */
type Always<T, K extends keyof T = keyof T> = Omit<T, K> & Required<Pick<T, K>>

export type Me = Schemas['MeResponse']
export type Project = Schemas['ProjectResponse']

export type TargetStatus = Schemas['TargetStatus']
export type VerificationMethod = Schemas['VerificationMethod']
export type Target = Schemas['TargetResponse']

/** The API checks the method against this list; its DTO says only "string". */
export type HttpMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'

/**
 * A secret header arrives with an empty value; `secretId` sent back with an empty value keeps it (ADR-046). The flag is
 * left out when false.
 */
export type StepHeader = Omit<Schemas['StepHeader'], 'isSecret'> & { isSecret?: boolean }
export type StepExtraction = Schemas['StepExtraction']
export type ScenarioThresholds = Always<Schemas['ScenarioThresholds']>

export type ScenarioStep = Omit<Always<Schemas['ScenarioStep'], 'name' | 'path' | 'body' | 'expectedStatus' | 'thinkTimeMs' | 'extract'>, 'method' | 'headers' | 'thresholds'> & {
  method: HttpMethod
  headers: StepHeader[]
  /** Limits for this step alone, besides those of the whole run. */
  thresholds?: ScenarioThresholds | null
}

/** Closed: a planned number of virtual users. Open: a planned rate of new users, each running the steps once. */
export type LoadModel = Schemas['LoadModel']

/** The load model decides which target counts. */
export type LoadStage = Schemas['LoadStage']

export type ScenarioDefinition = Omit<Always<Schemas['ScenarioDefinition'], 'loadModel' | 'stages' | 'requestTimeoutSeconds'>, 'steps' | 'thresholds'> & {
  steps: ScenarioStep[]
  thresholds: ScenarioThresholds | null
}

export type ScenarioSummary = Schemas['ScenarioSummary']
export type Scenario = Omit<Schemas['ScenarioResponse'], 'definition'> & { definition: ScenarioDefinition }

export type RunStatus = Schemas['RunStatus']
/** The document adds null to an enum that is nullable somewhere. */
export type RunVerdict = NonNullable<Schemas['RunVerdict']>

/** F-21: one completed run in its scenario's trend. */
export type TrendPoint = Schemas['TrendPoint']
export type Run = Schemas['RunResponse']
export type RunPage = Schemas['RunPage']

/** One second of a run (whole scenario); latencies in ms. Same shape over REST and live. */
export type RunPoint = Schemas['RunPoint']

/** One step during one second. Live only, so it is not in the OpenAPI document: mirrors StepPoint of RunLiveFeed.cs. */
export interface StepPoint {
  stepIndex: number
  requests: number
  p95Ms: number
}

export type ReportStats = Schemas['ReportStats']
export type ReportWindow = Always<Schemas['ReportWindow']>
/** `stepIndex` missing or null: a limit of the whole run. `noData`: the step never sent a request, so its limit is missed. */
export type ReportCheck = Omit<Schemas['ReportCheck'], 'noData'> & { noData?: boolean }

export type RunReport = Omit<Schemas['RunReport'], 'summary'> & {
  summary: Omit<Always<Schemas['RunReportContent']>, 'checks' | 'windows' | 'capacityPoint' | 'firstBreach'> & {
    checks: ReportCheck[]
    windows: ReportWindow[]
    capacityPoint: ReportWindow | null
    firstBreach: ReportWindow | null
  }
}

/** A project's CI token (FR-10 AC1). `prefix` tells tokens apart; the token itself is only in {@link CiTokenCreated}, once. */
export type CiToken = Schemas['CiTokenResponse']
export type CiTokenCreated = Schemas['CiTokenCreatedResponse']

export type ComparedMetric = Schemas['ComparedMetric']
/** One metric, baseline vs compared run; `changePercent` is null when the baseline value is 0. */
export type MetricChange = Schemas['MetricChange']
export type StepChange = Schemas['StepChange']
export type ComparedRun = Schemas['ComparedRun']
/** GET /api/runs/{baseline}/compare/{current} (FR-09 AC2). */
export type RunComparison = Schemas['RunComparisonResponse']

/** F-15: the answer to creating a share link; the token is shown this once. */
export type ShareLinkCreated = Schemas['ShareLinkCreatedResponse']

/** F-15: what anyone with the link sees (ADR-041). `report` is null while the run is active. */
export type SharedRun = Omit<Schemas['SharedRunResponse'], 'thresholds' | 'report'> & {
  thresholds: ScenarioThresholds | null
  report: RunReport | null
}

/** GET /api/admin/agents (FR-11). Live numbers come from the last heartbeat; null when there was none. */
export type Agent = Schemas['AgentResponse']
/** The answer to registering an agent or rotating its secret; the secret is shown this once. */
export type AgentCredentials = Schemas['AgentCredentialsResponse']
export type AdminUser = Schemas['AdminUserResponse']
/** The token of the page /reset-password; shown this once. */
export type PasswordResetLink = Schemas['PasswordResetLinkResponse']

/** `userId` is null when the platform itself acted; `details` is a JSON object. */
export type AuditEntry = Schemas['AuditEntryResponse']
export type AuditPage = Schemas['AuditPage']
