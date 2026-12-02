targetScope = 'resourceGroup'

param location string = resourceGroup().location
param prefix string = 'framily'

@secure()
param postgresAdminPassword string

param deployApps bool = false
param apiImage string = ''
param webImage string = ''
param minReplicas int = 1

@secure()
param bootstrapInviteCode string = ''

param smtpHost string = ''
param smtpPort int = 587
param smtpUsername string = ''
param smtpFrom string = 'no-reply@framily.app'

@secure()
param smtpPassword string = ''

param googleCalendarClientId string = ''

@secure()
param googleCalendarClientSecret string = ''

param microsoftCalendarClientId string = ''

@secure()
param microsoftCalendarClientSecret string = ''

param pushVapidPublicKey string = ''
param pushVapidSubject string = ''

@secure()
param pushVapidPrivateKey string = ''

@allowed(['true', 'false'])
param requireConfirmedEmail string = 'false'

param alertEmail string = ''
param monthlyBudget int = 30

param existingEnvName string = 'managedEnvironment-rgprintosprod-9928'
param existingEnvResourceGroup string = 'rg-printos-prod'

var suffix = uniqueString(resourceGroup().id)
var postgresAdminUser = 'framilyadmin'
var databaseName = 'framily'
var acrPullRole = '7f951dda-4ed3-4680-a7ca-43fe172d538d'
var keyVaultSecretsUserRole = '4633458b-17de-408a-b874-0445c86b69e6'
var blobContributorRole = 'ba92f5b4-2d11-453d-a403-e96b0029c9fe'
var blobDelegatorRole = 'db58b8e5-c6ad-4a2a-8342-4190687cbf4a'

resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${prefix}-${suffix}'
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
  }
}

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${prefix}-${suffix}'
  location: location
}

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'acr${prefix}${suffix}'
  location: location
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: acr
  name: guid(acr.id, identity.id, acrPullRole)
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRole)
  }
}

resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2023-06-01-preview' = {
  name: 'psql-${prefix}-${suffix}'
  location: location
  sku: { name: 'Standard_B1ms', tier: 'Burstable' }
  properties: {
    version: '16'
    administratorLogin: postgresAdminUser
    administratorLoginPassword: postgresAdminPassword
    storage: { storageSizeGB: 32 }
    backup: { backupRetentionDays: 14, geoRedundantBackup: 'Disabled' }
    highAvailability: { mode: 'Disabled' }
  }
}

resource database 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2023-06-01-preview' = {
  parent: postgres
  name: databaseName
}

resource allowAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2023-06-01-preview' = {
  parent: postgres
  name: 'AllowAzureServices'
  properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-01-01' = {
  name: take('st${prefix}${suffix}', 24)
  location: location
  kind: 'StorageV2'
  sku: { name: 'Standard_LRS' }
  properties: {
    allowBlobPublicAccess: false
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-01-01' = {
  parent: storage
  name: 'default'
  properties: {
    deleteRetentionPolicy: { enabled: true, days: 14 }
    containerDeleteRetentionPolicy: { enabled: true, days: 14 }
    cors: {
      corsRules: [
        {
          allowedOrigins: ['https://ca-${prefix}-web.${appEnv.properties.defaultDomain}']
          allowedMethods: ['PUT', 'GET', 'HEAD', 'OPTIONS']
          allowedHeaders: ['*']
          exposedHeaders: ['*']
          maxAgeInSeconds: 3600
        }
      ]
    }
  }
}

resource mediaContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-01-01' = {
  parent: blobService
  name: 'media'
  properties: { publicAccess: 'None' }
}

resource blobAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, identity.id, blobContributorRole)
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', blobContributorRole)
  }
}

resource blobDelegatorAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: storage
  name: guid(storage.id, identity.id, blobDelegatorRole)
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', blobDelegatorRole)
  }
}

resource vault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: take('kv-${prefix}-${suffix}', 24)
  location: location
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 30
    enablePurgeProtection: true
  }
}

resource vaultAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, identity.id, keyVaultSecretsUserRole)
  properties: {
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRole)
  }
}

resource dbConnectionSecret 'Microsoft.KeyVault/vaults/secrets@2023-07-01' = {
  parent: vault
  name: 'db-connection'
  properties: {
    value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${databaseName};Username=${postgresAdminUser};Password=${postgresAdminPassword};SSL Mode=Require'
  }
}

resource appEnv 'Microsoft.App/managedEnvironments@2023-05-01' existing = {
  name: existingEnvName
  scope: resourceGroup(existingEnvResourceGroup)
}

var identityConfig = {
  type: 'UserAssigned'
  userAssignedIdentities: {
    '${identity.id}': {}
  }
}

resource api 'Microsoft.App/containerApps@2023-05-01' = if (deployApps) {
  name: 'ca-${prefix}-api'
  location: location
  identity: identityConfig
  dependsOn: [acrPull, vaultAccess, blobAccess, blobDelegatorAccess, dbConnectionSecret, database]
  properties: {
    managedEnvironmentId: appEnv.id
    configuration: {
      ingress: { external: true, targetPort: 8080, transport: 'auto' }
      registries: [{ server: acr.properties.loginServer, identity: identity.id }]
      secrets: concat([
        {
          name: 'db-connection'
          keyVaultUrl: '${vault.properties.vaultUri}secrets/db-connection'
          identity: identity.id
        }
      ], empty(bootstrapInviteCode) ? [] : [
        {
          name: 'bootstrap-invite'
          value: bootstrapInviteCode
        }
      ], empty(smtpPassword) ? [] : [
        {
          name: 'smtp-password'
          value: smtpPassword
        }
      ], empty(googleCalendarClientSecret) ? [] : [
        {
          name: 'google-calendar-secret'
          value: googleCalendarClientSecret
        }
      ], empty(microsoftCalendarClientSecret) ? [] : [
        {
          name: 'microsoft-calendar-secret'
          value: microsoftCalendarClientSecret
        }
      ], empty(pushVapidPrivateKey) ? [] : [
        {
          name: 'push-vapid-private-key'
          value: pushVapidPrivateKey
        }
      ])
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: { cpu: json('0.5'), memory: '1Gi' }
          env: concat([
            { name: 'ASPNETCORE_URLS', value: 'http://+:8080' }
            { name: 'Accounts__WebBaseUrl', value: 'https://ca-${prefix}-web.${appEnv.properties.defaultDomain}' }
            { name: 'ConnectionStrings__Default', secretRef: 'db-connection' }
            { name: 'Storage__Provider', value: 'AzureBlob' }
            { name: 'Storage__BlobServiceUri', value: storage.properties.primaryEndpoints.blob }
            { name: 'Storage__Container', value: 'media' }
            { name: 'Database__MigrateOnStartup', value: 'true' }
            { name: 'AZURE_CLIENT_ID', value: identity.properties.clientId }
          ], empty(bootstrapInviteCode) ? [] : [
            { name: 'Accounts__BootstrapInviteCode', secretRef: 'bootstrap-invite' }
          ], [
            { name: 'Accounts__RequireConfirmedEmail', value: requireConfirmedEmail }
          ], empty(smtpHost) ? [] : [
            { name: 'Email__Smtp__Host', value: smtpHost }
            { name: 'Email__Smtp__Port', value: string(smtpPort) }
            { name: 'Email__Smtp__From', value: smtpFrom }
          ], empty(smtpHost) || empty(smtpUsername) ? [] : [
            { name: 'Email__Smtp__Username', value: smtpUsername }
          ], empty(smtpHost) || empty(smtpPassword) ? [] : [
            { name: 'Email__Smtp__Password', secretRef: 'smtp-password' }
          ], empty(googleCalendarClientId) || empty(googleCalendarClientSecret) ? [] : [
            { name: 'CalendarSync__Google__ClientId', value: googleCalendarClientId }
            { name: 'CalendarSync__Google__ClientSecret', secretRef: 'google-calendar-secret' }
          ], empty(microsoftCalendarClientId) || empty(microsoftCalendarClientSecret) ? [] : [
            { name: 'CalendarSync__Microsoft__ClientId', value: microsoftCalendarClientId }
            { name: 'CalendarSync__Microsoft__ClientSecret', secretRef: 'microsoft-calendar-secret' }
          ], empty(pushVapidPublicKey) || empty(pushVapidPrivateKey) || empty(pushVapidSubject) ? [] : [
            { name: 'Push__Vapid__PublicKey', value: pushVapidPublicKey }
            { name: 'Push__Vapid__PrivateKey', secretRef: 'push-vapid-private-key' }
            { name: 'Push__Vapid__Subject', value: pushVapidSubject }
          ])
          probes: [
            { type: 'Liveness', httpGet: { path: '/health', port: 8080 } }
          ]
        }
      ]
      scale: { minReplicas: minReplicas, maxReplicas: 3 }
    }
  }
}

resource web 'Microsoft.App/containerApps@2023-05-01' = if (deployApps) {
  name: 'ca-${prefix}-web'
  location: location
  identity: identityConfig
  dependsOn: [acrPull]
  properties: {
    managedEnvironmentId: appEnv.id
    configuration: {
      ingress: { external: true, targetPort: 8080, transport: 'auto' }
      registries: [{ server: acr.properties.loginServer, identity: identity.id }]
    }
    template: {
      containers: [
        {
          name: 'web'
          image: webImage
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'PORT', value: '8080' }
            { name: 'NUXT_API_TARGET', value: 'https://${api.properties.configuration.ingress.fqdn}' }
          ]
        }
      ]
      scale: { minReplicas: minReplicas, maxReplicas: 3 }
    }
  }
}

module monitoring 'monitoring.bicep' = if (!empty(alertEmail)) {
  name: 'monitoring'
  params: {
    prefix: prefix
    alertEmail: alertEmail
    monthlyBudget: monthlyBudget
    deployApps: deployApps
    apiAppId: deployApps ? api.id : ''
    webAppId: deployApps ? web.id : ''
    postgresId: postgres.id
  }
}

output acrName string = acr.name
output acrLoginServer string = acr.properties.loginServer
output apiUrl string = deployApps ? 'https://${api.properties.configuration.ingress.fqdn}' : ''
output webUrl string = deployApps ? 'https://${web.properties.configuration.ingress.fqdn}' : ''
