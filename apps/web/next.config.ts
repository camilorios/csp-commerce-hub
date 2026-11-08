import type { NextConfig } from "next";
import createNextIntlPlugin from "next-intl/plugin";

// Static security headers. The Content-Security-Policy is set per request in `proxy.ts`, with a nonce
// and the exact API origin read at runtime (Diagnóstico 8, CSP).
export const securityHeaders = [
  { key: "X-Frame-Options", value: "DENY" },
  { key: "X-Content-Type-Options", value: "nosniff" },
  { key: "Referrer-Policy", value: "strict-origin-when-cross-origin" },
  { key: "Strict-Transport-Security", value: "max-age=31536000; includeSubDomains" },
  { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=()" },
];

const nextConfig: NextConfig = {
  // Self-contained server bundle for the container image.
  output: "standalone",
  poweredByHeader: false,
  async headers() {
    return [
      {
        source: "/:path*",
        headers: securityHeaders,
      },
    ];
  },
};

// next-intl without i18n routing (Diagnóstico UX-12): the request config picks the language per request; no middleware.
const withNextIntl = createNextIntlPlugin("./i18n/request.ts");

export default withNextIntl(nextConfig);
