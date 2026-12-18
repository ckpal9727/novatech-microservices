@description('Name of the Container App')
param name string

@description('Azure region')
param location string = resourceGroup().location

@description('Resource ID of the Container Apps Environment')
param environmentId string

@description('Container image (e.g. ghcr.io/owner/novatech-api-gateway:latest)')
param image string

@description('Target port the container listens on')
param targetPort int = 8080

@description('Whether ingress is external (public) or internal-only')
param externalIngress bool = false

@description('Minimum number of replicas (0 = scale to zero)')
param minReplicas int = 0

@description('Maximum number of replicas')
param maxReplicas int = 3

@description('CPU cores per replica')
param cpu string = '0.25'

@description('Memory per replica')
param memory string = '0.5Gi'

@description('Non-secret environment variables')
param envVars array = []

@description('Secret definitions: [{ name: string, value: string }]')
param secrets array = []

@description('Optional revision suffix to force a new revision on every deploy')
param revisionSuffix string = ''

resource containerApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: name
  location: location
  properties: {
    managedEnvironmentId: environmentId
    configuration: {
      ingress: {
        external: externalIngress
        targetPort: targetPort
        transport: 'auto'
        allowInsecure: false
      }
      secrets: secrets
    }
    template: {
      revisionSuffix: !empty(revisionSuffix) ? revisionSuffix : null
      containers: [
        {
          name: name
          image: image
          resources: {
            cpu: json(cpu)
            memory: memory
          }
          env: envVars
        }
      ]
      scale: {
        minReplicas: minReplicas
        maxReplicas: maxReplicas
        rules: [
          {
            name: 'http-scaling'
            http: {
              metadata: {
                concurrentRequests: '20'
              }
            }
          }
        ]
      }
    }
  }
}

output fqdn string = containerApp.properties.configuration.ingress.fqdn
output name string = containerApp.name
