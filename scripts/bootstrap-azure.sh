#!/usr/bin/env bash
# One-time dev bootstrap, run by a subscription Owner. Idempotent.
# Reuses the existing shared GitHub OIDC identity 'id-csp-' (rg-csp-analytics-dev), as approved by the project owner,
# and adds a federated credential for this repository's 'dev' environment.
# Creates no billable resources itself: infrastructure is deployed by the 'Deploy to Azure (dev)' workflow.
set -euo pipefail

SUBSCRIPTION="${SUBSCRIPTION:-az-ccoetrans-jun01-2026-dev-1000USD-01-gt}"
LOCATION="${LOCATION:-eastus2}"
RG="${RG:-rg-csp-commerce-hub-dev}"
DEPLOY_IDENTITY="${DEPLOY_IDENTITY:-id-csp-}"
DEPLOY_IDENTITY_RG="${DEPLOY_IDENTITY_RG:-rg-csp-analytics-dev}"
REPO="${REPO:-personal-org-all/csp-commerce-hub}"
GH_ENV="${GH_ENV:-dev}"
API_APP_NAME="${API_APP_NAME:-csp-commerce-hub-api-dev}"

az account set --subscription "$SUBSCRIPTION"
SUB_ID="$(az account show --query id -o tsv)"
TENANT_ID="$(az account show --query tenantId -o tsv)"
echo "Subscription $SUB_ID, tenant $TENANT_ID"

# 1. Resource group
az group create -n "$RG" -l "$LOCATION" --tags project=csp-commerce-hub environment=dev managedBy=bicep -o none

# 2. Entra app registration for the API (token audience + app roles). No secret is created.
APP_ID="$(az ad app list --display-name "$API_APP_NAME" --query "[0].appId" -o tsv)"
if [[ -z "$APP_ID" ]]; then
  ROLES_FILE="$(mktemp)"
  cat > "$ROLES_FILE" <<'EOF'
[
 {"allowedMemberTypes":["User"],"description":"Full platform administration","displayName":"Platform Admin","isEnabled":true,"value":"PlatformAdmin","id":"6f1c8f52-5c1e-4c1e-9d0e-1a0000000001"},
 {"allowedMemberTypes":["User"],"description":"Manage customer organizations and Partner Center sync","displayName":"Partner Operator","isEnabled":true,"value":"PartnerOperator","id":"6f1c8f52-5c1e-4c1e-9d0e-1a0000000002"},
 {"allowedMemberTypes":["User"],"description":"Read access to all organizations for finance","displayName":"Finance Analyst","isEnabled":true,"value":"FinanceAnalyst","id":"6f1c8f52-5c1e-4c1e-9d0e-1a0000000003"}
]
EOF
  APP_ID="$(az ad app create --display-name "$API_APP_NAME" --sign-in-audience AzureADMyOrg --app-roles @"$ROLES_FILE" --query appId -o tsv)"
  rm -f "$ROLES_FILE"
fi
APP_OBJ="$(az ad app show --id "$APP_ID" --query id -o tsv)"
az ad app update --id "$APP_ID" --identifier-uris "api://$APP_ID"
# v2 tokens: the 'aud' claim is the application ID, which the API validates.
az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$APP_OBJ" \
  --headers Content-Type=application/json --body '{"api":{"requestedAccessTokenVersion":2}}'
az ad sp show --id "$APP_ID" -o none 2>/dev/null || az ad sp create --id "$APP_ID" -o none

# 3. Federated credential on the shared deploy identity (GitHub immutable subject format for this repo).
REPO_ID="$(gh api "repos/$REPO" -q .id)"
OWNER_ID="$(gh api "users/${REPO%%/*}" -q .id)"
SUBJECT="repo:${REPO%%/*}@${OWNER_ID}/${REPO##*/}@${REPO_ID}:environment:${GH_ENV}"
if ! az identity federated-credential show -g "$DEPLOY_IDENTITY_RG" --identity-name "$DEPLOY_IDENTITY" -n github-csp-commerce-hub-dev -o none 2>/dev/null; then
  az identity federated-credential create -g "$DEPLOY_IDENTITY_RG" --identity-name "$DEPLOY_IDENTITY" \
    -n github-csp-commerce-hub-dev --issuer https://token.actions.githubusercontent.com \
    --subject "$SUBJECT" --audiences api://AzureADTokenExchange -o none
fi

# 4. The deploy identity already has Contributor on the subscription; Bicep also creates role assignments
#    (AcrPull, Key Vault Secrets User) inside this resource group only.
DEPLOY_CLIENT_ID="$(az identity show -g "$DEPLOY_IDENTITY_RG" -n "$DEPLOY_IDENTITY" --query clientId -o tsv)"
DEPLOY_PRINCIPAL_ID="$(az identity show -g "$DEPLOY_IDENTITY_RG" -n "$DEPLOY_IDENTITY" --query principalId -o tsv)"
az role assignment create --assignee-object-id "$DEPLOY_PRINCIPAL_ID" --assignee-principal-type ServicePrincipal \
  --role "Role Based Access Control Administrator" --scope "/subscriptions/$SUB_ID/resourceGroups/$RG" -o none

# 5. GitHub environment and variables (IDs only; nothing secret).
gh api -X PUT "repos/$REPO/environments/$GH_ENV" -o /dev/null
gh variable set AZURE_CLIENT_ID -R "$REPO" -e "$GH_ENV" -b "$DEPLOY_CLIENT_ID"
gh variable set AZURE_TENANT_ID -R "$REPO" -e "$GH_ENV" -b "$TENANT_ID"
gh variable set AZURE_SUBSCRIPTION_ID -R "$REPO" -e "$GH_ENV" -b "$SUB_ID"
gh variable set ENTRA_API_AUDIENCE -R "$REPO" -e "$GH_ENV" -b "$APP_ID"

echo "Done. Federated subject: $SUBJECT"
echo "Validate:  az deployment group what-if -g $RG -f infra/main.bicep -p deployApps=false apiAudience=$APP_ID"
echo "Deploy:    gh workflow run deploy-dev.yml -R $REPO --ref <branch>"
