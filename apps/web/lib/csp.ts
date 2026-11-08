/**
 * Content Security Policy for the portal (Diagnóstico 8, CSP).
 *
 * The policy is built per request in `proxy.ts`: scripts only run with the request nonce (no
 * `'unsafe-inline'`), and `connect-src` is pinned to the exact API origin from `PORTAL_API_BASE_URL`,
 * which the container reads at runtime, so no wildcard host is needed in any environment.
 */

/** Identity provider used by MSAL for sign-in, token requests and silent renewal (iframe). */
export const ENTRA_ORIGIN = "https://login.microsoftonline.com";

/**
 * Origin (scheme, host and port) of the configured API, or null when it is missing or invalid.
 * Only https is accepted, except loopback hosts for local development.
 */
export function apiOrigin(apiBaseUrl: string | undefined): string | null {
  if (!apiBaseUrl) return null;
  let url: URL;
  try {
    url = new URL(apiBaseUrl);
  } catch {
    return null;
  }
  const loopback = ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname);
  if (url.protocol === "https:" || (url.protocol === "http:" && loopback)) return url.origin;
  return null;
}

/** 128-bit random nonce, base64 encoded, new for each request. */
export function createNonce(): string {
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  return btoa(String.fromCharCode(...bytes));
}

export interface CspOptions {
  nonce: string;
  apiBaseUrl?: string;
  /** `next dev` needs `eval` for React's debugging tools; never true in the production image. */
  isDev?: boolean;
}

export function buildContentSecurityPolicy({ nonce, apiBaseUrl, isDev = false }: CspOptions): string {
  const api = apiOrigin(apiBaseUrl);
  return [
    "default-src 'self'",
    // Next.js adds the nonce to its own scripts; 'strict-dynamic' lets those load the route chunks.
    `script-src 'self' 'nonce-${nonce}' 'strict-dynamic'${isDev ? " 'unsafe-eval'" : ""}`,
    // Inline style attributes remain (brand color custom properties on <html>, next/font).
    "style-src 'self' 'unsafe-inline'",
    "img-src 'self' data:",
    "font-src 'self'",
    ["connect-src 'self'", ENTRA_ORIGIN, api].filter(Boolean).join(" "),
    `frame-src ${ENTRA_ORIGIN}`,
    "frame-ancestors 'none'",
    "base-uri 'self'",
    "form-action 'self'",
    "object-src 'none'",
  ].join("; ");
}
