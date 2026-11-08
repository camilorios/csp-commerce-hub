import type { NextConfig } from "next";

// Headers are fixed at build time (standalone output), so connect-src allows the Entra endpoints and Azure
// Container Apps hosts rather than one runtime API URL. Production should pin the exact API origin.
// `next dev` only (local development and E2E, Diagnóstico 8): the API runs on localhost and React's development build
// needs eval for its debugging stacks. Production builds never get these sources.
const isDev = process.env.NODE_ENV !== "production";

const contentSecurityPolicy = [
  "default-src 'self'",
  // Next.js injects inline bootstrap scripts; no third-party script sources are allowed.
  `script-src 'self' 'unsafe-inline'${isDev ? " 'unsafe-eval'" : ""}`,
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
  `connect-src 'self' https://login.microsoftonline.com https://*.azurecontainerapps.io${isDev ? " http://localhost:* http://127.0.0.1:* ws://localhost:*" : ""}`,
  "frame-src https://login.microsoftonline.com",
  "frame-ancestors 'none'",
  "base-uri 'self'",
  "form-action 'self'",
  "object-src 'none'",
].join("; ");

const nextConfig: NextConfig = {
  // Self-contained server bundle for the container image.
  output: "standalone",
  poweredByHeader: false,
  async headers() {
    return [
      {
        source: "/:path*",
        headers: [
          { key: "Content-Security-Policy", value: contentSecurityPolicy },
          { key: "X-Frame-Options", value: "DENY" },
          { key: "X-Content-Type-Options", value: "nosniff" },
          { key: "Referrer-Policy", value: "strict-origin-when-cross-origin" },
          { key: "Strict-Transport-Security", value: "max-age=31536000; includeSubDomains" },
          { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=()" },
        ],
      },
    ];
  },
};

export default nextConfig;
