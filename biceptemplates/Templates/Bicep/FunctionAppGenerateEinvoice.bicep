@allowed([
  'DEV'
  'UAT'
  'PRD'
])
param environment string

@description('The name of the function app that you wish to create.')
param appName string = 'func-cil-i100-einvoice-${environment}-01'

@description('Storage Account type')
@allowed([
  'Standard_LRS'
  'Standard_GRS'
  'Standard_RAGRS'
])
param storageAccountType string = 'Standard_LRS'

@description('Location for all resources.')
param location string = resourceGroup().location

@description('The language worker runtime to load in the function app.')
@allowed([
  'node'
  'dotnet'
  'java'
  'dotnet-isolated'
])
param runtime string = 'dotnet-isolated'
param infraResourceGroupName string = 'VDE-ER-Deployments-${environment}-infrastructure'
param appShortName string

var functionAppName = appName
var storageAccountName = '${uniqueString(resourceGroup().id)}azfunctions'
var functionWorkerRuntime = runtime
var appServicePlanPortalName = 'asp-cil-int083-${environment}-${appShortName}-01'

resource appServicePlanPortal 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: appServicePlanPortalName
  location: location
  kind: 'functionapp'
  tags: {
    Owner: 'fspath@hso.com'
  }
  properties: {
    reserved: true
    zoneRedundant: false
  }
  sku: {
    tier: 'FlexConsumption'
    name: 'FC1'
  }
}

resource storageAccount 'Microsoft.Storage/storageAccounts@2022-05-01' = {
  name: storageAccountName
  location: location
  sku: {
    name: storageAccountType
  }
  kind: 'StorageV2'
  properties: {
    supportsHttpsTrafficOnly: true
    defaultToOAuthAuthentication: true
  }
}

// Create a blob container named "function" in the storage account
resource functionBlobContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2022-05-01' = {
  name: '${storageAccount.name}/default/function'
  properties: {
    publicAccess: 'None'
  }
}

// NEU: Notwendige Rollenzuweisung für die Function App auf ihrem eigenen Storage Account
// Diese Rolle wird für die Identity-basierte Verbindung (AzureWebJobsStorage) benötigt.
resource functionStorageRoleAssignment 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(storageAccount.id, functionApp.id, 'Storage Blob Data Owner')
  scope: storageAccount // Gilt für den neu erstellten Storage Account
  properties: {
    // ID der Rolle "Storage Blob Data Owner"
    roleDefinitionId: resourceId('Microsoft.Authorization/roleDefinitions', 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b')
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

//Use existing AppInsights
resource applicationInsights 'Microsoft.Insights/components@2020-02-02' existing ={
    name: '${environment}-VDEAppInsights'
    scope: resourceGroup(infraResourceGroupName)
}

//Use existing StorageAccounts
resource storageAccountInterfaceCache 'Microsoft.Storage/storageAccounts@2022-05-01' existing ={
    name: 'vde${environment}interfacecache'
    scope: resourceGroup(infraResourceGroupName)
}

// Use existing StorageAccounts
resource storageAccountInterface 'Microsoft.Storage/storageAccounts@2022-05-01' existing ={
    name: 'vde${environment}functions'
    scope: resourceGroup(infraResourceGroupName)
}

resource keyVault 'Microsoft.KeyVault/vaults@2022-07-01' existing = {
  name: 'kv-cil-${environment}-02'
  scope: resourceGroup(infraResourceGroupName)
}

var blobServiceUri = storageAccountInterface.properties.primaryEndpoints.blob
var tableStorageInterfacesUri = storageAccountInterface.properties.primaryEndpoints.table
var fileShareServiceUri = storageAccountInterface.properties.primaryEndpoints.file
var tableStorageCacheUri = storageAccountInterfaceCache.properties.primaryEndpoints.table
var deploymentContainerName  = 'function'

//Create the function app
resource functionApp 'Microsoft.Web/sites@2024-04-01' = {
  name: functionAppName
  location: location
  kind: 'functionapp,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: appServicePlanPortal.id
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${storageAccount.properties.primaryEndpoints.blob}${deploymentContainerName}'
          authentication: {type: 'SystemAssignedIdentity'}
        }
      }
      runtime: {
        name: functionWorkerRuntime
        version: '8.0'
      }
      scaleAndConcurrency: {
        maximumInstanceCount: 200 
        instanceMemoryMB: 2048
      }
    }
    siteConfig: {
      appSettings: [
        {
          name: 'AzureWebJobsStorage__accountName'
          value: storageAccount.name
        }
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: applicationInsights.properties.ConnectionString
        }
        {
          name: 'ServiceBusConnectionString'
          value: '@Microsoft.KeyVault(SecretUri=${keyVault.properties.vaultUri}/secrets/ServiceBus-CIL-key-ConnectionString/)' // Hier 'MySecretPassword' durch den tatsächlichen Secret-Namen ersetzen
        }
        {
          name: 'SendEmailServiceBusQueueTrigger'
          value: 'sbq-int083sendemail'
        }
        {
          name: 'EmailStatusMonitorQueueTrigger'
          value: 'sbq-int083emailstatusmonitorqueue'
        }
        {
          name: 'BlobServiceUri'
          value: blobServiceUri
        }
        {
          name: 'FileShareServiceUri'
          value: '${fileShareServiceUri}int083generatedzugferddocuments'
        }
        {
          name: 'TableStorageCacheUri'
          value: tableStorageCacheUri
        }
        {
          name: 'TableStorageInterfacesUri'
          value: tableStorageInterfacesUri
        }
        {
          name: 'AzureCommunicationMailFromAddress'
          value: 'test'
        }
        {
          name: 'AzureCommunicationServiceConnectionString'
          value: '@Microsoft.KeyVault(SecretUri=${keyVault.properties.vaultUri}/secrets/AzureCommunicationServiceConnectionString/)' // Hier 'MySecretPassword' durch den tatsächlichen Secret-Namen ersetzen
        }
        {
          name: 'AllowedEmailDomains'
          value: '@hso.com,@saria.de,@saria.com'
        }
        {
          name: 'TableNameInterfaceCache'
          value: 'int083emailstatusmonitoringcache'
        }
        {
          name: 'TableNameSentEmailCacheForRetry'
          value: 'int083sendemailcacheforresend'
        }
        {
          name: 'BlobStorageContainerName'
          value: 'int083generatedemails'
        }
        {
          name: 'TableNameEmailTemplates'
          value: 'int083emailtemplates'
        }
        {
          name: 'TableNameGeneratedEmailTemplates'
          value: 'int083generatedemails'
        }
        {
          name: 'TableNameEmailFooter'
          value: 'int083emailfooter'
        }
        {
          name: 'GeneratedDocumentsBlobStorageContainerName'
          value: 'int083generateddocuments'
        }
        {
          name: 'SendEmailServiceBusQueueName'
          value: 'sbq-int083sendemail'
        }
        {
          name: 'CreateEmailServiceBusQueueTrigger'
          value: 'sbq-int083createemail'
        }
      ]
      ftpsState: 'FtpsOnly'
      minTlsVersion: '1.2'
    }
    httpsOnly: true
  }
  tags: {
    environment: environment
    application: appName
  }
}

// Role Assignment for Storage Account Interface Cache: Storage Table Data Contributor
// Call the module to create the role assignment in the *other* resource group.
module storageAccountInterfaceCacheRoleAssignment 'RoleAssignmentsStorageAccounts.bicep' = {
  // Give the deployment a unique name
  name: 'role-assignment-cache-storage'
  // THIS IS THE KEY: Set the scope for the module deployment to the infrastructure RG
  scope: resourceGroup(infraResourceGroupName)
  // Pass the required parameters to the module
  params: {
    storageAccountName: storageAccountInterfaceCache.name // Use the existing storage account name
    principalId: functionApp.identity.principalId // Get the principalId from the created function app
    roleDefinitionId: '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3' // Storage Table Data Contributor
  }
}

// Role Assignments for storageAccountInterface

// 1. Zuweisung: Storage Blob Data Contributor
module roleAssignment_interfaces_blob 'RoleAssignmentsStorageAccounts.bicep' = {
  name: 'role-assignment-interfaces-blob' // Eindeutiger Name für den Deployment-Vorgang
  scope: resourceGroup(infraResourceGroupName)
  params: {
    storageAccountName: storageAccountInterface.name // Name des bestehenden Storage-Kontos
    principalId: functionApp.identity.principalId
    roleDefinitionId: 'ba92f5b4-2d11-453d-a403-e96b0029c9fe' // Storage Blob Data Contributor
  }
}

// 2. Zuweisung: Storage File Data SMB Share Contributor
module roleAssignment_interfaces_file 'RoleAssignmentsStorageAccounts.bicep' = {
  name: 'role-assignment-interfaces-file'
  scope: resourceGroup(infraResourceGroupName)
  params: {
    storageAccountName: storageAccountInterface.name
    principalId: functionApp.identity.principalId
    roleDefinitionId: '0c867c2a-1d8c-454a-a3db-ab2ea1bdc8bb' // Storage File Data SMB Share Contributor
  }
}

// 3. Zuweisung: Storage Table Data Contributor
module roleAssignment_interfaces_table 'RoleAssignmentsStorageAccounts.bicep' = {
  name: 'role-assignment-interfaces-table'
  scope: resourceGroup(infraResourceGroupName)
  params: {
    storageAccountName: storageAccountInterface.name
    principalId: functionApp.identity.principalId
    roleDefinitionId: '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3' // Storage Table Data Contributor
  }
}

// 4. Zuweisung: Key Vault Secrets User
module roleAssignment_keyVault 'RoleAssignmentsKeyVault.bicep' = {
  name: 'role-assignment-keyVault'
  scope: resourceGroup(infraResourceGroupName)
  params: {
    keyVaultName: keyVault.name
    principalId: functionApp.identity.principalId
    roleDefinitionId: '4633458b-17de-408a-b874-0445c86b69e6' // Key Vault Secrets User
  }
}

// Output the function app name
output functionAppName string = functionAppName