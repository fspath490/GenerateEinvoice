param location string = resourceGroup().location

@allowed(['devtst', 'uat', 'prd', 'sup', 'tst'])
param environment string

param infraResourceGroupName string = 'rg-cil-infrastructure-${environment}-01'

// resource keyVault 'Microsoft.KeyVault/vaults@2019-09-01' existing = {
// 	name: 'kv-cil-${environment}-01'
// 	scope: resourceGroup(subscription().subscriptionId, infraResourceGroupName)
// }
module apiConnection 'ApiConnections.bicep' = {
	name: 'ApiConnections'
	params: {
		location: location
		environment: environment
		infrastructureResourceGroupName: infraResourceGroupName
	}
}

module azureFunctionMailService 'FunctionAppMailService.bicep' = {
	name: 'AzureFunctionMailService'
	params: {
		location: location
		environment: environment
		appShortName: 'mailservice'
	}
}
