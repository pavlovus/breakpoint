// SQL server with both databases, Key Vault, storage.
param location string
param tags object
param sqlAdminLogin string
param sqlAdminObjectId string
param ownerIpAddress string

resource sql 'Microsoft.Sql/servers@2023-08-01' = {
  name: 'sql-coursesmith-pv7002'
  location: location
  properties: {
    version: '12.0'
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    restrictOutboundNetworkAccess: 'Disabled'
    // Entra only: there is no SQL password anywhere (§13.2).
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      login: sqlAdminLogin
      principalType: 'User'
      sid: sqlAdminObjectId
      tenantId: tenant().tenantId
    }
  }

  // Known compromise (§21.3): any Azure service may connect; Entra authentication still decides who gets in.
  resource azureServices 'firewallRules' = {
    name: 'AllowAzureServices'
    properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
  }

  resource owner 'firewallRules' = {
    name: 'AllowPavloLaptop'
    properties: { startIpAddress: ownerIpAddress, endIpAddress: ownerIpAddress }
  }

  resource databases 'databases' = [
    for name in ['breakpoint', 'slowshop']: {
      name: name
      location: location
      tags: tags
      sku: { name: 'GP_S_Gen5', tier: 'GeneralPurpose', family: 'Gen5', capacity: 2 }
      properties: {
        minCapacity: json('0.5')
        autoPauseDelay: 60
        // Never 'BillOverUsage': that choice can't be undone.
        useFreeLimit: true
        freeLimitExhaustionBehavior: 'AutoPause'
        requestedBackupStorageRedundancy: 'Local'
        collation: 'SQL_Latin1_General_CP1_CI_AS'
        maxSizeBytes: 34359738368
        zoneRedundant: false
      }
    }
  ]
}

resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-coursesmith-pv7002'
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    publicNetworkAccess: 'Enabled'
    enabledForDeployment: false
    enabledForDiskEncryption: false
    enabledForTemplateDeployment: false
    accessPolicies: []
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: 'stcoursesmithpv7002'
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    accessTier: 'Hot'
    allowBlobPublicAccess: false
    allowCrossTenantReplication: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    networkAcls: { bypass: 'None', defaultAction: 'Allow' }
  }

  resource blobs 'blobServices' = {
    name: 'default'
    properties: { deleteRetentionPolicy: { enabled: false, allowPermanentDelete: false } }

    resource dataProtection 'containers' = {
      name: 'dataprotection'
      properties: { publicAccess: 'None', defaultEncryptionScope: '$account-encryption-key', denyEncryptionScopeOverride: false }
    }
  }
}

output keyVaultName string = keyVault.name
output storageAccountName string = storage.name
