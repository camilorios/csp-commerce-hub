import { ServerError } from "@azure/msal-browser";
import { describe, expect, it } from "vitest";
import { adminConsentReturn, adminConsentUrl, parseAuthError, simulatedRedirectError, type AuthErrorKind } from "./authErrors";

const PORTAL = "ed6c0188-0a1a-4053-b307-788e5452229c";
const CUSTOMER_TENANT = "9e3d6e01-5b2a-4c3d-9e8f-0a1b2c3d4e5f";
const tail = "Trace ID: 1c9b2f4e-0d3a-4b5c-8e7f-a1b2c3d4e500 Correlation ID: 0f1e2d3c-4b5a-4968-8776-655443322110 Timestamp: 2026-11-08 20:01:02Z";

/** The error MSAL raises when Entra answers the redirect with an error (protocol/Authorize.mjs). */
const entraError = (error: string, description: string) => new ServerError(error, "msal-correlation", description);

describe("parseAuthError (AUTH-01)", () => {
  it("AADSTS650052: its own kind (ACCESS-AUTO-03), with the customer tenant and the support details", () => {
    const info = parseAuthError(entraError("invalid_client",
      `AADSTS650052: The app is trying to access a service '260de6b2-077a-4abb-8605-e4c4fd0f8e98'(csp-commerce-hub-api-dev) that your organization '${CUSTOMER_TENANT}' lacks a service principal for. Contact your IT Admin to review the configuration of your service subscriptions or consent to the application in order to create the required service principal.\r\n${tail}`));
    expect(info).toEqual({
      kind: "appNotFullyAuthorized",
      errorCode: "invalid_client",
      aadsts: "650052",
      tenantId: CUSTOMER_TENANT,
      traceId: "1c9b2f4e-0d3a-4b5c-8e7f-a1b2c3d4e500",
      correlationId: "0f1e2d3c-4b5a-4968-8776-655443322110",
      timestamp: "2026-11-08 20:01:02Z",
    });
  });

  it.each<[string, string, AuthErrorKind]>([
    ["65001", "invalid_grant", "consentRequired"],
    ["650052", "invalid_client", "appNotFullyAuthorized"],
    ["90094", "access_denied", "consentRequired"],
    ["65004", "access_denied", "consentCancelled"],
    ["50020", "invalid_request", "accountNotAllowed"],
    ["700016", "unauthorized_client", "accountNotAllowed"],
    ["90072", "invalid_request", "accountNotAllowed"],
    ["50105", "invalid_grant", "notAssigned"],
    ["53003", "access_denied", "conditionalAccess"],
    ["530003", "interaction_required", "conditionalAccess"],
    ["50126", "invalid_grant", "generic"],
  ])("AADSTS%s → %s", (code, error, kind) => {
    const info = parseAuthError(entraError(error, `AADSTS${code}: Something happened. ${tail}`));
    expect(info.kind).toBe(kind);
    expect(info.aadsts).toBe(code);
  });

  it("access_denied without a code: the person cancelled the consent prompt", () => {
    expect(parseAuthError(entraError("access_denied", "The user has cancelled the flow.")).kind).toBe("consentCancelled");
    expect(parseAuthError({ errorCode: "user_cancelled", errorMessage: "" }).kind).toBe("consentCancelled");
  });

  it("uses the AADSTS number of the error URI when the description has none", () => {
    const info = parseAuthError(new ServerError("invalid_client", "c", "Consent needed.", "", "650052"));
    expect(info).toMatchObject({ kind: "appNotFullyAuthorized", aadsts: "650052", correlationId: "c", tenantId: undefined });
  });

  it("reads the tenant from 'tenant' or 'directory' when it is a GUID or a domain, never a display name", () => {
    expect(parseAuthError(entraError("x", `AADSTS700016: Application with identifier '${PORTAL}' was not found in the directory 'contoso.onmicrosoft.com'.`)).tenantId)
      .toBe("contoso.onmicrosoft.com");
    expect(parseAuthError(entraError("x", "AADSTS90072: User account 'a@b.com' does not exist in tenant 'Contoso Ltd'.")).tenantId).toBeUndefined();
  });

  it("anything else is generic and keeps MSAL's own code", () => {
    expect(parseAuthError(new Error("crypto_nonexistent"))).toMatchObject({ kind: "generic", aadsts: undefined });
    expect(parseAuthError({ errorCode: "state_mismatch", errorMessage: "" })).toMatchObject({ kind: "generic", errorCode: "state_mismatch" });
    expect(parseAuthError(undefined)).toEqual({ kind: "generic" });
    expect(parseAuthError("boom")).toEqual({ kind: "generic" });
  });
});

describe("adminConsentUrl", () => {
  it("builds the customer admin consent link for the portal", () => {
    expect(adminConsentUrl(PORTAL, CUSTOMER_TENANT))
      .toBe(`https://login.microsoftonline.com/${CUSTOMER_TENANT}/adminconsent?client_id=${PORTAL}`);
  });

  it("falls back to 'organizations' without a usable tenant", () => {
    expect(adminConsentUrl(PORTAL)).toBe(`https://login.microsoftonline.com/organizations/adminconsent?client_id=${PORTAL}`);
    expect(adminConsentUrl(PORTAL, "evil.com/../x?y")).toBe(`https://login.microsoftonline.com/organizations/adminconsent?client_id=${PORTAL}`);
  });
});

describe("adminConsentUrl with the way back (ACCESS-AUTO-02)", () => {
  it("adds the portal as redirect_uri", () => {
    expect(adminConsentUrl(PORTAL, CUSTOMER_TENANT, "https://portal.example.test/"))
      .toBe(`https://login.microsoftonline.com/${CUSTOMER_TENANT}/adminconsent?client_id=${PORTAL}&redirect_uri=https%3A%2F%2Fportal.example.test%2F`);
  });
});

describe("adminConsentReturn (ACCESS-AUTO-02)", () => {
  it("reads Entra's answer to the admin consent link", () => {
    expect(adminConsentReturn({ search: `?admin_consent=True&tenant=${CUSTOMER_TENANT}` })).toEqual({ granted: true, tenant: CUSTOMER_TENANT });
    expect(adminConsentReturn({ search: "?admin_consent=True&tenant=evil/../x" })).toEqual({ granted: true, tenant: undefined });
    expect(adminConsentReturn({ search: "?error=access_denied&error_description=AADSTS65004%3A+declined" }))
      .toEqual({ granted: false, errorCode: "access_denied", errorMessage: "AADSTS65004: declined" });
    expect(adminConsentReturn({ search: "" })).toBeNull();
    expect(adminConsentReturn({ search: "?admin_consent=False" })).toBeNull();
  });
});

describe("simulatedRedirectError", () => {
  it("reads Entra's error response from the query or the fragment", () => {
    expect(simulatedRedirectError({ search: "?error=invalid_client&error_description=AADSTS650052%3A+x", hash: "" }))
      .toEqual({ errorCode: "invalid_client", errorMessage: "AADSTS650052: x" });
    expect(simulatedRedirectError({ search: "", hash: "#error=access_denied" })).toEqual({ errorCode: "access_denied", errorMessage: "" });
    expect(simulatedRedirectError({ search: "?next=/portal", hash: "" })).toBeNull();
  });
});
