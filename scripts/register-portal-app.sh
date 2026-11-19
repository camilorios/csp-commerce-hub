#!/usr/bin/env bash
# Registers the portal (SPA) in Microsoft Entra ID and lets it call the API. Run by an Entra admin. Idempotent.
#  1. Exposes the delegated scope 'access_as_user' on the API app registration.
#  2. Creates the SPA app registration (PKCE, no secret) with redirect URIs for local dev and the dev portal.
#  3. Grants the SPA the API scope with tenant-wide admin consent.
#  4. Lists the SPA as a known client of the API (combined consent in customer tenants, AUTH-01).
#  5. Makes the API's access tokens carry wids (groupMembershipClaims=DirectoryRole, ACCESS-AUTO-01).
#  6. Stores the SPA client ID as the GitHub 'dev' environment variable ENTRA_PORTAL_CLIENT_ID.
# Partner users still need an app role (PlatformAdmin/PartnerOperator/FinanceAnalyst); customer users get in automatically
# as Global Administrators of their tenant (ACCESS-AUTO-01).
set -euo pipefail
export MSYS_NO_PATHCONV=1
# shellcheck source-path=SCRIPTDIR source=lib/entra-known-clients.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-known-clients.sh"
# shellcheck source-path=SCRIPTDIR source=lib/entra-wids.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-wids.sh"

API_APP_ID="${API_APP_ID:-260de6b2-077a-4abb-8605-e4c4fd0f8e98}"
PORTAL_APP_NAME="${PORTAL_APP_NAME:-csp-commerce-hub-portal-dev}"
PORTAL_URL="${PORTAL_URL:?Set PORTAL_URL to the deployed portal origin, e.g. https://ca-cspch-dev-web.<domain>}"
REPO="${REPO:-alberperez/csp-commerce-hub}"
SCOPE_ID="${SCOPE_ID:-7d4f6a3e-2b1c-4e8f-9a0d-5c6b7a8e9f01}"

API_OBJ="$(az ad app show --id "$API_APP_ID" --query id -o tsv)"
EXISTING_SCOPE="$(az ad app show --id "$API_APP_ID" --query "api.oauth2PermissionScopes[?value=='access_as_user'].id | [0]" -o tsv)"
if [[ -z "$EXISTING_SCOPE" ]]; then
  az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$API_OBJ" \
    --headers Content-Type=application/json --body "{
      \"api\": {
        \"requestedAccessTokenVersion\": 2,
        \"oauth2PermissionScopes\": [{
          \"id\": \"$SCOPE_ID\", \"value\": \"access_as_user\", \"type\": \"User\", \"isEnabled\": true,
          \"adminConsentDisplayName\": \"Access CSP Commerce Hub API\",
          \"adminConsentDescription\": \"Allows the portal to call the CSP Commerce Hub API on behalf of the signed-in user.\",
          \"userConsentDisplayName\": \"Access CSP Commerce Hub\",
          \"userConsentDescription\": \"Allows the portal to call the CSP Commerce Hub API on your behalf.\"
        }]
      }
    }"
  EXISTING_SCOPE="$SCOPE_ID"
fi

PORTAL_APP_ID="$(az ad app list --display-name "$PORTAL_APP_NAME" --query "[0].appId" -o tsv)"
if [[ -z "$PORTAL_APP_ID" ]]; then
  PORTAL_APP_ID="$(az ad app create --display-name "$PORTAL_APP_NAME" --sign-in-audience AzureADMyOrg --query appId -o tsv)"
fi
PORTAL_OBJ="$(az ad app show --id "$PORTAL_APP_ID" --query id -o tsv)"
az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$PORTAL_OBJ" \
  --headers Content-Type=application/json --body "{
    \"spa\": { \"redirectUris\": [\"http://localhost:3000/\", \"$PORTAL_URL/\"] },
    \"requiredResourceAccess\": [{
      \"resourceAppId\": \"$API_APP_ID\",
      \"resourceAccess\": [{ \"id\": \"$EXISTING_SCOPE\", \"type\": \"Scope\" }]
    }]
  }"
az ad sp show --id "$PORTAL_APP_ID" -o none 2>/dev/null || az ad sp create --id "$PORTAL_APP_ID" -o none
az ad app permission admin-consent --id "$PORTAL_APP_ID"
ensure_known_client_application "$API_APP_ID" "$PORTAL_APP_ID"
ensure_wids_claim "$API_APP_ID"

gh variable set ENTRA_PORTAL_CLIENT_ID -R "$REPO" -e dev -b "$PORTAL_APP_ID"
echo "Portal client ID: $PORTAL_APP_ID"
echo "Assign app roles to users in Enterprise applications > csp-commerce-hub-api-dev > Users and groups, then redeploy."
