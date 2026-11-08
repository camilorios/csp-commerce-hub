import { describe, expect, it } from "vitest";
import { apiOrigin, buildContentSecurityPolicy, createNonce, ENTRA_ORIGIN } from "./csp";

const directive = (policy: string, name: string) =>
  policy.split("; ").find((d) => d.startsWith(`${name} `)) ?? "";

describe("Content-Security-Policy (Diagnóstico 8)", () => {
  it("allows scripts only with the request nonce, never 'unsafe-inline' or 'unsafe-eval' in production", () => {
    const policy = buildContentSecurityPolicy({ nonce: "abc123==", apiBaseUrl: "https://api.example.test" });
    const scripts = directive(policy, "script-src");
    expect(scripts).toContain("'nonce-abc123=='");
    expect(scripts).toContain("'strict-dynamic'");
    expect(scripts).not.toContain("'unsafe-inline'");
    expect(scripts).not.toContain("'unsafe-eval'");
  });

  it("adds 'unsafe-eval' only for next dev", () => {
    const policy = buildContentSecurityPolicy({ nonce: "n", isDev: true });
    expect(directive(policy, "script-src")).toContain("'unsafe-eval'");
  });

  it("pins connect-src to the exact API origin with no wildcard hosts", () => {
    const policy = buildContentSecurityPolicy({
      nonce: "n",
      apiBaseUrl: "https://ca-cspch-api-prod.blueriver-123.eastus2.azurecontainerapps.io/api/v1/",
    });
    expect(directive(policy, "connect-src")).toBe(
      `connect-src 'self' ${ENTRA_ORIGIN} https://ca-cspch-api-prod.blueriver-123.eastus2.azurecontainerapps.io`,
    );
    expect(policy).not.toContain("*");
  });

  it("keeps connect-src to the portal and Entra when the API is missing or not https", () => {
    for (const apiBaseUrl of [undefined, "", "not a url", "http://api.example.test", "javascript:alert(1)"]) {
      expect(directive(buildContentSecurityPolicy({ nonce: "n", apiBaseUrl }), "connect-src")).toBe(
        `connect-src 'self' ${ENTRA_ORIGIN}`,
      );
    }
  });

  it("keeps the rest of the hardening directives", () => {
    const policy = buildContentSecurityPolicy({ nonce: "n" });
    for (const d of ["default-src 'self'", "frame-ancestors 'none'", "object-src 'none'", "base-uri 'self'", "form-action 'self'", `frame-src ${ENTRA_ORIGIN}`]) {
      expect(policy.split("; ")).toContain(d);
    }
  });
});

describe("apiOrigin and createNonce", () => {
  it("accepts http only on loopback for local development", () => {
    expect(apiOrigin("http://localhost:5080/")).toBe("http://localhost:5080");
    expect(apiOrigin("http://127.0.0.1:5080")).toBe("http://127.0.0.1:5080");
    expect(apiOrigin("http://10.0.0.4:5080")).toBeNull();
  });

  it("creates a fresh base64 nonce of 128 bits each time", () => {
    const a = createNonce();
    const b = createNonce();
    expect(a).not.toBe(b);
    expect(a).toMatch(/^[A-Za-z0-9+/]{22}==$/);
  });
});
