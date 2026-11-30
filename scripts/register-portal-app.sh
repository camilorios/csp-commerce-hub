#!/usr/bin/env bash
# Registers the portal (SPA) in Microsoft Entra ID as the ONE app of CSP Commerce Hub (ACCESS-AUTO-03): the portal asks
# for an access token for itself, so the API accepts the portal's client ID as audience. Run by an Entra admin of the
# partner tenant, with jq. Idempotent.
#  1. Creates the SPA app registration (PKCE, no secret) with redirect URIs for local dev and the dev portal.
#  2. Exposes api://<portal>/access_as_user on the portal app itself, with v2 tokens (requestedAccessTokenVersion = 2).
#  3. Lists its own scope in its required permissions (not the old API app) and grants tenant-wide admin consent.
#  4. Makes its access tokens carry wids (groupMembershipClaims = DirectoryRole, ACCESS-AUTO-01).
#  5. Defines the partner roles on it, copied from the old API app when it exists (API_APP_ID; COPY_ROLE_ASSIGNMENTS=1
#     also copies who has each role).
#     LICENSE_INSIGHT_PERMISSIONS=1 also lists the Graph application permissions of LICENSE-INSIGHT-01 (off by default).
#  6. Stores the SPA client ID as the GitHub environment variable ENTRA_PORTAL_CLIENT_ID (when gh is available).
# Multi-tenant sign-in for customers: scripts/enable-customer-self-service.sh.
set -euo pipefail
export MSYS_NO_PATHCONV=1
# shellcheck source-path=SCRIPTDIR source=lib/entra-wids.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-wids.sh"
# shellcheck source-path=SCRIPTDIR source=lib/entra-single-app.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-single-app.sh"

API_APP_ID="${API_APP_ID:-260de6b2-077a-4abb-8605-e4c4fd0f8e98}"   # old separate API app; empty = none
PORTAL_APP_NAME="${PORTAL_APP_NAME:-csp-commerce-hub-portal-dev}"
PORTAL_URL="${PORTAL_URL:?Set PORTAL_URL to the deployed portal origin, e.g. https://ca-cspch-dev-web.<domain>}"
REPO="${REPO:-personal-org-all/csp-commerce-hub}"
GH_ENV="${GH_ENV:-dev}"
SCOPE_ID="${SCOPE_ID:-}"
COPY_ROLE_ASSIGNMENTS="${COPY_ROLE_ASSIGNMENTS:-0}"
# LICENSE-INSIGHT-01: 1 also requests the Graph application permissions of the license insight (off by default).
LICENSE_INSIGHT_PERMISSIONS="${LICENSE_INSIGHT_PERMISSIONS:-0}"

command -v jq >/dev/null || { echo "ERROR: jq is required (Azure Cloud Shell has it)." >&2; exit 1; }

# 1
PORTAL_APP_ID="$(az ad app list --display-name "$PORTAL_APP_NAME" --query "[0].appId" -o tsv | tr -d '\r')"
if [[ -z "$PORTAL_APP_ID" ]]; then
  PORTAL_APP_ID="$(az ad app create --display-name "$PORTAL_APP_NAME" --sign-in-audience AzureADMyOrg --query appId -o tsv | tr -d '\r')"
fi
PORTAL_OBJ="$(az ad app show --id "$PORTAL_APP_ID" --query id -o tsv | tr -d '\r')"
az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$PORTAL_OBJ" \
  --headers Content-Type=application/json --body "{
    \"spa\": { \"redirectUris\": [\"http://localhost:3000/\", \"${PORTAL_URL%/}/\"] }
  }"
# 2
ensure_self_api_scope "$PORTAL_APP_ID" "$SCOPE_ID"
# 3
ensure_self_resource_access "$PORTAL_APP_ID" "$SELF_SCOPE_ID" "$API_APP_ID"
if [[ "$LICENSE_INSIGHT_PERMISSIONS" != "0" ]]; then
  ensure_license_insight_graph_roles "$PORTAL_APP_ID"
fi
az ad sp show --id "$PORTAL_APP_ID" -o none 2>/dev/null || az ad sp create --id "$PORTAL_APP_ID" -o none
az ad app permission admin-consent --id "$PORTAL_APP_ID"
# 4
ensure_wids_claim "$PORTAL_APP_ID"
# 5
if [[ -n "$API_APP_ID" ]] && az ad app show --id "$API_APP_ID" -o none 2>/dev/null; then
  copy_app_roles "$API_APP_ID" "$PORTAL_APP_ID"
  if [[ "$COPY_ROLE_ASSIGNMENTS" != "0" ]]; then
    copy_role_assignments "$API_APP_ID" "$PORTAL_APP_ID"
  fi
else
  echo "No old API app: define the roles PlatformAdmin, PartnerOperator and FinanceAnalyst on $PORTAL_APP_ID (App roles)."
fi

# 6
if [[ "${SET_GH_VARS:-1}" != "0" ]] && command -v gh >/dev/null; then
  gh variable set ENTRA_PORTAL_CLIENT_ID -R "$REPO" -e "$GH_ENV" -b "$PORTAL_APP_ID"
fi
echo "Portal client ID: $PORTAL_APP_ID (also the API audience with singleAppAuth=true)."
echo "Assign app roles to partner staff in Enterprise applications > $PORTAL_APP_NAME > Users and groups, then redeploy."
