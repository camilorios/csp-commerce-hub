targetScope = 'resourceGroup'

@description('Azure region for compute and shared resources')
param location string = resourceGroup().location

@description('Region for PostgreSQL. The subscription is restricted from PostgreSQL Flexible Server in eastus2 (verified 2026-10-19), so the closest allowed region is used.')
param postgresLocation string = 'centralus'

@description('Deployment environment')
@allowed(['dev', 'test', 'prod'])
param environment string = 'dev'

@description('Globally unique suffix for resource names')
param uniqueSuffix string = uniqueString(subscription().id, resourceGroup().id)

@description('Deploy the container apps. False on the first pass, before images exist in the registry.')
param deployApps bool = false

@description('API image reference, e.g. <acr>.azurecr.io/csp-commerce-api:<sha>')
param apiImage string = ''

@description('Web image reference')
param webImage string = ''

@description('Entra tenant that issues tokens for the API')
param entraTenantId string = tenant().tenantId

@description('Audience (application ID) of the API app registration')
param apiAudience string

@description('Client ID of the portal SPA app registration (empty until registered; the portal then shows a configuration notice)')
param portalClientId string = ''

@description('Enable the read-only Partner Center integration (requires the app to be registered in Partner Center)')
param partnerCenterEnabled bool = false

@description('Client ID of the Partner Center app registration (trusts the API managed identity via federated credential)')
param partnerCenterClientId string = ''

@description('Comma-separated customer tenant IDs whose subscriptions may be synced; empty = all customers')
param partnerCenterSubscriptionTenantIds string = ''

@description('Partner Center write mode: Disabled (default), DryRun (validate and record, never send) or Live')
@allowed(['Disabled', 'DryRun', 'Live'])
param partnerCenterWriteMode string = 'Disabled'

@description('Comma-separated customer tenant IDs allowed to receive LIVE writes (required for Live)')
param partnerCenterWriteTenantIds string = ''

@description('Partner-on-record attestation required by the cart API; set to true only by explicit partner decision')
param partnerCenterAttestationAccepted bool = false

@description('PROV-AUTO-01: queue live provisioning as soon as the partner approves an order, only for customers that pass every write safeguard (Live mode, allowlisted tenant, attestation). Default false: provisioning stays manual')
param partnerCenterAutoProvision bool = false

@description('PROV-AUTO-02: automatic provisioning only takes orders submitted within this many hours of the partner approval; older orders stay approved for a platform admin')
@minValue(1)
@maxValue(720)
param partnerCenterAutoProvisionMaxOrderAgeHours int = 24

@description('SYNC-ONLINE-01: what a customer admin confirms in the self-service portal (buy, add or remove licenses, cancel) is approved by that confirmation and sent to Partner Center right away, with every other safeguard (Live mode, allowlist, attestation, 6-day window). Default false: the partner reviews every order')
param partnerCenterSelfServiceDirect bool = false

@description('SYNC-ONLINE-01: minutes between automatic subscription syncs of the customers that use the portal (read-only); 0 turns it off. Runs in the API, so it needs apiMinReplicas >= 1 to run while idle')
@minValue(0)
@maxValue(1440)
param partnerCenterSubscriptionSyncMinutes int = 15

@description('Enable billing ingestion from Microsoft Graph (requires the PartnerBilling.Read.All application permission)')
param billingEnabled bool = false

@description('GDAP-01: read the customers\' GDAP relationships from Microsoft Graph with the daily customer sync (requires the DelegatedAdminRelationship.Read.All application permission with admin consent)')
param gdapEnabled bool = false

@description('LICENSE-INSIGHT-01: weekly license and usage insight of each customer tenant (Microsoft Graph app-only with the portal app). Needs the application permissions Reports.Read.All, User.Read.All and Organization.Read.All consented by each customer and a federated credential of the portal app trusting the API identity (docs/integrations/LICENSE-INSIGHT.md). Default false: nothing calls Graph and the endpoints answer 404')
param licenseInsightEnabled bool = false

@description('LICENSE-INSIGHT-01: also read the Microsoft 365 Copilot usage report (Graph beta). On by default; when the beta endpoint fails, Copilot is marked as not measurable and the run goes on')
param licenseInsightIncludeCopilot bool = true

@description('Schedule the monthly import of the Microsoft invoice (needs billingEnabled; runs in the API, which needs apiMinReplicas >= 1)')
param billingAutoImportEnabled bool = false

@description('Day of the month (UTC, 1-28) from which the monthly import is attempted; Microsoft issues new commerce invoices by the 8th')
@minValue(1)
@maxValue(28)
param billingAutoImportDayOfMonth int = 9

@description('Approve the imported statements automatically so customers see them in self-service; false = drafts for Finance to approve')
param billingAutoImportPublishStatements bool = false

@description('Comma-separated customer tenant IDs for which billing statements may be generated; empty = all customers')
param billingStatementTenantIds string = ''

@description('Optional local display currency (ISO 4217). Empty = USD only (Guatemala).')
param localCurrency string = ''

@description('Minimum API replicas. 1 keeps in-process background syncs alive (scale-to-zero would stop them); 0 is cheaper.')
@minValue(0)
param apiMinReplicas int = 1

@description('Customer self-service: users of synced customer tenants can sign in (multi-tenant apps required)')
param customerSelfService bool = false

@description('ACCESS-AUTO-03: one Entra app. The portal asks for its access token for itself (api://{portalClientId}/access_as_user) and the API accepts the portal client ID as audience, so a customer admin consent creates a single service principal (no AADSTS650052). Needs scripts/enable-customer-self-service.sh run first and portalClientId set. Default false: the separate API app (apiAudience) as before')
param singleAppAuth bool = false

@description('ACCESS-AUTO-03: with singleAppAuth, the API also accepts tokens for the old API app (apiAudience) while sessions from before the move exist. Set false once nobody uses it')
param acceptLegacyApiAudience bool = true

@description('ACCESS-AUTO-03: a customer tenant that is not an organization yet is looked up live in Partner Center (GET /customers/{tid}, read only) at sign-in and its organization is created when Partner Center knows it. Only with partnerCenterEnabled; otherwise only synced customers get in')
param customerLiveTenantLookup bool = true

@description('ACCESS-AUTO-01: customer Global Administrators also need an active GDAP relationship to enter (only applies with gdapEnabled; ignored with a startup warning otherwise)')
param customerAccessRequireActiveGdap bool = false

@description('Brand name shown in the portal (white-label)')
param portalBrandName string = 'CSP Commerce Hub'

@description('UI-FLAG-01: portal shell (PORTAL_UI_SHELL in the web container). v2 = console and self-service redesign (CSPHUB-UI phase 1), v1 = previous header and tabs. Set here, not by hand on the container app, so it survives every deploy')
@allowed(['v1', 'v2'])
param portalUiShell string = 'v1'

@description('Monthly budget for this resource group in USD')
param budgetAmount int = 100

@description('First day of the current month; budgets must start on a month boundary')
param budgetStartDate string = utcNow('yyyy-MM-01')

@description('Least-privilege database access (Codex review H11): a dedicated identity is the PostgreSQL Entra admin and runs migrations from a job; the API only gets DML. On by default everywhere: the API only migrates on startup in local Development (Diagnóstico BE-07).')
param databaseLeastPrivilege bool = true

@description('Notifications (BE-10, NOTIFY-EMAIL-01): send email. With notificationsEmailProvider=Acs (default) every license action applied in Partner Center (purchase, increase, decrease, cancellation) is mailed to the customer\'s Global Administrators through Azure Communication Services with the API managed identity; it only turns on when deployCommunicationServices is true. Default false (NOTIFY_EMAIL_ENABLED in the deploy workflows)')
param notificationsEmailEnabled bool = false

@description('NOTIFY-EMAIL-01: Acs = Azure Communication Services Email (managed identity, no key); Graph = Microsoft Graph sendMail with the Mail.Send application permission limited to the sender mailbox (BE-10)')
@allowed(['Acs', 'Graph'])
param notificationsEmailProvider string = 'Acs'

@description('Graph provider only: mailbox (UPN or object ID) that sends notification email, e.g. notificaciones@partner.com')
param notificationsEmailSender string = ''

@description('NOTIFY-EMAIL-01: optional comma-separated allowlist for tests; only these addresses (or @domain entries) get email. Empty = every Global Administrator')
param notificationsEmailRecipientAllowlist string = ''

@description('NOTIFY-EMAIL-01: deploy Azure Communication Services (Communication Service, Email Communication Service, Azure managed domain and the DoNotReply sender) and give the API identity the role to send. On by default in dev only')
param deployCommunicationServices bool = environment == 'dev'

@description('NOTIFY-EMAIL-01: data location of the Communication Services resources (fixed after creation)')
param communicationServicesDataLocation string = 'United States'

@description('Comma-separated partner mailboxes for partner-side notifications (new orders to review, access requests)')
param notificationsPartnerRecipients string = ''

@description('Teams incoming webhook (Workflows) URL for partner-side notifications as Adaptive Cards. Empty = Teams off. Secret.')
@secure()
param notificationsTeamsWebhookUrl string = ''

@description('Support chat (SUPPORT-01): where the assistant runs. Foundry = Claude deployed in a Microsoft Foundry resource; Anthropic = the Claude API directly.')
@allowed(['Foundry', 'Anthropic'])
param supportAssistantProvider string = 'Foundry'

@description('Foundry: name of the Microsoft Foundry resource (subdomain of https://<name>.services.ai.azure.com) with the Claude deployment. Empty = no assistant, every chat message opens a case.')
param supportAssistantFoundryResource string = ''

@description('Foundry (default): key of the Foundry resource; empty = the API signs in with its managed identity, which needs the Foundry User role (formerly Azure AI User) on the resource. Only with supportAssistantProvider=Anthropic is it a Claude API key. Secret.')
@secure()
param supportAssistantApiKey string = ''

@description('Foundry: full resource ID of the Microsoft Foundry resource (/subscriptions/<id>/resourceGroups/<rg>/providers/Microsoft.CognitiveServices/accounts/<name>). Optional: when it is in this resource group and subscription, the API identity gets the Foundry User role (formerly Azure AI User) on it, so the assistant signs in with the managed identity and no key. In another resource group or subscription nothing is assigned: run the az role assignment create command in docs/integrations/SUPPORT.md.')
param supportAssistantFoundryResourceId string = ''

@description('Foundry: name of the model deployment. Anthropic: model ID.')
param supportAssistantModel string = 'claude-opus-5-5'

@description('Send the organization\'s active subscriptions (product names and quantities) to the model so answers fit what the customer owns')
param supportAssistantIncludeSubscriptions bool = false

@description('ITSM connector for L2/L3 escalation: Webhook (any tool with inbound webhooks) or ServiceNow (Table API)')
@allowed(['Webhook', 'ServiceNow'])
param supportItsmProvider string = 'Webhook'

@description('ITSM webhook URL, or the ServiceNow instance (https://acme.service-now.com). Empty = connector off.')
param supportItsmUrl string = ''

@description('Name of the ITSM tool shown in the console, e.g. "Jira Service Management"')
param supportItsmDisplayName string = ''

@description('Webhook: header that authenticates the call, e.g. Authorization')
param supportItsmAuthHeaderName string = ''

@description('Webhook: value of the authentication header. Secret.')
@secure()
param supportItsmAuthHeaderValue string = ''

@description('Webhook: secret that signs the body (X-CSPCH-Signature: sha256=<hex HMAC>). Secret.')
@secure()
param supportItsmSigningSecret string = ''

@description('ServiceNow: integration user')
param supportItsmUsername string = ''

@description('ServiceNow: password of the integration user. Secret.')
@secure()
param supportItsmPassword string = ''

@description('Link to a ticket when the tool does not return one; {id} is replaced by the ticket ID')
param supportItsmTicketUrlTemplate string = ''

var prefix = 'cspch-${environment}'
var supportAssistantHasKey = !empty(supportAssistantApiKey)
var supportItsmEnabled = !empty(supportItsmUrl)
var supportEnv = concat([
  { name: 'Support__Assistant__Provider', value: supportAssistantProvider }
  { name: 'Support__Assistant__FoundryResource', value: supportAssistantFoundryResource }
  { name: 'Support__Assistant__Model', value: supportAssistantModel }
  { name: 'Support__Assistant__IncludeSubscriptions', value: string(supportAssistantIncludeSubscriptions) }
  { name: 'Support__Itsm__Enabled', value: string(supportItsmEnabled) }
  { name: 'Support__Itsm__Provider', value: supportItsmProvider }
  { name: 'Support__Itsm__Url', value: supportItsmUrl }
  { name: 'Support__Itsm__DisplayName', value: supportItsmDisplayName }
  { name: 'Support__Itsm__AuthHeaderName', value: supportItsmAuthHeaderName }
  { name: 'Support__Itsm__Username', value: supportItsmUsername }
  { name: 'Support__Itsm__TicketUrlTemplate', value: supportItsmTicketUrlTemplate }
], supportAssistantHasKey ? [{ name: 'Support__Assistant__ApiKey', secretRef: 'support-assistant-api-key' }] : [],
  !empty(supportItsmAuthHeaderValue) ? [{ name: 'Support__Itsm__AuthHeaderValue', secretRef: 'support-itsm-auth-header' }] : [],
  !empty(supportItsmSigningSecret) ? [{ name: 'Support__Itsm__SigningSecret', secretRef: 'support-itsm-signing-secret' }] : [],
  !empty(supportItsmPassword) ? [{ name: 'Support__Itsm__Password', secretRef: 'support-itsm-password' }] : [])
var supportSecrets = concat(
  supportAssistantHasKey ? [{ name: 'support-assistant-api-key', value: supportAssistantApiKey }] : [],
  !empty(supportItsmAuthHeaderValue) ? [{ name: 'support-itsm-auth-header', value: supportItsmAuthHeaderValue }] : [],
  !empty(supportItsmSigningSecret) ? [{ name: 'support-itsm-signing-secret', value: supportItsmSigningSecret }] : [],
  !empty(supportItsmPassword) ? [{ name: 'support-itsm-password', value: supportItsmPassword }] : [])
var pcAllowlist = empty(partnerCenterSubscriptionTenantIds) ? [] : split(partnerCenterSubscriptionTenantIds, ',')
var pcWriteAllowlist = empty(partnerCenterWriteTenantIds) ? [] : split(partnerCenterWriteTenantIds, ',')
var pcWriteAllowlistEnv = [for (tenantId, i) in pcWriteAllowlist: { name: 'PartnerCenter__Writes__TenantAllowlist__${i}', value: trim(tenantId) }]
var pcWriteEnv = concat([
  { name: 'PartnerCenter__Writes__Mode', value: partnerCenterWriteMode }
  { name: 'PartnerCenter__Writes__PartnerOnRecordAttestationAccepted', value: string(partnerCenterAttestationAccepted) }
  { name: 'PartnerCenter__Writes__AutoProvision', value: string(partnerCenterAutoProvision) }
  { name: 'PartnerCenter__Writes__AutoProvisionMaxOrderAgeHours', value: string(partnerCenterAutoProvisionMaxOrderAgeHours) }
  { name: 'PartnerCenter__Writes__SelfServiceDirectExecution', value: string(partnerCenterSelfServiceDirect) }
  { name: 'PartnerCenter__OnlineSync__SubscriptionIntervalMinutes', value: string(partnerCenterSubscriptionSyncMinutes) }
], pcWriteAllowlistEnv)
var billingStatementAllowlist = empty(billingStatementTenantIds) ? [] : split(billingStatementTenantIds, ',')
var billingStatementEnv = [for (tenantId, i) in billingStatementAllowlist: { name: 'Billing__StatementTenantIds__${i}', value: trim(tenantId) }]
var notificationRecipients = empty(notificationsPartnerRecipients) ? [] : split(notificationsPartnerRecipients, ',')
var notificationRecipientsEnv = [for (address, i) in notificationRecipients: { name: 'Notifications__PartnerRecipients__${i}', value: trim(address) }]
var notificationsTeamsEnabled = !empty(notificationsTeamsWebhookUrl)
// NOTIFY-EMAIL-01: ACS email only turns on when its resources are deployed here (otherwise the API would refuse to start
// without a sender and endpoint); the sender is the Azure managed domain's DoNotReply.
var notificationsEmailOn = notificationsEmailEnabled && (notificationsEmailProvider == 'Graph' || deployCommunicationServices)
var emailAllowlist = empty(notificationsEmailRecipientAllowlist) ? [] : split(notificationsEmailRecipientAllowlist, ',')
var emailAllowlistEnv = [for (address, i) in emailAllowlist: { name: 'Notifications__Email__RecipientAllowlist__${i}', value: trim(address) }]
var acsEmailEnv = deployCommunicationServices ? [
  { name: 'Notifications__Email__Sender', value: 'DoNotReply@${acsEmailDomain!.properties.mailFromSenderDomain}' }
  { name: 'Notifications__Email__AcsEndpoint', value: 'https://${acs!.properties.hostName}' }
] : []
var notificationsEnv = concat([
  { name: 'Notifications__BrandName', value: portalBrandName }
  { name: 'Branding__Name', value: portalBrandName }
  { name: 'Notifications__Email__Enabled', value: string(notificationsEmailOn) }
  { name: 'Notifications__Email__Provider', value: notificationsEmailProvider }
  { name: 'Notifications__Email__SenderUserId', value: notificationsEmailSender }
  { name: 'Notifications__Teams__Enabled', value: string(notificationsTeamsEnabled) }
], notificationsTeamsEnabled ? [{ name: 'Notifications__Teams__WebhookUrl', secretRef: 'teams-webhook-url' }] : [], notificationRecipientsEnv, acsEmailEnv, emailAllowlistEnv)
// ACCESS-AUTO-03: which app the access token is for (the portal itself with singleAppAuth) and the transitional audience.
var tokenAudience = singleAppAuth ? portalClientId : apiAudience
var portalApiScope = 'api://${tokenAudience}/access_as_user'
var legacyAudienceEnv = singleAppAuth && acceptLegacyApiAudience && !empty(apiAudience) && apiAudience != portalClientId ? [{ name: 'Authentication__EntraId__AdditionalAudiences__0', value: apiAudience }] : []
var pcAllowlistEnv = [for (tenantId, i) in pcAllowlist: { name: 'PartnerCenter__SubscriptionSyncTenantIds__${i}', value: trim(tenantId) }]
var webUrl = 'https://ca-${prefix}-web.${env.properties.defaultDomain}'
var apiUrl = 'https://ca-${prefix}-api.${env.properties.defaultDomain}'
var tags = {
  project: 'csp-commerce-hub'
  environment: environment
  managedBy: 'bicep'
}

// Built-in role definition IDs
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'
var kvSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'
// Foundry User, formerly Azure AI User: data access to the Foundry resource (Claude inference with Entra ID).
var foundryUserRoleId = '53ca6127-db72-4b80-b1b0-d745d6d5456d'

// NOTIFY-EMAIL-01: Communication and Email Service Owner, the built-in role Microsoft documents for sending email through
// Azure Communication Services with Microsoft Entra ID (assigned on the Communication Service resource only).
var communicationEmailOwnerRoleId = '09976791-48a7-449e-bb21-39d1a415f350'

// SUPPORT-02: the role on the Foundry resource is only assigned from here when the resource is in this resource group,
// where this deployment already assigns roles; elsewhere it is a documented manual step. The ID is padded so an empty or
// short value never indexes out of range.
var supportFoundryIdParts = concat(split(supportAssistantFoundryResourceId, '/'), ['', '', '', '', '', '', '', '', ''])
var supportFoundryInThisGroup = supportAssistantProvider == 'Foundry' && length(split(supportAssistantFoundryResourceId, '/')) == 9 && empty(supportFoundryIdParts[0]) && toLower(supportFoundryIdParts[1]) == 'subscriptions' && toLower(supportFoundryIdParts[2]) == toLower(subscription().subscriptionId) && toLower(supportFoundryIdParts[3]) == 'resourcegroups' && toLower(supportFoundryIdParts[4]) == toLower(resourceGroup().name) && toLower(supportFoundryIdParts[5]) == 'providers' && toLower(supportFoundryIdParts[6]) == 'microsoft.cognitiveservices' && toLower(supportFoundryIdParts[7]) == 'accounts' && !empty(supportFoundryIdParts[8])

resource log 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${prefix}-${uniqueSuffix}'
  location: location
  tags: tags
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 30
    workspaceCapping: { dailyQuotaGb: 1 }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${prefix}'
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: log.id
    DisableLocalAuth: false
  }
}

resource acr 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: 'acrcspch${environment}${uniqueSuffix}'
  location: location
  tags: tags
  sku: { name: 'Basic' }
  properties: { adminUserEnabled: false }
}

resource kv 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: 'kv-${prefix}-${take(uniqueSuffix, 8)}'
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    publicNetworkAccess: 'Enabled'
    accessPolicies: []
  }
}

// Identities are created before the apps so role assignments exist when the first revision pulls its image.
resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${prefix}-api'
  location: location
  tags: tags
}

// Database administrator used only by the migration job; the API identity never administers the server.
resource dbAdminIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = if (databaseLeastPrivilege) {
  name: 'id-${prefix}-dbadmin'
  location: location
  tags: tags
}

resource dbAdminAcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (databaseLeastPrivilege) {
  name: guid(acr.id, 'dbadmin', acrPullRoleId)
  scope: acr
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: dbAdminIdentity!.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource webIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${prefix}-web'
  location: location
  tags: tags
}

resource apiAcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(acr.id, apiIdentity.id, acrPullRoleId)
  scope: acr
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource webAcrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(acr.id, webIdentity.id, acrPullRoleId)
  scope: acr
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: webIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource apiKvSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(kv.id, apiIdentity.id, kvSecretsUserRoleId)
  scope: kv
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', kvSecretsUserRoleId)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

resource supportFoundry 'Microsoft.CognitiveServices/accounts@2024-10-01' existing = if (supportFoundryInThisGroup) {
  name: supportFoundryInThisGroup ? supportFoundryIdParts[8] : 'none'
}

// The support assistant calls Claude on Foundry with the API's managed identity (no key to rotate).
resource apiFoundryUser 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (supportFoundryInThisGroup) {
  name: guid(supportFoundry.id, apiIdentity.id, foundryUserRoleId)
  scope: supportFoundry
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', foundryUserRoleId)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// NOTIFY-EMAIL-01: Azure Communication Services Email for the license action notices. Everything behind
// deployCommunicationServices, so what-if shows it as one block. Azure managed domain (<guid>.azurecomm.net, no DNS to
// manage) with the DoNotReply sender; the API sends with its managed identity (no connection string, no access key).
resource acsEmail 'Microsoft.Communication/emailServices@2023-04-01' = if (deployCommunicationServices) {
  name: 'ecs-${prefix}'
  location: 'global'
  tags: tags
  properties: {
    dataLocation: communicationServicesDataLocation
  }
}

resource acsEmailDomain 'Microsoft.Communication/emailServices/domains@2023-04-01' = if (deployCommunicationServices) {
  parent: acsEmail
  name: 'AzureManagedDomain'
  location: 'global'
  tags: tags
  properties: {
    domainManagement: 'AzureManaged'
    userEngagementTracking: 'Disabled'
  }
}

resource acsEmailSender 'Microsoft.Communication/emailServices/domains/senderUsernames@2023-04-01' = if (deployCommunicationServices) {
  parent: acsEmailDomain
  name: 'donotreply'
  properties: {
    username: 'DoNotReply'
    displayName: portalBrandName
  }
}

resource acs 'Microsoft.Communication/communicationServices@2023-04-01' = if (deployCommunicationServices) {
  name: 'acs-${prefix}-${uniqueSuffix}'
  location: 'global'
  tags: tags
  properties: {
    dataLocation: communicationServicesDataLocation
    linkedDomains: [acsEmailDomain.id]
  }
}

resource apiAcsEmailSender 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (deployCommunicationServices) {
  name: guid(acs.id, apiIdentity.id, communicationEmailOwnerRoleId)
  scope: acs
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', communicationEmailOwnerRoleId)
    principalId: apiIdentity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// PostgreSQL with Entra-only authentication: no password exists. The API identity is the Entra administrator (dev only;
// production should use a least-privilege database role).
resource postgres 'Microsoft.DBforPostgreSQL/flexibleServers@2024-08-01' = {
  name: 'psql-${prefix}-${take(uniqueSuffix, 8)}'
  location: postgresLocation
  tags: tags
  sku: {
    name: 'Standard_B1ms'
    tier: 'Burstable'
  }
  properties: {
    version: '16'
    storage: {
      storageSizeGB: 32
      autoGrow: 'Disabled'
    }
    backup: {
      backupRetentionDays: 7
      geoRedundantBackup: 'Disabled'
    }
    highAvailability: { mode: 'Disabled' }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: subscription().tenantId
    }
    network: { publicNetworkAccess: 'Enabled' }
  }
}

// Allows Azure-hosted clients (Container Apps egress) only. Replace with private networking before production.
resource postgresAllowAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2024-08-01' = {
  parent: postgres
  name: 'AllowAzureServices'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
}

// Extensions the migrations may create (pg_trgm backs the ILIKE search indexes, Diagnóstico BE-02).
resource postgresExtensions 'Microsoft.DBforPostgreSQL/flexibleServers/configurations@2024-08-01' = {
  parent: postgres
  name: 'azure.extensions'
  properties: {
    value: 'PG_TRGM'
    source: 'user-override'
  }
  // PostgreSQL accepts one operation at a time (ServerIsBusy): serialize with the other server writes.
  dependsOn: [postgresDb, postgresAllowAzure]
}

resource postgresDb 'Microsoft.DBforPostgreSQL/flexibleServers/databases@2024-08-01' = {
  parent: postgres
  name: 'cspch'
  properties: {
    charset: 'UTF8'
    collation: 'en_US.utf8'
  }
}

module postgresAdmin 'modules/postgres-admin.bicep' = {
  name: 'postgres-admin'
  params: {
    serverName: postgres.name
    principalId: databaseLeastPrivilege ? dbAdminIdentity!.properties.principalId : apiIdentity.properties.principalId
    principalName: databaseLeastPrivilege ? dbAdminIdentity!.name : apiIdentity.name
    tenantId: subscription().tenantId
  }
  dependsOn: [postgresAllowAzure, postgresDb, postgresExtensions]
}

resource env 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${prefix}'
  location: location
  tags: tags
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: log.properties.customerId
        sharedKey: log.listKeys().primarySharedKey
      }
    }
  }
}

resource api 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: 'ca-${prefix}-api'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${apiIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: env.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        {
          server: acr.properties.loginServer
          identity: apiIdentity.id
        }
      ]
      secrets: concat([
        {
          name: 'appinsights-connection-string'
          value: appInsights.properties.ConnectionString
        }
      ], notificationsTeamsEnabled ? [
        {
          name: 'teams-webhook-url'
          value: notificationsTeamsWebhookUrl
        }
      ] : [], supportSecrets)
    }
    template: {
      containers: [
        {
          name: 'api'
          image: apiImage
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: concat([
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Dev' }
            { name: 'AZURE_CLIENT_ID', value: apiIdentity.properties.clientId }
            { name: 'ConnectionStrings__Postgres', value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${postgresDb.name};Username=${apiIdentity.name};Ssl Mode=Require' }
            { name: 'Database__UseEntraAuthentication', value: 'true' }
            // With least privilege the API cannot run DDL: migrations run in the migration job instead.
            { name: 'Database__MigrateOnStartup', value: string(!databaseLeastPrivilege) }
            { name: 'Authentication__EntraId__TenantId', value: entraTenantId }
            { name: 'Authentication__EntraId__Audience', value: tokenAudience }
            { name: 'Authentication__EntraId__AllowCustomerTenants', value: string(customerSelfService) }
            { name: 'CustomerAccess__LiveTenantLookup', value: string(customerLiveTenantLookup) }
            { name: 'PartnerCenter__Enabled', value: string(partnerCenterEnabled) }
            { name: 'Marketplace__LocalCurrency', value: localCurrency }
            { name: 'Billing__Enabled', value: string(billingEnabled) }
            { name: 'Gdap__Enabled', value: string(gdapEnabled) }
            { name: 'LicenseInsight__Enabled', value: string(licenseInsightEnabled) }
            { name: 'LicenseInsight__IncludeCopilot', value: string(licenseInsightIncludeCopilot) }
            // The portal app (one multi-tenant app) asks app-only tokens in each customer tenant with a federated credential
            // that trusts the API's managed identity: no secret.
            { name: 'LicenseInsight__Credential__ClientId', value: portalClientId }
            { name: 'LicenseInsight__Credential__ManagedIdentityClientId', value: apiIdentity.properties.clientId }
            { name: 'CustomerAccess__RequireActiveGdap', value: string(customerAccessRequireActiveGdap) }
            { name: 'Billing__AutoImport__Enabled', value: string(billingAutoImportEnabled) }
            { name: 'Billing__AutoImport__DayOfMonth', value: string(billingAutoImportDayOfMonth) }
            { name: 'Billing__AutoImport__PublishStatements', value: string(billingAutoImportPublishStatements) }
            { name: 'PartnerCenter__TenantId', value: entraTenantId }
            { name: 'PartnerCenter__ClientId', value: partnerCenterClientId }
            { name: 'PartnerCenter__ManagedIdentityClientId', value: apiIdentity.properties.clientId }
            { name: 'Cors__AllowedOrigins__0', value: webUrl }
            { name: 'Notifications__PortalBaseUrl', value: webUrl }
            { name: 'APPLICATIONINSIGHTS_CONNECTION_STRING', secretRef: 'appinsights-connection-string' }
          ], legacyAudienceEnv, pcAllowlistEnv, pcWriteEnv, billingStatementEnv, notificationsEnv, supportEnv)
          probes: [
            {
              type: 'Liveness'
              httpGet: { path: '/health', port: 8080 }
              periodSeconds: 30
            }
            {
              type: 'Readiness'
              httpGet: { path: '/health/ready', port: 8080 }
              initialDelaySeconds: 5
              periodSeconds: 15
              failureThreshold: 6
            }
          ]
        }
      ]
      // Safe to scale out: background jobs record their owner instance and recovery only touches work whose owner
      // stopped sending heartbeats (Codex review H01).
      scale: {
        minReplicas: apiMinReplicas
        maxReplicas: 2
      }
    }
  }
  dependsOn: [apiAcrPull, postgresAdmin]
}

// Runs pending migrations and grants the API identity DML-only access. Started by the release workflow before the API
// revision serves traffic: `az containerapp job start -n <name>`.
resource migrationJob 'Microsoft.App/jobs@2024-03-01' = if (deployApps && databaseLeastPrivilege) {
  name: 'job-${prefix}-migrate'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${dbAdminIdentity.id}': {} }
  }
  properties: {
    environmentId: env.id
    configuration: {
      triggerType: 'Manual'
      replicaTimeout: 900
      replicaRetryLimit: 0
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      registries: [
        {
          server: acr.properties.loginServer
          identity: dbAdminIdentity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: apiImage
          args: ['--migrate-only']
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
          env: [
            { name: 'AZURE_CLIENT_ID', value: dbAdminIdentity!.properties.clientId }
            { name: 'ConnectionStrings__Postgres', value: 'Host=${postgres.properties.fullyQualifiedDomainName};Database=${postgresDb.name};Username=${dbAdminIdentity!.name};Ssl Mode=Require' }
            { name: 'Database__UseEntraAuthentication', value: 'true' }
            { name: 'Database__ApplicationRole', value: apiIdentity.name }
            { name: 'Authentication__EntraId__TenantId', value: entraTenantId }
            { name: 'Authentication__EntraId__Audience', value: tokenAudience }
          ]
        }
      ]
    }
  }
  dependsOn: [dbAdminAcrPull, postgresAdmin]
}

resource web 'Microsoft.App/containerApps@2024-03-01' = if (deployApps) {
  name: 'ca-${prefix}-web'
  location: location
  tags: tags
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${webIdentity.id}': {} }
  }
  properties: {
    managedEnvironmentId: env.id
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: {
        external: true
        targetPort: 3000
        transport: 'auto'
        allowInsecure: false
      }
      registries: [
        {
          server: acr.properties.loginServer
          identity: webIdentity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'web'
          image: webImage
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [
            { name: 'PORTAL_API_BASE_URL', value: apiUrl }
            // 'organizations' lets users of any customer tenant sign in; the API decides who is allowed.
            { name: 'PORTAL_ENTRA_TENANT_ID', value: customerSelfService ? 'organizations' : entraTenantId }
            { name: 'PORTAL_ENTRA_CLIENT_ID', value: portalClientId }
            { name: 'PORTAL_ENTRA_API_SCOPE', value: portalApiScope }
            { name: 'PORTAL_BRAND_NAME', value: portalBrandName }
            { name: 'PORTAL_UI_SHELL', value: portalUiShell }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 2
      }
    }
  }
  dependsOn: [webAcrPull]
}

// Alerts go to subscription Owners through an action group (no personal e-mail addresses in code).
resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: 'ag-${prefix}'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: take('cspch${environment}', 12)
    enabled: true
    armRoleReceivers: [
      {
        name: 'owners'
        roleId: '8e3af657-a8ff-443c-a75c-2fe8c4bcb635'
        useCommonAlertSchema: true
      }
    ]
  }
}

resource api5xxAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = if (deployApps) {
  name: 'alert-${prefix}-api-5xx'
  location: 'global'
  tags: tags
  properties: {
    description: 'API returned more than 10 server errors in 5 minutes'
    severity: 2
    enabled: true
    scopes: [api.id]
    evaluationFrequency: 'PT1M'
    windowSize: 'PT5M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'server-errors'
          criterionType: 'StaticThresholdCriterion'
          metricNamespace: 'Microsoft.App/containerApps'
          metricName: 'Requests'
          dimensions: [{ name: 'statusCodeCategory', operator: 'Include', values: ['5xx'] }]
          operator: 'GreaterThan'
          threshold: 10
          timeAggregation: 'Total'
        }
      ]
    }
    actions: [{ actionGroupId: actionGroup.id }]
  }
}

resource apiRestartAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = if (deployApps) {
  name: 'alert-${prefix}-api-restarts'
  location: 'global'
  tags: tags
  properties: {
    description: 'API replicas restarted more than 3 times in 15 minutes'
    severity: 2
    enabled: true
    scopes: [api.id]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'restarts'
          criterionType: 'StaticThresholdCriterion'
          metricNamespace: 'Microsoft.App/containerApps'
          metricName: 'RestartCount'
          operator: 'GreaterThan'
          threshold: 3
          timeAggregation: 'Total'
        }
      ]
    }
    actions: [{ actionGroupId: actionGroup.id }]
  }
}

resource postgresCpuAlert 'Microsoft.Insights/metricAlerts@2018-03-01' = {
  name: 'alert-${prefix}-psql-cpu'
  location: 'global'
  tags: tags
  properties: {
    description: 'PostgreSQL CPU above 80% for 15 minutes'
    severity: 3
    enabled: true
    scopes: [postgres.id]
    evaluationFrequency: 'PT5M'
    windowSize: 'PT15M'
    criteria: {
      'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
      allOf: [
        {
          name: 'cpu'
          criterionType: 'StaticThresholdCriterion'
          metricNamespace: 'Microsoft.DBforPostgreSQL/flexibleServers'
          metricName: 'cpu_percent'
          operator: 'GreaterThan'
          threshold: 80
          timeAggregation: 'Average'
        }
      ]
    }
    actions: [{ actionGroupId: actionGroup.id }]
  }
}

resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'budget-${prefix}'
  properties: {
    category: 'Cost'
    amount: budgetAmount
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStartDate }
    notifications: {
      actual50: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactEmails: []
        contactRoles: ['Owner']
      }
      actual80: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: []
        contactRoles: ['Owner']
      }
      forecast100: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: []
        contactRoles: ['Owner']
      }
    }
  }
}

output registryName string = acr.name
output registryLoginServer string = acr.properties.loginServer
output containerAppsEnvironmentId string = env.id
output keyVaultName string = kv.name
output postgresServer string = postgres.properties.fullyQualifiedDomainName
output apiUrl string = deployApps ? 'https://${api!.properties.configuration.ingress.fqdn}' : ''
@description('True when this deployment assigned the Foundry User role on the support assistant\'s Foundry resource; false means it is a manual step (or not needed).')
output supportAssistantFoundryRoleAssigned bool = supportFoundryInThisGroup
@description('NOTIFY-EMAIL-01: endpoint of the Communication Services resource (empty when it is not deployed).')
output communicationServicesEndpoint string = deployCommunicationServices ? 'https://${acs!.properties.hostName}' : ''
@description('NOTIFY-EMAIL-01: sender of the license action notices (DoNotReply of the Azure managed domain).')
output notificationsEmailSender string = deployCommunicationServices ? 'DoNotReply@${acsEmailDomain!.properties.mailFromSenderDomain}' : ''
@description('Principal ID of the API identity, for the manual role assignment on a Foundry resource in another resource group.')
output apiPrincipalId string = apiIdentity.properties.principalId
output webUrl string = deployApps ? 'https://${web!.properties.configuration.ingress.fqdn}' : ''
