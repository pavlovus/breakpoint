// Mirrors the API's DTOs (Breakpoint.Api Features/*). Hand-written for Phase A; to be generated with
// openapi-typescript from the OpenAPI document (§6.3).

export interface Project {
  id: string
  name: string
  createdAt: string
}

export type TargetStatus = 'Unverified' | 'Verified' | 'Expired'

export interface Target {
  id: string
  projectId: string
  origin: string
  status: TargetStatus
  verifiedAt: string | null
  verificationExpiresAt: string | null
  lastVerificationAttemptAt: string | null
  lastVerificationError: string | null
  verification: { fileUrl: string; fileContent: string }
}

export type HttpMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE'

export interface ScenarioStep {
  name: string
  method: HttpMethod
  path: string
  headers: { name: string; value: string }[]
  body: string | null
  expectedStatus: number | null
  thinkTimeMs: number
}

export interface LoadStage {
  durationSeconds: number
  targetVirtualUsers: number
}

export interface ScenarioThresholds {
  p95LatencyMs: number | null
  p99LatencyMs: number | null
  maxErrorRatePercent: number | null
}

export interface ScenarioDefinition {
  steps: ScenarioStep[]
  stages: LoadStage[]
  requestTimeoutSeconds: number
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
  definition: ScenarioDefinition
}
