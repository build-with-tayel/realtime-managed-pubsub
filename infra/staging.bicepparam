using './main.bicep'

param applicationName = 'managed-pubsub'
param environmentName = 'staging'
param location = 'eastus2'
param locationCode = 'eus2'
param webPubSubSkuName = 'Free_F1'
param hubName = 'orders'
param additionalTags = {
  purpose: 'educational-demo'
}
