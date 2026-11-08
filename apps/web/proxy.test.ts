// @vitest-environment node
import { NextRequest } from "next/server";
import { afterEach, describe, expect, it, vi } from "vitest";
import nextConfig, { securityHeaders } from "./next.config";
import { config, proxy } from "./proxy";

afterEach(() => vi.unstubAllEnvs());

describe("proxy security headers (Diagnóstico 8, CSP)", () => {
  it("sends a nonce-based policy and forwards the same nonce to Next.js", () => {
    vi.stubEnv("PORTAL_API_BASE_URL", "https://api.example.test");
    const response = proxy(new NextRequest("https://portal.example.test/portal"));
    const policy = response.headers.get("Content-Security-Policy") ?? "";
    const nonce = /'nonce-([^']+)'/.exec(policy)?.[1];

    expect(nonce).toBeTruthy();
    expect(policy).not.toMatch(/script-src[^;]*'unsafe-inline'/);
    expect(policy).toContain("connect-src 'self' https://login.microsoftonline.com https://api.example.test;");
    // Next.js reads these request headers to add the nonce to its scripts.
    expect(response.headers.get("x-middleware-request-x-nonce")).toBe(nonce);
    expect(response.headers.get("x-middleware-request-content-security-policy")).toBe(policy);
  });

  it("uses a new nonce for every request", () => {
    const first = proxy(new NextRequest("https://portal.example.test/")).headers.get("Content-Security-Policy");
    const second = proxy(new NextRequest("https://portal.example.test/")).headers.get("Content-Security-Policy");
    expect(first).not.toBe(second);
  });

  it("skips static assets and prefetches", () => {
    const [matcher] = config.matcher;
    expect(matcher.source).toContain("_next/static");
    expect(matcher.missing.map((m) => m.key)).toEqual(["next-router-prefetch", "purpose"]);
  });
});

describe("static security headers", () => {
  it("applies the remaining hardening headers to every route, without a second CSP", async () => {
    const rules = await nextConfig.headers!();
    expect(rules).toEqual([{ source: "/:path*", headers: securityHeaders }]);
    const keys = securityHeaders.map((h) => h.key);
    expect(keys).toEqual(expect.arrayContaining(["X-Frame-Options", "X-Content-Type-Options", "Referrer-Policy", "Strict-Transport-Security", "Permissions-Policy"]));
    expect(keys).not.toContain("Content-Security-Policy");
  });
});
