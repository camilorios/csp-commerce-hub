#!/usr/bin/env bash
# Creates the Entra app used by the API to call Partner Center (app-only, read-only use) WITHOUT secrets:
# the API's user-assigned managed identity is trusted through a federated identity credential.
# Run by an Entra admin in the partner tenant. Idempotent. Afterwards, register the app in Partner Center
# (Account settings > App management > Add existing native app) and set PARTNER_CENTER_ENABLED=true.
set -euo pipefail
export MSYS_NO_PATHCONV=1

APP_NAME="${APP_NAME:-csp-commerce-hub-partnercenter-dev}"
RG="${RG:-rg-csp-commerce-hub-dev}"
API_IDENTITY="${API_IDENTITY:-id-cspch-dev-api}"
REPO="${REPO:-personal-org-all/csp-commerce-hub}"
TEST_TENANT_IDS="${TEST_TENANT_IDS:?Set TEST_TENANT_IDS to the test customer tenant ID(s), comma-separated}"
PARTNER_CENTER_API_APP_ID="fa3d9a0c-3fb0-42cc-9193-47c7ecd2edbd"       # Microsoft Partner Center
USER_IMPERSONATION_SCOPE_ID="1cebfa2a-fb4d-419e-b5f9-839b4383e05a"     # verified in this tenant on 2026-10-19

TENANT_ID="$(az account show --query tenantId -o tsv)"

APP_ID="$(az ad app list --display-name "$APP_NAME" --query "[0].appId" -o tsv)"
if [[ -z "$APP_ID" ]]; then
  APP_ID="$(az ad app create --display-name "$APP_NAME" --sign-in-audience AzureADMyOrg --query appId -o tsv)"
fi
APP_OBJ="$(az ad app show --id "$APP_ID" --query id -o tsv)"

# Partner Center API permission (needed for App+User flows later; app-only access is granted in Partner Center itself).
az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$APP_OBJ" --headers Content-Type=application/json \
  --body "{\"requiredResourceAccess\":[{\"resourceAppId\":\"$PARTNER_CENTER_API_APP_ID\",\"resourceAccess\":[{\"id\":\"$USER_IMPERSONATION_SCOPE_ID\",\"type\":\"Scope\"}]}]}"
az ad sp show --id "$APP_ID" -o none 2>/dev/null || az ad sp create --id "$APP_ID" -o none
az ad app permission admin-consent --id "$APP_ID"

# Secretless: the API managed identity's token is accepted as this app's client assertion.
MI_PRINCIPAL_ID="$(az identity show -g "$RG" -n "$API_IDENTITY" --query principalId -o tsv)"
if [[ -z "$(az ad app federated-credential list --id "$APP_ID" --query "[?name=='api-managed-identity'].name" -o tsv)" ]]; then
  az ad app federated-credential create --id "$APP_ID" --parameters "{
    \"name\": \"api-managed-identity\",
    \"issuer\": \"https://login.microsoftonline.com/$TENANT_ID/v2.0\",
    \"subject\": \"$MI_PRINCIPAL_ID\",
    \"audiences\": [\"api://AzureADTokenExchange\"],
    \"description\": \"CSP Commerce Hub API (dev) managed identity\"
  }" -o none
fi

gh variable set PARTNER_CENTER_CLIENT_ID -R "$REPO" -e dev -b "$APP_ID"
gh variable set PARTNER_CENTER_TEST_TENANT_IDS -R "$REPO" -e dev -b "$TEST_TENANT_IDS"
gh variable set PARTNER_CENTER_ENABLED -R "$REPO" -e dev -b "false"

echo "App ID: $APP_ID (no secrets or certificates)"
echo "Next: Partner Center > Account settings > App management > Add existing native app > $APP_ID"
echo "Then: gh variable set PARTNER_CENTER_ENABLED -R $REPO -e dev -b true  and redeploy."
