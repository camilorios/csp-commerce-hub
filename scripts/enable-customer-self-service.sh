#!/usr/bin/env bash
# Lets users of customer tenants sign in to the self-service portal (ADR 0005) with ONE multi-tenant Entra app
# (ACCESS-AUTO-03): the portal asks Microsoft Entra for an access token for itself (api://<portal-client-id>/access_as_user)
# instead of for a second API app, so a customer's first admin consent creates a single service principal and nothing
# has to be created by hand in the customer tenant (that is what failed with AADSTS650052).
#
# Run by an Entra admin of the PARTNER tenant (az login), with jq. Idempotent: safe to run again. It only changes the
# partner tenant's app registrations; nothing in customer tenants, Partner Center or Azure resources.
#   1. Portal app: signInAudience = AzureADMultipleOrgs.
#   2. Portal app: exposes api://<portal>/access_as_user, requestedAccessTokenVersion = 2.
#   3. Portal app: its required permissions list its own scope and no longer the old API app.
#      LICENSE_INSIGHT_PERMISSIONS=1 also lists Reports.Read.All, User.Read.All and Organization.Read.All (application, off by default).
#   4. Portal app: groupMembershipClaims = DirectoryRole, so its tokens carry wids (Global Administrator, ACCESS-AUTO-01).
#   5. Portal app: the partner roles (PlatformAdmin, PartnerOperator, FinanceAnalyst) and their assignments, copied from
#      the old API app (the "roles" claim now comes from the portal app).
#   6. Admin consent of the portal in the partner tenant (its own scope).
#   7. GitHub variables of the environment (only when gh is available and SET_GH_VARS != 0).
# The old API app (260de6b2-…) is not changed: tokens issued for it keep working while the API accepts that audience
# (acceptLegacyApiAudience=true, the default). The API still only accepts the partner tenant and customer tenants known to
# Partner Center, and admits customer users only as Global Administrators of their tenant (wids).
set -euo pipefail
export MSYS_NO_PATHCONV=1
# shellcheck source-path=SCRIPTDIR source=lib/entra-known-clients.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-known-clients.sh"
# shellcheck source-path=SCRIPTDIR source=lib/entra-wids.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-wids.sh"
# shellcheck source-path=SCRIPTDIR source=lib/entra-single-app.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-single-app.sh"

API_APP_ID="${API_APP_ID:-260de6b2-077a-4abb-8605-e4c4fd0f8e98}"   # old separate API app (legacy audience)
PORTAL_APP_ID="${PORTAL_APP_ID:-ed6c0188-0a1a-4053-b307-788e5452229c}"
REPO="${REPO:-personal-org-all/csp-commerce-hub}"
GH_ENV="${GH_ENV:-dev}"
COPY_ROLE_ASSIGNMENTS="${COPY_ROLE_ASSIGNMENTS:-1}"
# LICENSE-INSIGHT-01: 1 also requests the Graph application permissions of the license insight (off by default).
LICENSE_INSIGHT_PERMISSIONS="${LICENSE_INSIGHT_PERMISSIONS:-0}"

command -v jq >/dev/null || { echo "ERROR: jq is required (Azure Cloud Shell has it)." >&2; exit 1; }

# 1
az ad app update --id "$PORTAL_APP_ID" --sign-in-audience AzureADMultipleOrgs
# 2
ensure_self_api_scope "$PORTAL_APP_ID"
# 3
ensure_self_resource_access "$PORTAL_APP_ID" "$SELF_SCOPE_ID" "$API_APP_ID"
if [[ "$LICENSE_INSIGHT_PERMISSIONS" != "0" ]]; then
  ensure_license_insight_graph_roles "$PORTAL_APP_ID"
fi
# 4
ensure_wids_claim "$PORTAL_APP_ID"
# 5
copy_app_roles "$API_APP_ID" "$PORTAL_APP_ID"
if [[ "$COPY_ROLE_ASSIGNMENTS" != "0" ]]; then
  copy_role_assignments "$API_APP_ID" "$PORTAL_APP_ID"
fi
# 6
az ad sp show --id "$PORTAL_APP_ID" -o none 2>/dev/null || az ad sp create --id "$PORTAL_APP_ID" -o none
az ad app permission admin-consent --id "$PORTAL_APP_ID"

verify_single_app "$PORTAL_APP_ID"

# 7
if [[ "${SET_GH_VARS:-1}" != "0" ]] && command -v gh >/dev/null; then
  gh variable set CUSTOMER_SELF_SERVICE -R "$REPO" -e "$GH_ENV" -b "true"
  gh variable set ENTRA_SINGLE_APP -R "$REPO" -e "$GH_ENV" -b "true"
  echo "GitHub variables CUSTOMER_SELF_SERVICE=true and ENTRA_SINGLE_APP=true set in environment $GH_ENV."
else
  echo "Set these deployment parameters yourself: customerSelfService=true singleAppAuth=true (acceptLegacyApiAudience=true while migrating)."
fi

echo
echo "Done. Next (docs/deployment/AZURE-DEPLOYMENT.md, «Una sola app»):"
echo "  - Deploy with singleAppAuth=true: the portal asks api://$PORTAL_APP_ID/access_as_user and the API accepts"
echo "    audience $PORTAL_APP_ID (and $API_APP_ID while acceptLegacyApiAudience=true)."
echo "  - Partner staff: their roles are now read from the enterprise application of the portal; sign out and in."
echo "Each customer's Global Administrator signs in (or consents once for the whole organization) at:"
echo "  $(admin_consent_url "$PORTAL_APP_ID" "<customer-tenant-id-or-domain>" "${PORTAL_URL:-}")"
echo "(Set PORTAL_URL to the portal origin so Entra sends the administrator back to the portal; consent can take a few minutes.)"
