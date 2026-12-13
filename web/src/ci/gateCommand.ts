/** The command a pipeline runs (FR-10 AC3); the token belongs in a secret variable, never in the repository. */
export function gateCommand(origin: string): string {
  return `BREAKPOINT_URL=${origin} BREAKPOINT_CI_TOKEN=$(BreakpointCiToken) \\\n  scripts/perf-gate.sh <scenario-id> "$(Build.SourceVersion)"`
}
