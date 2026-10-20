#!/usr/bin/env bash
# Switches the API and portal app registrations to multi-tenant so users of customer tenants can sign in (ADR 0005),
# then enables CUSTOMER_SELF_SERVICE for the dev deployment. Run by an Entra admin. Idempotent.
# The API still only accepts the partner tenant and customer tenants synced from Partner Center.
set -euo pipefail
export MSYS_NO_PATHCONV=1

API_APP_ID="${API_APP_ID:-260de6b2-077a-4abb-8605-e4c4fd0f8e98}"
PORTAL_APP_ID="${PORTAL_APP_ID:-ed6c0188-0a1a-4053-b307-788e5452229c}"
REPO="${REPO:-alberperez/csp-commerce-hub}"

az ad app update --id "$API_APP_ID" --sign-in-audience AzureADMultipleOrgs
az ad app update --id "$PORTAL_APP_ID" --sign-in-audience AzureADMultipleOrgs

az ad app show --id "$API_APP_ID" --query "{api:signInAudience}" -o tsv
az ad app show --id "$PORTAL_APP_ID" --query "{portal:signInAudience}" -o tsv

gh variable set CUSTOMER_SELF_SERVICE -R "$REPO" -e dev -b "true"
echo "Done. Redeploy dev (deploy-dev.yml) to apply."
