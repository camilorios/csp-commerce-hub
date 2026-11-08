import { NextResponse, type NextRequest } from "next/server";
import { buildContentSecurityPolicy, createNonce } from "./lib/csp";

/**
 * Next.js 16 proxy (formerly middleware): sets a nonce-based Content-Security-Policy on every page.
 * Next.js reads the policy from the request headers and adds the nonce to its inline and bundle scripts,
 * which requires dynamic rendering (the root layout is already `force-dynamic`).
 */
export function proxy(request: NextRequest) {
  const nonce = createNonce();
  const policy = buildContentSecurityPolicy({
    nonce,
    apiBaseUrl: process.env.PORTAL_API_BASE_URL,
    isDev: process.env.NODE_ENV === "development",
  });

  const requestHeaders = new Headers(request.headers);
  requestHeaders.set("x-nonce", nonce);
  requestHeaders.set("Content-Security-Policy", policy);

  const response = NextResponse.next({ request: { headers: requestHeaders } });
  response.headers.set("Content-Security-Policy", policy);
  return response;
}

export const config = {
  matcher: [
    {
      // Static assets carry no executable HTML; prefetches reuse the policy of the page that made them.
      source: "/((?!_next/static|_next/image|favicon.ico).*)",
      missing: [
        { type: "header", key: "next-router-prefetch" },
        { type: "header", key: "purpose", value: "prefetch" },
      ],
    },
  ],
};
