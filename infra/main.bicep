targetScope = 'resourceGroup'
@description('Azure region for CSP Commerce Hub')
param location string = resourceGroup().location
@description('Deployment environment')
@allowed(['dev','test','prod'])
param environment string = 'dev'
@description('Globally unique suffix for resource names')
param uniqueSuffix string = uniqueString(subscription().id, resourceGroup().id)
var prefix = 'cspch-${environment}'
resource log 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${prefix}-${uniqueSuffix}'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}
resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'acrcspch${environment}${uniqueSuffix}'
  location: location
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}
resource env 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${prefix}'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: log.properties.customerId
        sharedKey: log.listKeys().primarySharedKey
      }
    }
  }
}
resource kv 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-${prefix}-${take(uniqueSuffix, 8)}'
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    publicNetworkAccess: 'Enabled'
    accessPolicies: []
  }
}
output registryName string = acr.name
output registryLoginServer string = acr.properties.loginServer
output containerAppsEnvironmentId string = env.id
output keyVaultName string = kv.name
