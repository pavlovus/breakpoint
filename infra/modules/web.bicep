// Two App Service plans, so that load on Slowshop never slows the control plane (ADR-024), their apps and access rights.
param location string
param tags object
param keyVaultName string
param storageAccountName string
param ownerObjectId string
param pipelinePrincipalId string

var sites = [
  { app: 'app-breakpoint-pv7002', plan: 'asp-coursesmith-prod', dll: 'Breakpoint.Api.dll', webSockets: true, planTags: null, telemetry: 'appi-coursesmith-prod' }
  { app: 'app-slowshop-pv7002', plan: 'asp-slowshop-prod', dll: 'Slowshop.Api.dll', webSockets: false, planTags: tags, telemetry: 'appi-slowshop-prod' }
]

resource plans 'Microsoft.Web/serverfarms@2023-12-01' = [
  for site in sites: {
    name: site.plan
    location: location
    tags: site.planTags
    kind: 'linux'
    sku: { name: 'B1', tier: 'Basic', size: 'B1', family: 'B', capacity: 1 }
    properties: { reserved: true, zoneRedundant: false, perSiteScaling: false }
  }
]

resource apps 'Microsoft.Web/sites@2023-12-01' = [
  for (site, i) in sites: {
    name: site.app
    location: location
    // The hidden tag is how the portal finds the app's telemetry.
    tags: union(tags, {
      'hidden-link: /app-insights-resource-id': '${resourceGroup().id}/providers/microsoft.insights/components/${site.telemetry}'
    })
    kind: 'app,linux'
    identity: { type: 'SystemAssigned' }
    properties: {
      serverFarmId: plans[i].id
      httpsOnly: true
    }
  }
]

// A resource of its own: what-if can't compare settings given inside the site.
resource siteConfig 'Microsoft.Web/sites/config@2023-12-01' = [
  for (site, i) in sites: {
    parent: apps[i]
    name: 'web'
    properties: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      appCommandLine: 'dotnet ${site.dll}'
      alwaysOn: true
      http20Enabled: true
      webSocketsEnabled: site.webSockets
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      // Not /health/ready: a probe every minute would keep the free databases awake (ADR-031).
      healthCheckPath: '/health/live'
    }
  }
]

// Deployments use the pipeline's identity; there are no publishing passwords.
resource noFtpPassword 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2023-12-01' = [
  for (site, i) in sites: { parent: apps[i], name: 'ftp', properties: { allow: false } }
]

resource noScmPassword 'Microsoft.Web/sites/basicPublishingCredentialsPolicies@2023-12-01' = [
  for (site, i) in sites: { parent: apps[i], name: 'scm', properties: { allow: false } }
]

resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' existing = { name: keyVaultName }
resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' existing = { name: storageAccountName }

var roles = {
  contributor: 'b24988ac-6180-42a0-ab88-20f7382dd24c'
  secretsUser: '4633458b-17de-408a-b874-0445c86b69e6'
  secretsOfficer: 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
  blobContributor: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
}

// The names (GUIDs) are those of the assignments made by hand: Azure refuses a second one for the same right.
resource appsReadSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for (name, i) in ['04537323-ca4f-4780-9054-7e9fb50ee332', '4d6e9e89-8e7a-455d-8370-17ac818bbfad']: {
    name: name
    scope: keyVault
    properties: {
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.secretsUser)
      principalId: apps[i].identity.principalId
      principalType: 'ServicePrincipal'
    }
  }
]

resource apiUsesBlobs 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: '524eed2d-7047-486c-87ac-e2ad8feb53cc'
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobContributor)
    principalId: apps[0].identity.principalId
    principalType: 'ServicePrincipal'
  }
}

resource ownerManagesSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: '5fed9255-60f8-43d1-b8e6-9359ba7c4218'
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.secretsOfficer)
    principalId: ownerObjectId
    principalType: 'User'
  }
}

resource ownerUsesBlobs 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: '2e2bc1f0-66aa-455d-8c62-c20183b51078'
  scope: storage
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.blobContributor)
    principalId: ownerObjectId
    principalType: 'User'
  }
}

resource pipelineDeploys 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: 'c63842ae-0f80-4e05-b936-054bbb64be5a'
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roles.contributor)
    principalId: pipelinePrincipalId
    principalType: 'ServicePrincipal'
  }
}

output apiAppId string = apps[0].id
