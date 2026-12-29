// Logs, telemetry and the alerts of scripts/ops/create-alerts.sh (§16.3). The queries come from the same .kql files.
param location string
param tags object
param alertEmail string
param apiAppId string

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-coursesmith-prod'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    features: { enableLogAccessUsingOnlyResourcePermissions: true }
    workspaceCapping: { dailyQuotaGb: json('0.1') }
    publicNetworkAccessForIngestion: 'Enabled'
    publicNetworkAccessForQuery: 'Enabled'
  }
}

// Platform and target apart, so a load test on Slowshop doesn't drown the platform's own telemetry.
resource telemetry 'Microsoft.Insights/components@2020-02-02' = [
  for component in [
    { name: 'appi-coursesmith-prod', tags: null }
    { name: 'appi-slowshop-prod', tags: tags }
  ]: {
    name: component.name
    location: location
    tags: component.tags
    kind: 'web'
    properties: {
      Application_Type: 'web'
      Flow_Type: 'Bluefield'
      Request_Source: 'rest'
      WorkspaceResourceId: logs.id
      IngestionMode: 'LogAnalytics'
      RetentionInDays: 90
      publicNetworkAccessForIngestion: 'Enabled'
      publicNetworkAccessForQuery: 'Enabled'
    }
  }
]

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'ag-breakpoint'
  location: 'Global'
  properties: {
    enabled: true
    groupShortName: 'bp-alerts'
    emailReceivers: [{ name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: false }]
  }
}

// The file without its comments and empty lines, as create-alerts.sh sends it.
func query(file string) string =>
  join(filter(split(file, '\n'), line => !empty(trim(line)) && !startsWith(trim(line), '//')), '\n')

var logAlerts = [
  {
    name: 'alert-agent-offline'
    query: query(loadTextContent('../../docs/kql/agent-offline.kql'))
    every: 'PT5M'
    severity: 2
    description: 'The load agent stopped sending heartbeats (none in the last 5 min). Runbook: docs/runbooks/incident.md#agent-offline'
  }
  {
    name: 'alert-agent-lost'
    query: query(loadTextContent('../../docs/kql/agent-lost.kql'))
    every: 'PT15M'
    severity: 3
    description: 'A run failed because its agent died or restarted. Runbook: docs/runbooks/incident.md#run-lost-its-agent'
  }
]

resource logAlertRules 'Microsoft.Insights/scheduledQueryRules@2021-08-01' = [
  for alert in logAlerts: {
    name: alert.name
    location: location
    properties: {
      description: alert.description
      enabled: true
      severity: alert.severity
      scopes: [telemetry[0].id]
      evaluationFrequency: alert.every
      windowSize: 'PT15M'
      autoMitigate: true
      skipQueryValidation: false
      checkWorkspaceAlertsStorageConfigured: false
      criteria: {
        allOf: [
          {
            query: alert.query
            timeAggregation: 'Count'
            operator: 'GreaterThan'
            threshold: 0
            failingPeriods: { minFailingPeriodsToAlert: 1, numberOfEvaluationPeriods: 1 }
          }
        ]
      }
      actions: { actionGroups: [actionGroup.id] }
    }
  }
]

resource serverErrors 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: 'alert-api-5xx'
  location: 'global'
  properties: {
    description: 'More than 5 server errors in 5 min on the control plane. Runbook: docs/runbooks/incident.md#control-plane-5xx'
    enabled: true
    severity: 2
    scopes: [apiAppId]
    evaluationFrequency: 'PT1M'
    windowSize: 'PT5M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'cond0'
          criterionType: 'StaticThresholdCriterion'
          metricName: 'Http5xx'
          timeAggregation: 'Total'
          operator: 'GreaterThan'
          threshold: 5
        }
      ]
    }
    actions: [{ actionGroupId: actionGroup.id }]
  }
}

// The VM shuts itself down at 23:00 UTC: that silence is planned, so it sends no email.
resource plannedShutdown 'Microsoft.AlertsManagement/actionRules@2021-08-08' = {
  name: 'apr-agent-nightly-shutdown'
  location: 'Global'
  properties: {
    // Brackets and quotes included: that is what the CLI stored.
    description: '[\'Planned: auto-shutdown of vm-bp-agent-01 at 23:00 UTC\']'
    enabled: true
    scopes: [resourceGroup().id]
    conditions: [{ field: 'AlertRuleName', operator: 'Equals', values: ['alert-agent-offline'] }]
    schedule: {
      effectiveFrom: '2026-12-14T00:00:00'
      timeZone: 'UTC'
      recurrences: [{ recurrenceType: 'Daily', startTime: '22:55:00', endTime: '23:20:00' }]
    }
    actions: [{ actionType: 'RemoveAllActionGroups' }]
  }
}
