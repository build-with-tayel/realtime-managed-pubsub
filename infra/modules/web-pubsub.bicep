targetScope = 'resourceGroup'

param location string
param resourceName string

@allowed([
  'Free_F1'
  'Standard_S1'
])
param skuName string

param hubName string
param tags object
param workspaceId string

resource webPubSub 'Microsoft.SignalRService/webPubSub@2024-03-01' = {
  name: resourceName
  location: location
  tags: tags
  sku: {
    name: skuName
    tier: skuName == 'Free_F1' ? 'Free' : 'Standard'
    capacity: 1
  }
  properties: {
    disableAadAuth: false
    disableLocalAuth: true
    publicNetworkAccess: 'Enabled'
    tls: {
      clientCertEnabled: false
    }
  }
}

resource hub 'Microsoft.SignalRService/webPubSub/hubs@2024-03-01' = {
  parent: webPubSub
  name: hubName
  properties: {
    anonymousConnectPolicy: 'Deny'
    eventHandlers: []
    eventListeners: []
  }
}

// Connectivity and messaging diagnostics avoid recording HTTP request URLs carrying access tokens.
resource diagnostics 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'webpubsub-diagnostics'
  scope: webPubSub
  properties: {
    workspaceId: workspaceId
    logAnalyticsDestinationType: 'Dedicated'
    logs: [
      {
        category: 'ConnectivityLogs'
        enabled: true
      }
      {
        category: 'MessagingLogs'
        enabled: true
      }
    ]
    metrics: [
      {
        category: 'AllMetrics'
        enabled: true
      }
    ]
  }
}

output webPubSubName string = webPubSub.name
output webPubSubId string = webPubSub.id
output webPubSubEndpoint string = 'https://${webPubSub.properties.hostName}'
output hubName string = hub.name
