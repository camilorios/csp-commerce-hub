/**
 * Sign-in errors of Microsoft Entra ID, translated for people (AUTH-01). Entra answers a failed sign-in with an OAuth
 * error and an English description ("AADSTS650052: The app is trying to access a service … Trace ID: … Correlation ID:
 * … Timestamp: …"). The portal shows a clear message by AADSTS code and keeps the technical details for support.
 */

/** What went wrong, from the person's point of view; each kind has its own message in `auth.error.<kind>`. */
export type AuthErrorKind =
  /** The customer's organization has not consented to the portal yet. */
  | "consentRequired"
  /**
   * ACCESS-AUTO-03: AADSTS650052. The organization consented to the portal, but the portal asked for a token for another
   * app of the provider (the old separate API) that has no service principal there. Consenting again does not fix it:
   * the provider must move the portal to the single-app model (the portal asks a token for itself).
   */
  | "appNotFullyAuthorized"
  /** The account or its tenant cannot use this app (other tenant, guest not invited, personal account). */
  | "accountNotAllowed"
  /** The organization requires users to be assigned to the app and this one is not. */
  | "notAssigned"
  /** A Conditional Access policy of the organization blocked the sign-in. */
  | "conditionalAccess"
  /** The person cancelled or declined the consent prompt. */
  | "consentCancelled"
  | "generic";

export interface AuthErrorInfo {
  kind: AuthErrorKind;
  /** OAuth error of the response (invalid_client, access_denied…) or MSAL's own code. */
  errorCode?: string;
  /** AADSTS number without the prefix ("650052"). */
  aadsts?: string;
  /** Tenant of the person's organization (GUID or domain) when the error names it. */
  tenantId?: string;
  traceId?: string;
  correlationId?: string;
  timestamp?: string;
}

const KIND_BY_CODE: Record<string, AuthErrorKind> = {
  // AADSTS650052: another app of the provider (the old separate API) has no service principal in the tenant. Since
  // ACCESS-AUTO-03 the portal asks a token for itself, so this means the provider's configuration, not a missing consent.
  "650052": "appNotFullyAuthorized",
  // 65001: no consent yet.
  "65001": "consentRequired",
  // 90094/90095: the organization requires an administrator to grant the permissions (admin consent workflow).
  "90094": "consentRequired",
  "90095": "consentRequired",
  // 65004: the person declined the consent prompt.
  "65004": "consentCancelled",
  // 50020: account from another tenant or a personal account; 700016: the app does not exist in that tenant;
  // 90072: the account does not exist in the tenant (guest not invited).
  "50020": "accountNotAllowed",
  "700016": "accountNotAllowed",
  "90072": "accountNotAllowed",
  // 50105: user assignment required and the user is not assigned.
  "50105": "notAssigned",
  // 53000/53001/53003/530003: blocked by Conditional Access (compliant or managed device, policy).
  "53000": "conditionalAccess",
  "53001": "conditionalAccess",
  "53003": "conditionalAccess",
  "530003": "conditionalAccess",
};

const GUID = "[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}";
const DOMAIN = "[a-z0-9-]+(?:\\.[a-z0-9-]+)*\\.[a-z]{2,}";
/** The customer tenant as Entra names it in the description ("your organization '<id>'", "tenant '<id>'"…). */
const TENANT = new RegExp(`(?:organization|tenant|directory)\\s+'(${GUID}|${DOMAIN})'`, "i");
const AADSTS = /AADSTS(\d{5,6})\b/;

function field(text: string, label: string): string | undefined {
  const match = new RegExp(`${label}:\\s*([^\\s]+(?:\\s+\\d{1,2}:\\d{2}:\\d{2}(?:\\.\\d+)?Z?)?)`, "i").exec(text);
  return match?.[1];
}

function text(value: unknown): string {
  return typeof value === "string" ? value : "";
}

/** Reads an MSAL error (ServerError, InteractionRequiredAuthError…) or anything thrown during sign-in. */
export function parseAuthError(e: unknown): AuthErrorInfo {
  if (!e || typeof e !== "object") return { kind: "generic" };
  const err = e as Record<string, unknown>;
  const errorCode = text(err.errorCode) || undefined;
  const description = text(err.errorMessage) || text(err.message);
  const subError = text(err.subError);

  const aadsts = AADSTS.exec(description)?.[1] ?? (/^\d{5,6}$/.test(text(err.errorNo)) ? text(err.errorNo) : undefined);
  let kind: AuthErrorKind = (aadsts && KIND_BY_CODE[aadsts]) || "generic";
  if (kind === "generic" && (errorCode === "access_denied" || errorCode === "user_cancelled")) {
    kind = "consentCancelled";
  } else if (kind === "generic" && (errorCode === "consent_required" || subError === "consent_required")) {
    kind = "consentRequired";
  }

  return {
    kind,
    errorCode,
    aadsts,
    tenantId: TENANT.exec(description)?.[1],
    traceId: field(description, "Trace ID") ?? (text(err.traceId) || undefined),
    correlationId: field(description, "Correlation ID") ?? (text(err.correlationId) || undefined),
    timestamp: field(description, "Timestamp") ?? (text(err.timestamp) || undefined),
  };
}

/**
 * Admin consent link for the customer's Microsoft 365 administrator: one consent for the whole organization. Without a
 * known tenant, `organizations` uses the tenant of the account the administrator signs in with.
 *
 * ACCESS-AUTO-03 (single app): `clientId` is the portal's own app, which also exposes the API scope
 * (`api://{clientId}/access_as_user`) and lists it in its required permissions; the consent creates its one service
 * principal in the customer's tenant and nothing else is needed. The link is the same as before.
 *
 * ACCESS-AUTO-02: with `redirectUri` (the portal's own sign-in redirect, already registered on the app) Entra sends the
 * administrator back to the portal (`?admin_consent=True&tenant=…` or `?error=…`) instead of the app's default reply
 * URL, which in dev is `http://localhost:3000/` (the first one registered): the "it never opens the portal" of the report.
 */
export function adminConsentUrl(clientId: string, tenantId?: string, redirectUri?: string): string {
  const tenant = tenantId && new RegExp(`^(?:${GUID}|${DOMAIN})$`, "i").test(tenantId) ? tenantId : "organizations";
  const redirect = redirectUri ? `&redirect_uri=${encodeURIComponent(redirectUri)}` : "";
  return `https://login.microsoftonline.com/${encodeURIComponent(tenant)}/adminconsent?client_id=${encodeURIComponent(clientId)}${redirect}`;
}

/** What Entra sent back from the admin consent link (query string, never MSAL's fragment). */
export type AdminConsentReturn =
  | { granted: true; tenant?: string }
  | { granted: false; errorCode: string; errorMessage: string };

/** ACCESS-AUTO-02: reads `?admin_consent=True&tenant=…` or `?error=…&error_description=…` after the admin consent link. */
export function adminConsentReturn(location: Pick<Location, "search">): AdminConsentReturn | null {
  const params = new URLSearchParams(location.search.replace(/^\?/, ""));
  const error = params.get("error");
  if (error) return { granted: false, errorCode: error, errorMessage: params.get("error_description") ?? "" };
  if (params.get("admin_consent")?.toLowerCase() === "true") {
    const tenant = params.get("tenant");
    return { granted: true, tenant: tenant && new RegExp(`^(?:${GUID}|${DOMAIN})$`, "i").test(tenant) ? tenant : undefined };
  }
  return null;
}

/**
 * Simulated sign-in only (PORTAL_AUTH_MODE=dev|test): an Entra error response in the address (`?error=…&error_description=…`,
 * as Entra sends it back) is shown like MSAL would raise it, so the error screen can be tested end to end without Entra.
 */
export function simulatedRedirectError(location: Pick<Location, "search" | "hash">): { errorCode: string; errorMessage: string } | null {
  for (const part of [location.search, location.hash]) {
    const params = new URLSearchParams(part.replace(/^[?#]/, ""));
    const error = params.get("error");
    if (error) return { errorCode: error, errorMessage: params.get("error_description") ?? "" };
  }
  return null;
}
