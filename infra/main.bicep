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

@description('Linux App Service plan SKU. Basic B1 supports Always On.')
param appServicePlanSkuName string = 'B1'

@description('Backend runtime stack; verify availability in Azure before deployment.')
param linuxFxVersion string = 'DOTNETCORE|11.0'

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

module observability 'modules/observability.bicep' = {
  name: 'observability'
  scope: environmentResourceGroup
  params: {
    location: location
    resourceNamePrefix: resourceNamePrefix
    tags: tags
  }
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
    workspaceId: observability.outputs.workspaceId
  }
}

module appService 'modules/app-service.bicep' = {
  name: 'app-service'
  scope: environmentResourceGroup
  params: {
    applicationInsightsConnectionString: observability.outputs.applicationInsightsConnectionString
    webPubSubEndpoint: webPubSub.outputs.webPubSubEndpoint
    hubName: webPubSub.outputs.hubName
    environmentName: environmentName
    linuxFxVersion: linuxFxVersion
    location: location
    resourceNamePrefix: resourceNamePrefix
    skuName: appServicePlanSkuName
    tags: tags
    webAppName: 'app-${resourceNamePrefix}-${uniqueString(subscription().id, environmentName)}'
  }
}

// The runtime identity needs exactly these Web PubSub data-plane permissions.
resource publisherRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = {
  name: guid(environmentResourceGroup.id, 'webpubsub-order-publisher')
  properties: {
    roleName: 'Web PubSub order publisher ${resourceNamePrefix} ${uniqueString(subscription().id)}'
    description: 'Issue client access tokens, authorize client connections and publish order-group messages.'
    type: 'CustomRole'
    assignableScopes: [
      environmentResourceGroup.id
    ]
    permissions: [
      {
        actions: []
        notActions: []
        dataActions: [
          'Microsoft.SignalRService/WebPubSub/clientConnection/generateToken/action'
          'Microsoft.SignalRService/WebPubSub/clientConnection/write'
          'Microsoft.SignalRService/WebPubSub/group/send/action'
        ]
        notDataActions: []
      }
    ]
  }
}

module publisherAssignment 'modules/web-pubsub-role-assignment.bicep' = {
  name: 'web-pubsub-publisher-assignment'
  scope: environmentResourceGroup
  params: {
    webPubSubName: webPubSub.outputs.webPubSubName
    principalId: appService.outputs.principalId
    roleDefinitionId: publisherRole.id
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

output appServiceName string = appService.outputs.appServiceName
output appServiceUrl string = appService.outputs.appServiceUrl
output managedIdentityPrincipalId string = appService.outputs.principalId
output publisherRoleDefinitionId string = publisherRole.id
output publisherRoleAssignmentId string = publisherAssignment.outputs.roleAssignmentId
output applicationInsightsName string = observability.outputs.applicationInsightsName
