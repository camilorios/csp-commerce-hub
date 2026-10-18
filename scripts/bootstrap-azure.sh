#!/usr/bin/env bash
set -euo pipefail
# Run locally with Azure CLI. This creates billable Azure resources.
SUBSCRIPTION="${SUBSCRIPTION:-az-ccoetrans-jun01-2026-dev-1000USD-01-gt}"
LOCATION="${LOCATION:-eastus2}"
RG="${RG:-rg-csp-commerce-hub-dev}"
APP="${APP:-ca-cspch-api-dev}"
OWNER="${GITHUB_OWNER:-alberperez}"
REPO="${GITHUB_REPO:-csp-commerce-hub}"
ENVIRONMENT="${GITHUB_ENVIRONMENT:-dev}"
az account set --subscription "$SUBSCRIPTION"
SUB_ID="$(az account show --query id -o tsv)"
TENANT_ID="$(az account show --query tenantId -o tsv)"
echo "Subscription: $SUB_ID; tenant: $TENANT_ID; region: $LOCATION"
az group create -n "$RG" -l "$LOCATION" -o none
az deployment group what-if -g "$RG" -f infra/main.bicep -p location="$LOCATION" environment=dev
read -r -p "Apply infrastructure and create billable resources? Type DEPLOY: " CONFIRM
[[ "$CONFIRM" == "DEPLOY" ]] || { echo "Cancelled"; exit 1; }
az deployment group create -g "$RG" -f infra/main.bicep -p location="$LOCATION" environment=dev -o none
ACR="$(az deployment group show -g "$RG" -n main --query properties.outputs.registryName.value -o tsv)"
CAE="$(az deployment group show -g "$RG" -n main --query properties.outputs.containerAppsEnvironmentId.value -o tsv)"
az extension add --name containerapp --upgrade --yes >/dev/null
if ! az containerapp show -g "$RG" -n "$APP" >/dev/null 2>&1; then
  az containerapp create -g "$RG" -n "$APP" --environment "$CAE" --image mcr.microsoft.com/azuredocs/containerapps-helloworld:latest --target-port 80 --ingress external --system-assigned -o none
fi
APP_PRINCIPAL="$(az containerapp show -g "$RG" -n "$APP" --query identity.principalId -o tsv)"
ACR_ID="$(az acr show -g "$RG" -n "$ACR" --query id -o tsv)"
az role assignment create --assignee-object-id "$APP_PRINCIPAL" --assignee-principal-type ServicePrincipal --role AcrPull --scope "$ACR_ID" -o none || true
az containerapp registry set -g "$RG" -n "$APP" --server "${ACR}.azurecr.io" --identity system -o none
IDENTITY_NAME="id-cspch-gh-dev"
if ! az identity show -g "$RG" -n "$IDENTITY_NAME" >/dev/null 2>&1; then
  az identity create -g "$RG" -n "$IDENTITY_NAME" -l "$LOCATION" -o none
fi
CLIENT_ID="$(az identity show -g "$RG" -n "$IDENTITY_NAME" --query clientId -o tsv)"
PRINCIPAL_ID="$(az identity show -g "$RG" -n "$IDENTITY_NAME" --query principalId -o tsv)"
IDENTITY_ID="$(az identity show -g "$RG" -n "$IDENTITY_NAME" --query id -o tsv)"
SUBJECT="repo:${OWNER}/${REPO}:environment:${ENVIRONMENT}"
if ! az identity federated-credential show -g "$RG" --identity-name "$IDENTITY_NAME" -n github-dev >/dev/null 2>&1; then
  az identity federated-credential create -g "$RG" --identity-name "$IDENTITY_NAME" -n github-dev --issuer https://token.actions.githubusercontent.com --subject "$SUBJECT" --audiences api://AzureADTokenExchange -o none
fi
# Contributor scope is restricted to this project's resource group, not the subscription.
az role assignment create --assignee-object-id "$PRINCIPAL_ID" --assignee-principal-type ServicePrincipal --role Contributor --scope "/subscriptions/${SUB_ID}/resourceGroups/${RG}" -o none || true
az role assignment create --assignee-object-id "$PRINCIPAL_ID" --assignee-principal-type ServicePrincipal --role AcrPush --scope "$ACR_ID" -o none || true
echo "GitHub environment required: $ENVIRONMENT"
echo "GitHub environment variables:"
printf 'AZURE_CLIENT_ID=%s\nAZURE_TENANT_ID=%s\nAZURE_SUBSCRIPTION_ID=%s\nAZURE_RESOURCE_GROUP=%s\nAZURE_ACR_NAME=%s\nAZURE_CONTAINER_APP=%s\n' "$CLIENT_ID" "$TENANT_ID" "$SUB_ID" "$RG" "$ACR" "$APP"
echo "Identity resource: $IDENTITY_ID"
echo "Configure GitHub environment dev with required reviewers before enabling deployment."
