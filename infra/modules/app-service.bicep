targetScope = 'resourceGroup'

@secure()
param applicationInsightsConnectionString string
param webPubSubEndpoint string
param hubName string
param environmentName string
param linuxFxVersion string
param location string
param resourceNamePrefix string
param skuName string
param tags object
param webAppName string

// Dedicated Basic plan keeps the educational API awake between streaming demos.
resource appServicePlan 'Microsoft.Web/serverfarms@2025-03-01' = {
  name: 'plan-${resourceNamePrefix}'
  location: location
  kind: 'linux'
  tags: tags
  sku: {
    name: skuName
    capacity: 1
  }
  properties: {
    reserved: true
  }
}

// Linux web app hosts the published ASP.NET Core order-tracking API.
resource appService 'Microsoft.Web/sites@2025-03-01' = {
  name: webAppName
  location: location
  kind: 'app,linux'
  tags: tags
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    clientAffinityEnabled: false
    httpsOnly: true
    serverFarmId: appServicePlan.id
    siteConfig: {
      alwaysOn: true
      healthCheckPath: '/health'
      appSettings: [
        {
          name: 'WebPubSub__Endpoint'
          value: webPubSubEndpoint
        }
        {
          name: 'WebPubSub__Hub'
          value: hubName
        }
        {
          name: 'AZURE_TOKEN_CREDENTIALS'
          value: 'ManagedIdentityCredential'
        }
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: applicationInsightsConnectionString
        }
        {
          name: 'ASPNETCORE_ENVIRONMENT'
          value: environmentName == 'prod' ? 'Production' : environmentName == 'staging' ? 'Staging' : 'Development'
        }
      ]
      ftpsState: 'Disabled'
      http20Enabled: true
      webSocketsEnabled: false
      linuxFxVersion: linuxFxVersion
      minTlsVersion: '1.2'
    }
  }
}

output appServiceName string = appService.name
output appServiceUrl string = 'https://${appService.properties.defaultHostName}'

output principalId string = appService.identity.principalId
