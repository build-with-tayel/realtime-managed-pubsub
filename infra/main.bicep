targetScope = 'subscription'

@description('Lowercase, kebab-case workload name.')
@minLength(2)
@maxLength(24)
param applicationName string

@allowed([
  'dev'
  'staging'
  'prod'
])
param environmentName string

@description('Azure region for the environment.')
param location string

@minLength(2)
@maxLength(6)
param locationCode string

@allowed([
  'Free_F1'
  'Standard_S1'
])
@description('One Web PubSub unit for the educational demo.')
param webPubSubSkuName string = 'Free_F1'

@minLength(1)
@maxLength(128)
param hubName string = 'orders'

param additionalTags object = {}

var resourceNamePrefix = '${applicationName}-${environmentName}-${locationCode}'
var tags = union(additionalTags, {
  application: applicationName
  environment: environmentName
  managedBy: 'Bicep'
  workload: 'realtime-managed-pubsub'
})

resource environmentResourceGroup 'Microsoft.Resources/resourceGroups@2025-04-01' = {
  name: 'rg-${resourceNamePrefix}'
  location: location
  tags: tags
}

module webPubSub 'modules/web-pubsub.bicep' = {
  name: 'web-pubsub'
  scope: environmentResourceGroup
  params: {
    location: location
    resourceName: 'wps-${resourceNamePrefix}-${uniqueString(subscription().id, environmentName)}'
    skuName: webPubSubSkuName
    hubName: hubName
    tags: tags
  }
}

output resourceGroupName string = environmentResourceGroup.name
output resourceGroupId string = environmentResourceGroup.id
output resourceNamePrefix string = resourceNamePrefix
output location string = location
output tags object = tags
output webPubSubName string = webPubSub.outputs.webPubSubName
output webPubSubId string = webPubSub.outputs.webPubSubId
output webPubSubEndpoint string = webPubSub.outputs.webPubSubEndpoint
output hubName string = webPubSub.outputs.hubName
