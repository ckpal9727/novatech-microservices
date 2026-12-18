@description('Azure region for all resources')
param location string = resourceGroup().location

@description('Environment name (e.g. dev, prod)')
param environmentName string = 'prod'

@description('GitHub repository owner (lowercase) for ghcr.io images')
param githubOwner string

@description('Image tag to deploy')
param imageTag string = 'latest'

@description('Optional revision suffix to force a new revision on every deploy')
param revisionSuffix string = ''

@description('Minimum replicas for all apps (0 = scale to zero for $0 idle cost)')
param minReplicas int = 0

@description('Maximum replicas for all apps')
param maxReplicas int = 3

@secure()
param neonUserDb string = ''

@secure()
param neonInventoryDb string = ''

@secure()
param neonOrderDb string = ''

@secure()
param neonNotificationDb string = ''

var registryPrefix = 'ghcr.io/${toLower(githubOwner)}/novatech'
var logAnalyticsName = 'novatech-logs-${environmentName}'
var acaEnvName = 'novatech-env-${environmentName}'

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource acaEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: acaEnvName
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
  }
}

// 1. User Service (internal)
module userService 'modules/container-app.bicep' = {
  name: 'user-service'
  params: {
    name: 'user-service'
    location: location
    environmentId: acaEnv.id
    image: '${registryPrefix}-user-service:${imageTag}'
    targetPort: 8080
    externalIngress: false
    minReplicas: minReplicas
    maxReplicas: maxReplicas
    revisionSuffix: revisionSuffix
    secrets: [
      { name: 'db-connection', value: neonUserDb }
    ]
    envVars: [
      { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
      { name: 'ConnectionStrings__DefaultConnection', secretRef: 'db-connection' }
    ]
  }
}

// 2. Inventory Service (internal)
module inventoryService 'modules/container-app.bicep' = {
  name: 'inventory-service'
  params: {
    name: 'inventory-service'
    location: location
    environmentId: acaEnv.id
    image: '${registryPrefix}-inventory-service:${imageTag}'
    targetPort: 8080
    externalIngress: false
    minReplicas: minReplicas
    maxReplicas: maxReplicas
    revisionSuffix: revisionSuffix
    secrets: [
      { name: 'db-connection', value: neonInventoryDb }
    ]
    envVars: [
      { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
      { name: 'ConnectionStrings__DefaultConnection', secretRef: 'db-connection' }
    ]
  }
}

// 3. Order Service (internal)
module orderService 'modules/container-app.bicep' = {
  name: 'order-service'
  params: {
    name: 'order-service'
    location: location
    environmentId: acaEnv.id
    image: '${registryPrefix}-order-service:${imageTag}'
    targetPort: 8080
    externalIngress: false
    minReplicas: minReplicas
    maxReplicas: maxReplicas
    revisionSuffix: revisionSuffix
    secrets: [
      { name: 'db-connection', value: neonOrderDb }
    ]
    envVars: [
      { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
      { name: 'ConnectionStrings__DefaultConnection', secretRef: 'db-connection' }
      { name: 'UserServiceUrl', value: 'https://${userService.outputs.fqdn}' }
      { name: 'InventoryServiceUrl', value: 'https://${inventoryService.outputs.fqdn}' }
    ]
  }
}

// 4. Notification Service (internal)
module notificationService 'modules/container-app.bicep' = {
  name: 'notification-service'
  params: {
    name: 'notification-service'
    location: location
    environmentId: acaEnv.id
    image: '${registryPrefix}-notification-service:${imageTag}'
    targetPort: 8080
    externalIngress: false
    minReplicas: minReplicas
    maxReplicas: maxReplicas
    revisionSuffix: revisionSuffix
    secrets: [
      { name: 'db-connection', value: neonNotificationDb }
    ]
    envVars: [
      { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
      { name: 'ConnectionStrings__DefaultConnection', secretRef: 'db-connection' }
    ]
  }
}

// 5. API Gateway (public external ingress)
module apiGateway 'modules/container-app.bicep' = {
  name: 'api-gateway'
  params: {
    name: 'api-gateway'
    location: location
    environmentId: acaEnv.id
    image: '${registryPrefix}-api-gateway:${imageTag}'
    targetPort: 8080
    externalIngress: true
    minReplicas: minReplicas
    maxReplicas: maxReplicas
    revisionSuffix: revisionSuffix
    envVars: [
      { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
      { name: 'ReverseProxy__Clusters__user-service__Destinations__user-api__Address', value: 'https://${userService.outputs.fqdn}' }
      { name: 'ReverseProxy__Clusters__inventory-service__Destinations__inventory-api__Address', value: 'https://${inventoryService.outputs.fqdn}' }
      { name: 'ReverseProxy__Clusters__order-service__Destinations__order-api__Address', value: 'https://${orderService.outputs.fqdn}' }
      { name: 'ReverseProxy__Clusters__notification-service__Destinations__notification-api__Address', value: 'https://${notificationService.outputs.fqdn}' }
    ]
  }
}

output apiGatewayUrl string = 'https://${apiGateway.outputs.fqdn}'
