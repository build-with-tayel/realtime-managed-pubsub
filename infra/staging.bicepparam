using './main.bicep'

param applicationName = 'managed-pubsub'
param environmentName = 'staging'
param location = 'eastus2'
param locationCode = 'eus2'
param webPubSubSkuName = 'Free_F1'
param hubName = 'orders'
param appServicePlanSkuName = 'B1'
param linuxFxVersion = 'DOTNETCORE|11.0'
param additionalTags = {
  purpose: 'educational-demo'
}
