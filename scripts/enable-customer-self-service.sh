#!/usr/bin/env bash
# Switches the API and portal app registrations to multi-tenant so users of customer tenants can sign in (ADR 0005),
# lists the portal as a known client of the API (combined consent, AUTH-01) and enables CUSTOMER_SELF_SERVICE for the
# dev deployment. Run by an Entra admin of the partner tenant. Idempotent: safe to run again.
# The API still only accepts the partner tenant and customer tenants synced from Partner Center, and (ACCESS-AUTO-01)
# admits customer users only as Global Administrators of their tenant, read from the wids claim, which this script
# makes the API app emit (groupMembershipClaims=DirectoryRole).
set -euo pipefail
export MSYS_NO_PATHCONV=1
# shellcheck source-path=SCRIPTDIR source=lib/entra-known-clients.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-known-clients.sh"
# shellcheck source-path=SCRIPTDIR source=lib/entra-wids.sh
source "$(dirname "${BASH_SOURCE[0]}")/lib/entra-wids.sh"

API_APP_ID="${API_APP_ID:-260de6b2-077a-4abb-8605-e4c4fd0f8e98}"
PORTAL_APP_ID="${PORTAL_APP_ID:-ed6c0188-0a1a-4053-b307-788e5452229c}"
REPO="${REPO:-alberperez/csp-commerce-hub}"

az ad app update --id "$API_APP_ID" --sign-in-audience AzureADMultipleOrgs
az ad app update --id "$PORTAL_APP_ID" --sign-in-audience AzureADMultipleOrgs

# Combined consent: consenting to the portal in a customer tenant also creates the API's service principal there.
# Without this, customer users get AADSTS650052 (missing service principal of csp-commerce-hub-api-dev).
ensure_known_client_application "$API_APP_ID" "$PORTAL_APP_ID"

# ACCESS-AUTO-01: access tokens of the API must carry wids (active directory roles); without it nobody gets in.
ensure_wids_claim "$API_APP_ID"

for app in "$API_APP_ID" "$PORTAL_APP_ID"; do
  audience="$(az ad app show --id "$app" --query signInAudience -o tsv | tr -d '\r')"
  if [[ "$audience" != "AzureADMultipleOrgs" ]]; then
    echo "ERROR: signInAudience of $app is '$audience', expected AzureADMultipleOrgs." >&2
    exit 1
  fi
  echo "signInAudience of $app: $audience"
done

gh variable set CUSTOMER_SELF_SERVICE -R "$REPO" -e dev -b "true"
echo "Done. Redeploy dev (deploy-dev.yml) to apply."
echo "Customers' Global Administrators then enter automatically (with PIM: activate the role before signing in)."
echo "Each customer's Microsoft 365 admin consents once (for the whole organization) at:"
echo "  $(admin_consent_url "$PORTAL_APP_ID" "<customer-tenant-id-or-domain>" "${PORTAL_URL:-}")"
echo "(Set PORTAL_URL to the portal origin so Entra sends the administrator back to the portal; consent can take a few minutes.)"
