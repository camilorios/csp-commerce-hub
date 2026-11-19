# shellcheck shell=bash
# Shared by enable-customer-self-service.sh and register-portal-app.sh (ACCESS-AUTO-01). Source it; do not run it.
# ACCESS-AUTO-03: called with the PORTAL app (the one app whose access tokens the API accepts); before, the API app.
#
# ensure_wids_claim <api-app-id>
#   Makes the API app registration emit the "wids" claim (the user's active Entra directory roles, by template ID) in
#   the access tokens it receives, by setting groupMembershipClaims to "DirectoryRole" when it is empty/"None". Keeps
#   "All" or any value that already includes DirectoryRole. Any other value (e.g. "SecurityGroup") is left alone and the
#   function fails with instructions: changing it would change the groups claim other consumers may rely on.
#   Idempotent.
#
# Why: the portal admits a customer user only when their access token carries the Global Administrator template
# (62e90394-69f5-4237-9190-012177145e10) in wids. Without groupMembershipClaims including DirectoryRole, Entra omits wids
# and the API fails closed (reason WidsMissing). With PIM, wids only lists roles active when the token was issued.

group_membership_claims() {
  az rest --method GET \
    --uri "https://graph.microsoft.com/v1.0/applications(appId='$1')?\$select=groupMembershipClaims" \
    --query "groupMembershipClaims" -o tsv | tr -d '\r'
}

ensure_wids_claim() {
  local api_app_id="$1" current
  current="$(group_membership_claims "$api_app_id")"
  case "${current,,}" in
    ""|none|null)
      az rest --method PATCH \
        --uri "https://graph.microsoft.com/v1.0/applications(appId='$api_app_id')" \
        --headers Content-Type=application/json \
        --body '{ "groupMembershipClaims": "DirectoryRole" }'
      echo "groupMembershipClaims of $api_app_id set to DirectoryRole (wids claim)."
      ;;
    all|*directoryrole*)
      echo "groupMembershipClaims of $api_app_id is '$current': wids is already emitted."
      ;;
    *)
      echo "ERROR: groupMembershipClaims of $api_app_id is '$current'. Add DirectoryRole (or use All) in the app manifest" \
        "so access tokens carry wids (ACCESS-AUTO-01); left unchanged on purpose." >&2
      return 1
      ;;
  esac

  current="$(group_membership_claims "$api_app_id")"
  if [[ ! "${current,,}" =~ (all|directoryrole) ]]; then
    echo "ERROR: groupMembershipClaims of $api_app_id is '$current' after the update; wids would be missing." >&2
    return 1
  fi
}
