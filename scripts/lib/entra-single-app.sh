# shellcheck shell=bash
# ACCESS-AUTO-03: one Entra app for the portal and its API. Shared by enable-customer-self-service.sh and
# register-portal-app.sh. Source it; do not run it. Every function is idempotent and only adds what is missing.
# Needs az (signed in to the partner tenant as an Entra admin) and jq.
#
# Why: with a separate API app (260de6b2-… in dev) the portal asks Entra for a token for a SECOND app. In a customer
# tenant where that second app has no service principal the sign-in fails with AADSTS650052, and creating it by hand in
# every customer tenant is not an option. With one app the portal asks a token for itself
# (api://{portal-client-id}/access_as_user): the customer's first admin consent creates the ONE service principal, alone.
#
# ensure_self_api_scope <app-id> [scope-id]
#   identifierUris includes api://<app-id>; api.oauth2PermissionScopes includes "access_as_user" (kept if it exists, the
#   other scopes untouched); api.requestedAccessTokenVersion = 2 (v2 tokens: iss https://login.microsoftonline.com/{tid}/v2.0,
#   aud = <app-id>). Sets SELF_SCOPE_ID to the id of access_as_user.
# ensure_self_resource_access <app-id> <scope-id> [legacy-api-app-id]
#   requiredResourceAccess lists the app's own access_as_user (so the admin consent grants it) and no longer lists the
#   legacy API app (asking for it at consent is what fails with AADSTS650052). Other resources (e.g. Graph) are kept.
# copy_app_roles <from-app-id> <to-app-id>
#   The partner roles (PlatformAdmin, PartnerOperator, FinanceAnalyst…) of the old API app are defined on the portal app
#   too, by value: the "roles" claim now comes from the portal app.
# copy_role_assignments <from-app-id> <to-app-id>
#   Who has each role on the old API's enterprise app gets the same role on the portal's enterprise app (partner tenant).
# ensure_license_insight_graph_roles <app-id>
#   LICENSE-INSIGHT-01 (off unless the caller asks, LICENSE_INSIGHT_PERMISSIONS=1): requiredResourceAccess of Microsoft
#   Graph also lists the APPLICATION permissions Reports.Read.All, User.Read.All and Organization.Read.All (type Role), so
#   the existing adminconsent link of each customer grants them. Other Graph permissions are kept. Customers that already
#   consented must consent again (docs/integrations/LICENSE-INSIGHT.md).
# verify_single_app <app-id>
#   Fails unless the app is multi-tenant, emits v2 tokens and wids, and exposes access_as_user at api://<app-id>.

GRAPH="${GRAPH:-https://graph.microsoft.com/v1.0}"

_app_object_id() {
  az ad app show --id "$1" --query id -o tsv | tr -d '\r'
}

_new_guid() {
  python3 -c 'import uuid; print(uuid.uuid4())'
}

ensure_self_api_scope() {
  local app_id="$1" wanted_id="${2:-}" obj current uris scope_id api body
  obj="$(_app_object_id "$app_id")"
  current="$(az rest --method GET --uri "$GRAPH/applications/$obj?\$select=identifierUris,api")"

  uris="$(jq -c --arg u "api://$app_id" '(.identifierUris // []) | if index($u) then . else . + [$u] end' <<<"$current")"
  scope_id="$(jq -r '(.api.oauth2PermissionScopes // []) | map(select(.value == "access_as_user")) | .[0].id // empty' <<<"$current")"
  if [[ -z "$scope_id" ]]; then
    scope_id="${wanted_id:-$(_new_guid)}"
  fi
  # The whole api object goes back (Graph replaces complex values): only the token version and the new scope change.
  api="$(jq -c --arg id "$scope_id" '
    (.api // {}) as $api
    | $api
    | .requestedAccessTokenVersion = 2
    | .oauth2PermissionScopes = (
        ($api.oauth2PermissionScopes // [])
        | if any(.value == "access_as_user") then . else . + [{
            id: $id, value: "access_as_user", type: "User", isEnabled: true,
            adminConsentDisplayName: "Access CSP Commerce Hub",
            adminConsentDescription: "Allows the portal to call the CSP Commerce Hub API on behalf of the signed-in user.",
            userConsentDisplayName: "Access CSP Commerce Hub",
            userConsentDescription: "Allows the portal to call CSP Commerce Hub on your behalf."
          }] end)' <<<"$current")"
  body="$(jq -nc --argjson uris "$uris" --argjson api "$api" '{ identifierUris: $uris, api: $api }')"
  az rest --method PATCH --uri "$GRAPH/applications/$obj" --headers Content-Type=application/json --body "$body"
  SELF_SCOPE_ID="$scope_id"
  echo "App $app_id exposes api://$app_id/access_as_user (scope $scope_id), requestedAccessTokenVersion = 2."
}

ensure_self_resource_access() {
  local app_id="$1" scope_id="$2" legacy_api="${3:-}" obj current rra
  obj="$(_app_object_id "$app_id")"
  current="$(az rest --method GET --uri "$GRAPH/applications/$obj?\$select=requiredResourceAccess")"
  rra="$(jq -c --arg self "$app_id" --arg scope "$scope_id" --arg legacy "$legacy_api" '
    [(.requiredResourceAccess // [])[] | select(.resourceAppId != $self and ($legacy == "" or .resourceAppId != $legacy))]
    + [{ resourceAppId: $self, resourceAccess: [{ id: $scope, type: "Scope" }] }]' <<<"$current")"
  az rest --method PATCH --uri "$GRAPH/applications/$obj" --headers Content-Type=application/json \
    --body "$(jq -nc --argjson rra "$rra" '{ requiredResourceAccess: $rra }')"
  echo "requiredResourceAccess of $app_id: its own access_as_user${legacy_api:+, without the legacy API $legacy_api}."
}

GRAPH_APP_ID="00000003-0000-0000-c000-000000000000"
# Application permission (app role) IDs of Microsoft Graph, from https://learn.microsoft.com/graph/permissions-reference.
LICENSE_INSIGHT_GRAPH_ROLES=(
  "230c1aed-a721-4c5d-9cb4-a90514e508ef" # Reports.Read.All
  "df021288-bdef-4463-88db-98f22de89214" # User.Read.All
  "498476ce-e0fe-48b0-b801-37ba7e2685c6" # Organization.Read.All
)

ensure_license_insight_graph_roles() {
  local app_id="$1" obj current roles rra
  obj="$(_app_object_id "$app_id")"
  current="$(az rest --method GET --uri "$GRAPH/applications/$obj?\$select=requiredResourceAccess")"
  roles="$(printf '%s\n' "${LICENSE_INSIGHT_GRAPH_ROLES[@]}" | jq -R . | jq -sc 'map({ id: ., type: "Role" })')"
  rra="$(jq -c --arg graph "$GRAPH_APP_ID" --argjson roles "$roles" '
    (.requiredResourceAccess // []) as $rra
    | if any($rra[]; .resourceAppId == $graph) then
        [$rra[] | if .resourceAppId == $graph
                  then .resourceAccess = ((.resourceAccess // []) + [$roles[] as $r | select(([.resourceAccess[]? | select(.id == $r.id and .type == "Role")] | length) == 0) | $r])
                  else . end]
      else $rra + [{ resourceAppId: $graph, resourceAccess: $roles }] end' <<<"$current")"
  az rest --method PATCH --uri "$GRAPH/applications/$obj" --headers Content-Type=application/json \
    --body "$(jq -nc --argjson rra "$rra" '{ requiredResourceAccess: $rra }')"
  echo "requiredResourceAccess of $app_id: Graph application permissions Reports.Read.All, User.Read.All and Organization.Read.All (LICENSE-INSIGHT-01)."
}

copy_app_roles() {
  local from_app="$1" to_app="$2" from_roles to_obj to_current merged role_id value
  from_roles="$(az ad app show --id "$from_app" --query "appRoles" -o json)"
  to_obj="$(_app_object_id "$to_app")"
  to_current="$(az ad app show --id "$to_app" --query "appRoles" -o json)"
  merged="$to_current"
  while IFS= read -r value; do
    [[ -z "$value" ]] && continue
    if jq -e --arg v "$value" 'any(.[]; .value == $v)' <<<"$merged" >/dev/null; then
      continue
    fi
    role_id="$(jq -r --arg v "$value" '.[] | select(.value == $v) | .id' <<<"$from_roles")"
    # Same id when free on the target, so the role reads the same in both apps; a new one otherwise.
    if jq -e --arg id "$role_id" 'any(.[]; .id == $id)' <<<"$merged" >/dev/null; then
      role_id="$(_new_guid)"
    fi
    merged="$(jq -c --argjson role "$(jq -c --arg v "$value" --arg id "$role_id" '.[] | select(.value == $v) | .id = $id' <<<"$from_roles")" \
      '. + [$role]' <<<"$merged")"
    echo "App role $value added to $to_app."
  done < <(jq -r '.[] | select(.isEnabled == true and .value != null) | .value' <<<"$from_roles" | tr -d '\r')
  if [[ "$merged" != "$to_current" ]]; then
    az rest --method PATCH --uri "$GRAPH/applications/$to_obj" --headers Content-Type=application/json \
      --body "$(jq -nc --argjson roles "$merged" '{ appRoles: $roles }')"
  fi
  echo "App roles of $to_app: $(jq -r '[.[].value] | join(", ")' <<<"$merged")."
}

copy_role_assignments() {
  local from_app="$1" to_app="$2" from_sp to_sp from_roles to_roles existing assignments count=0
  from_sp="$(az ad sp show --id "$from_app" --query id -o tsv | tr -d '\r')"
  to_sp="$(az ad sp show --id "$to_app" --query id -o tsv 2>/dev/null | tr -d '\r' || true)"
  if [[ -z "$to_sp" ]]; then
    to_sp="$(az ad sp create --id "$to_app" --query id -o tsv | tr -d '\r')"
  fi
  from_roles="$(az ad app show --id "$from_app" --query "appRoles" -o json)"
  to_roles="$(az ad app show --id "$to_app" --query "appRoles" -o json)"
  assignments="$(az rest --method GET --uri "$GRAPH/servicePrincipals/$from_sp/appRoleAssignedTo?\$top=999" --query "value" -o json)"
  existing="$(az rest --method GET --uri "$GRAPH/servicePrincipals/$to_sp/appRoleAssignedTo?\$top=999" --query "value" -o json)"

  while IFS=$'\t' read -r principal role_id kind name; do
    [[ -z "$principal" ]] && continue
    local value target
    value="$(jq -r --arg id "$role_id" '.[] | select(.id == $id) | .value // empty' <<<"$from_roles")"
    target="$(jq -r --arg v "$value" '.[] | select(.value == $v) | .id // empty' <<<"$to_roles")"
    if [[ -z "$value" || -z "$target" ]]; then
      continue  # default access (no role) or a role the portal app does not define
    fi
    if jq -e --arg p "$principal" --arg r "$target" 'any(.[]; .principalId == $p and .appRoleId == $r)' <<<"$existing" >/dev/null; then
      continue
    fi
    az rest --method POST --uri "$GRAPH/servicePrincipals/$to_sp/appRoleAssignedTo" --headers Content-Type=application/json \
      --body "$(jq -nc --arg p "$principal" --arg r "$target" --arg res "$to_sp" '{ principalId: $p, resourceId: $res, appRoleId: $r }')" -o none
    echo "Role $value assigned to $kind $name on $to_app."
    count=$((count + 1))
  done < <(jq -r '.[] | [.principalId, .appRoleId, .principalType, .principalDisplayName] | @tsv' <<<"$assignments" | tr -d '\r')
  echo "Role assignments copied from $from_app to $to_app: $count new."
}

verify_single_app() {
  local app_id="$1" obj state errors=0
  obj="$(_app_object_id "$app_id")"
  state="$(az rest --method GET --uri "$GRAPH/applications/$obj?\$select=signInAudience,groupMembershipClaims,identifierUris,api")"
  jq -e '.signInAudience == "AzureADMultipleOrgs"' <<<"$state" >/dev/null || { echo "ERROR: signInAudience of $app_id is not AzureADMultipleOrgs." >&2; errors=1; }
  jq -e '.api.requestedAccessTokenVersion == 2' <<<"$state" >/dev/null || { echo "ERROR: requestedAccessTokenVersion of $app_id is not 2." >&2; errors=1; }
  jq -e '(.groupMembershipClaims // "") | ascii_downcase | test("all|directoryrole")' <<<"$state" >/dev/null \
    || { echo "ERROR: groupMembershipClaims of $app_id does not include DirectoryRole (no wids)." >&2; errors=1; }
  jq -e --arg u "api://$app_id" '(.identifierUris // []) | index($u)' <<<"$state" >/dev/null || { echo "ERROR: api://$app_id is not an identifier URI of $app_id." >&2; errors=1; }
  jq -e 'any((.api.oauth2PermissionScopes // [])[]; .value == "access_as_user" and .isEnabled == true)' <<<"$state" >/dev/null \
    || { echo "ERROR: $app_id does not expose access_as_user." >&2; errors=1; }
  if [[ "$errors" -ne 0 ]]; then
    return 1
  fi
  echo "Single app $app_id: AzureADMultipleOrgs, v2 tokens, wids, api://$app_id/access_as_user."
}
