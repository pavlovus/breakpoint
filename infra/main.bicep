// The production resource group as code (FULL_CONTEXT §13.3, ADR-062). It mirrors resources that were created by hand
// (ADR-018), so names and odd details (legacy prefix, tags on some resources only) are theirs.
//
// Check for drift, changing nothing:   scripts/ops/infra-what-if.sh
//
// Not in here, on purpose:
// - app settings: Bicep would replace the whole set, secrets references and the pipeline's Demo__Regression included (§13.4);
// - Key Vault secret values and the database users (scripts/sql/grant-managed-identity.sql);
// - the subscription's own "Application Insights Smart Detection" action group.
targetScope = 'resourceGroup'

param location string = 'swedencentral'

@description('Entra administrator of the SQL server: sign-in name and object id.')
param sqlAdminLogin string
param sqlAdminObjectId string

@description('The only address that may open SSH to the agent VM and connect to SQL from outside Azure.')
param ownerIpAddress string

param sshPublicKey string

@description('Gets the alert emails.')
param alertEmail string

@description('Service principal of the Azure DevOps service connection.')
param pipelinePrincipalId string

var tags = { project: 'breakpoint' }

module data 'modules/data.bicep' = {
  name: 'data'
  params: {
    location: location
    tags: tags
    sqlAdminLogin: sqlAdminLogin
    sqlAdminObjectId: sqlAdminObjectId
    ownerIpAddress: ownerIpAddress
  }
}

module web 'modules/web.bicep' = {
  name: 'web'
  params: {
    location: location
    tags: tags
    keyVaultName: data.outputs.keyVaultName
    storageAccountName: data.outputs.storageAccountName
    ownerObjectId: sqlAdminObjectId
    pipelinePrincipalId: pipelinePrincipalId
  }
}

module agent 'modules/agent.bicep' = {
  name: 'agent'
  params: {
    location: location
    tags: tags
    ownerIpAddress: ownerIpAddress
    sshPublicKey: sshPublicKey
  }
}

module monitoring 'modules/monitoring.bicep' = {
  name: 'monitoring'
  params: {
    location: location
    tags: tags
    alertEmail: alertEmail
    apiAppId: web.outputs.apiAppId
  }
}
