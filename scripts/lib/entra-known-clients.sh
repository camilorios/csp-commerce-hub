# shellcheck shell=bash
# Shared by enable-customer-self-service.sh and register-portal-app.sh (AUTH-01). Source it; do not run it.
#
# ACCESS-AUTO-03: with ONE app (lib/entra-single-app.sh) the portal no longer asks for a token for a separate API app, so
# knownClientApplications is not needed any more and the scripts do not call ensure_known_client_application; it stays
# for the old two-app model only. admin_consent_url is still used.
#
# ensure_known_client_application <api-app-id> <client-app-id>
#   Adds <client-app-id> to api.knownClientApplications of the API app registration, keeping the clients already listed,
#   and verifies the result. Idempotent: does nothing when the client is already there.
#
# Why: with a multi-tenant API and a separate SPA, the first consent in a customer tenant is given to the portal app.
# Only when the API lists the portal as a known client does Entra show one combined consent prompt and create the
# service principal of the API in the customer tenant too. Without it the customer user gets AADSTS650052
# ("your organization lacks a service principal for csp-commerce-hub-api-dev").

known_client_applications() {
  az rest --method GET \
    --uri "https://graph.microsoft.com/v1.0/applications(appId='$1')?\$select=api" \
    --query "api.knownClientApplications[]" -o tsv | tr -d '\r'
}

ensure_known_client_application() {
  local api_app_id="$1" client_app_id="$2" existing body id
  existing="$(known_client_applications "$api_app_id")"

  if grep -qixF "$client_app_id" <<<"$existing"; then
    echo "knownClientApplications of $api_app_id already includes $client_app_id."
  else
    body="\"$client_app_id\""
    while IFS= read -r id; do
      [[ -n "$id" ]] && body="$body, \"$id\""
    done <<<"$existing"
    az rest --method PATCH \
      --uri "https://graph.microsoft.com/v1.0/applications(appId='$api_app_id')" \
      --headers Content-Type=application/json \
      --body "{ \"api\": { \"knownClientApplications\": [ $body ] } }"
    echo "Added $client_app_id to knownClientApplications of $api_app_id."
  fi

  if ! known_client_applications "$api_app_id" | grep -qixF "$client_app_id"; then
    echo "ERROR: $client_app_id is not in knownClientApplications of $api_app_id after the update." >&2
    return 1
  fi
}

# Admin consent URL for a customer tenant (GUID or domain); 'organizations' lets the admin's own sign-in pick it.
# admin_consent_url <portal-app-id> [tenant] [portal-url]: with the portal URL, Entra sends the administrator back to the
# portal (ACCESS-AUTO-02) instead of the app's first registered reply URL (http://localhost:3000/ in dev).
admin_consent_url() {
  local redirect=""
  if [[ -n "${3:-}" ]]; then
    redirect="&redirect_uri=$(printf '%s/' "${3%/}" | jq -sRr @uri)"
  fi
  echo "https://login.microsoftonline.com/${2:-organizations}/adminconsent?client_id=$1$redirect"
}
