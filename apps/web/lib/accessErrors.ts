import { ApiError } from "./api";
import { parseAuthError } from "./authErrors";
import type { CustomerAccessReason, Me } from "./types";

/**
 * ACCESS-AUTO-02: every way the portal can fail to let someone in, each with its message in `accessDenied.reason.<key>`.
 * The API's own reasons (ACCESS-AUTO-01) plus what the portal sees before `/me` answers: a rejected token, a failed
 * token request, a server or network error. No access error ends in a generic text without a way out.
 */
export type AccessReason =
  | Exclude<CustomerAccessReason, "Granted">
  /** The API rejected the token because it expired: sign out and in. */
  | "TokenExpired"
  /** Any other rejected token (signature, not yet valid…): sign out and in. */
  | "SessionInvalid"
  /** The token is not one this API accepts (v1 token or another audience): a configuration problem of the provider. */
  | "PortalMisconfigured"
  /** CUSTOMER_SELF_SERVICE is off: customer tenants cannot sign in yet. */
  | "CustomerTenantsDisabled"
  /** Entra still asks for consent for the API (just authorized: it can take a few minutes). */
  | "ConsentPending"
  /** ACCESS-AUTO-03: AADSTS650052, the portal asks a token for another app of the provider that the organization lacks. */
  | "AppNotFullyAuthorized"
  /** ACCESS-AUTO-03: the API could not ask Partner Center whether the organization is a customer (temporary, fail closed). */
  | "PartnerCenterUnavailable"
  /** The portal could not get a token for the API (session in this browser incomplete). */
  | "SignInIncomplete"
  /** 403 without a reason the portal knows. */
  | "Forbidden"
  /** An account of the partner's own tenant without a partner role nor organizations. */
  | "PartnerRoleMissing"
  /** 404, 5xx or an unreadable answer. */
  | "ServerError"
  /** The API could not be reached (network, CORS, blocked by the browser). */
  | "Network"
  /** Signed in, no organization, no reason from the API. */
  | "none";

/** What the access screen shows: the reason and the technical details for support. */
export interface AccessView {
  reason: AccessReason;
  /** Code for support: the API's ProblemDetails `code`, `HTTP <status>`, the AADSTS number or MSAL's error code. */
  code?: string;
  objectId?: string | null;
  tenantId?: string | null;
  correlationId?: string | null;
}

/** The account the browser signed in with (MSAL), known even when the API did not answer. */
export interface SignedInIdentity {
  objectId: string | null;
  tenantId: string | null;
}

const API_REASONS: readonly string[] = ["NotGlobalAdmin", "WidsMissing", "TenantNotCustomer", "OrganizationSuspended", "GdapInactive"];

/** 401 codes of the API (EntraTokenRejection) and the reason each one shows. */
const UNAUTHORIZED: Record<string, AccessReason> = {
  TenantNotCustomer: "TenantNotCustomer",
  TokenExpired: "TokenExpired",
  CustomerTenantsDisabled: "CustomerTenantsDisabled",
  TokenVersionUnsupported: "PortalMisconfigured",
  TokenAudienceInvalid: "PortalMisconfigured",
  TokenScopeMissing: "PortalMisconfigured",
  PartnerCenterUnavailable: "PartnerCenterUnavailable",
  // ACCESS-AUTO-03: unknown customer tenant and the user is not a Global Administrator (only one brings the
  // organization in): the same screen /me gives a non-administrator of a known customer.
  NotGlobalAdmin: "NotGlobalAdmin",
  WidsMissing: "WidsMissing",
};

/** Why `/me` (or the token for it) failed. */
export function accessViewFromError(e: unknown, identity: SignedInIdentity | null = null): AccessView {
  const base = { objectId: identity?.objectId ?? null, tenantId: identity?.tenantId ?? null };
  if (e instanceof ApiError) {
    const problem = (e.problem ?? {}) as { code?: string; tenantId?: string; correlationId?: string };
    const code = problem.code ?? undefined;
    const details = {
      ...base,
      code: code ?? `HTTP ${e.status}`,
      tenantId: problem.tenantId ?? base.tenantId,
      correlationId: e.correlationId ?? problem.correlationId ?? null,
    };
    if (e.status === 401) return { ...details, reason: (code && UNAUTHORIZED[code]) || "SessionInvalid" };
    if (e.status === 403) return { ...details, reason: code && API_REASONS.includes(code) ? (code as AccessReason) : "Forbidden" };
    return { ...details, reason: "ServerError" };
  }
  // fetch() rejects with a TypeError when the API cannot be reached (offline, DNS, CORS).
  if (e instanceof TypeError) return { ...base, reason: "Network", code: "network" };

  // Anything else was thrown while getting the token (MSAL): consent not effective yet, interaction required…
  const info = parseAuthError(e);
  return {
    ...base,
    reason: info.kind === "consentRequired" ? "ConsentPending" : info.kind === "appNotFullyAuthorized" ? "AppNotFullyAuthorized" : "SignInIncomplete",
    code: info.aadsts ? `AADSTS${info.aadsts}` : info.errorCode ?? "token",
    tenantId: info.tenantId ?? base.tenantId,
    correlationId: info.correlationId ?? null,
  };
}

/** Why a signed-in user with no organization cannot use the self-service portal (`/me` answered 200). */
export function accessViewFromMe(me: Me): AccessView {
  const apiReason = me.access && !me.access.granted ? me.access.reason : null;
  const reason: AccessReason = apiReason && apiReason !== "Granted"
    ? apiReason
    : me.isHomeTenant && !me.isPartnerStaff ? "PartnerRoleMissing" : "none";
  return { reason, code: apiReason ?? undefined, objectId: me.objectId, tenantId: me.tenantId };
}

/** Reasons that are not about permissions: the screen offers to retry instead of explaining how to get access. */
export const isTransient = (reason: AccessReason) =>
  reason === "Network" || reason === "ServerError" || reason === "PartnerCenterUnavailable";
