import { InteractionRequiredAuthError, ServerError } from "@azure/msal-browser";
import { describe, expect, it } from "vitest";
import { accessViewFromError, accessViewFromMe, isTransient } from "./accessErrors";
import { ApiError } from "./api";
import { customerUser, operator } from "../test/fixtures";

const TENANT = "9e3d6e01-5b2a-4c3d-9e8f-0a1b2c3d4e5f";
const OID = "aaaaaaaa-0000-0000-0000-00000000000a";
const identity = { tenantId: TENANT, objectId: OID };
const problem = (code?: string, extra: Record<string, unknown> = {}) => ({ title: "x", code, ...extra });

describe("accessViewFromError (ACCESS-AUTO-02): every failure of /me maps to a reason, never the generic profile text", () => {
  it.each([
    [401, "TenantNotCustomer", "TenantNotCustomer"],
    [401, "TokenExpired", "TokenExpired"],
    [401, "CustomerTenantsDisabled", "CustomerTenantsDisabled"],
    [401, "TokenVersionUnsupported", "PortalMisconfigured"],
    [401, "TokenAudienceInvalid", "PortalMisconfigured"],
    [401, "TokenScopeMissing", "PortalMisconfigured"],
    [401, "PartnerCenterUnavailable", "PartnerCenterUnavailable"],
    [401, "NotGlobalAdmin", "NotGlobalAdmin"],
    [401, "WidsMissing", "WidsMissing"],
    [401, "TokenInvalid", "SessionInvalid"],
    [401, undefined, "SessionInvalid"],
    [403, "NotGlobalAdmin", "NotGlobalAdmin"],
    [403, "WidsMissing", "WidsMissing"],
    [403, "TenantNotCustomer", "TenantNotCustomer"],
    [403, "OrganizationSuspended", "OrganizationSuspended"],
    [403, "GdapInactive", "GdapInactive"],
    [403, "something-else", "Forbidden"],
    [403, undefined, "Forbidden"],
    [404, undefined, "ServerError"],
    [500, undefined, "ServerError"],
    [502, undefined, "ServerError"],
  ] as const)("HTTP %i with code %s → %s", (status, code, reason) => {
    const view = accessViewFromError(new ApiError(status, code === undefined ? null : problem(code), "corr-1"), identity);

    expect(view).toMatchObject({ reason, code: code ?? `HTTP ${status}`, correlationId: "corr-1", objectId: OID, tenantId: TENANT });
  });

  it("prefers the tenant the API read from the rejected token", () => {
    const other = "11111111-2222-4333-8444-555555555555";
    expect(accessViewFromError(new ApiError(401, problem("TenantNotCustomer", { tenantId: other }), null), identity).tenantId).toBe(other);
  });

  it("a network or CORS failure (fetch TypeError) → Network", () => {
    expect(accessViewFromError(new TypeError("Failed to fetch"), identity)).toMatchObject({ reason: "Network", code: "network", tenantId: TENANT });
  });

  it("the token request still asks for consent (just authorized) → ConsentPending with the AADSTS code", () => {
    // MSAL 5 keeps the AADSTS number in errorNo (the message is a link to its docs).
    const e = new InteractionRequiredAuthError("consent_required", "", "", "2026-11-19 16:00:00Z", "t", "c-9", "", "65001");
    expect(accessViewFromError(e, identity)).toMatchObject({ reason: "ConsentPending", code: "AADSTS65001" });
    expect(accessViewFromError(new InteractionRequiredAuthError("consent_required", ""), identity)).toMatchObject({ reason: "ConsentPending", code: "consent_required" });
  });

  it("ACCESS-AUTO-03: AADSTS650052 (another app of the provider missing in the tenant) → AppNotFullyAuthorized, not ConsentPending", () => {
    expect(accessViewFromError(new ServerError("invalid_client", "msal", "AADSTS650052: no service principal"), null))
      .toMatchObject({ reason: "AppNotFullyAuthorized", code: "AADSTS650052", objectId: null, tenantId: null });
    const e = new InteractionRequiredAuthError("invalid_client", "", "", "2026-11-19 16:00:00Z", "t", "c-9", "", "650052");
    expect(accessViewFromError(e, identity)).toMatchObject({ reason: "AppNotFullyAuthorized", code: "AADSTS650052", tenantId: TENANT });
  });

  it("any other token failure → SignInIncomplete", () => {
    expect(accessViewFromError(new Error("No hay una sesión activa."), identity)).toMatchObject({ reason: "SignInIncomplete", code: "token" });
    expect(accessViewFromError(new InteractionRequiredAuthError("interaction_required", ""), identity))
      .toMatchObject({ reason: "SignInIncomplete", code: "interaction_required" });
  });
});

describe("accessViewFromMe (ACCESS-AUTO-02)", () => {
  it("uses the API's reason, and names a partner account without a console role", () => {
    expect(accessViewFromMe({ ...customerUser, organizations: [], tenantId: TENANT, access: { granted: false, reason: "NotGlobalAdmin", message: "" } }))
      .toEqual({ reason: "NotGlobalAdmin", code: "NotGlobalAdmin", objectId: customerUser.objectId, tenantId: TENANT });
    expect(accessViewFromMe({ ...operator, isPartnerStaff: false, partnerRoles: [] }).reason).toBe("PartnerRoleMissing");
    expect(accessViewFromMe({ ...customerUser, organizations: [], access: null }).reason).toBe("none");
    expect(accessViewFromMe({ ...customerUser, organizations: [], access: { granted: true, reason: "Granted", message: "" } }).reason).toBe("none");
  });

  it("only network and server errors are transient", () => {
    expect([isTransient("Network"), isTransient("ServerError"), isTransient("TenantNotCustomer")]).toEqual([true, true, false]);
    // ACCESS-AUTO-03: Partner Center down is temporary too: retry first.
    expect([isTransient("PartnerCenterUnavailable"), isTransient("AppNotFullyAuthorized")]).toEqual([true, false]);
  });
});
