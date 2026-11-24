/**
 * How the portal signs users in. "msal" (default) is Microsoft Entra ID. "dev" and "test" simulate the sign-in against an
 * API running with Auth:Mode=Dev, for local development and E2E tests only (Diagnóstico 8, 4.6): a production server
 * refuses to start them (see {@link readConfigFromEnv}).
 */
export type AuthMode = "msal" | "dev" | "test";

/** Runtime configuration read from the environment on the server, so one image works in every environment. */
export interface PortalConfig {
  apiBaseUrl: string;
  authMode: AuthMode;
  entra: {
    clientId: string;
    tenantId: string;
    apiScope: string;
  };
  brand: {
    name: string;
    primaryColor: string;
    /** Text color for content on the brand color, chosen for WCAG AA contrast (Diagnóstico 5.1-5, A11Y-05). */
    onPrimaryColor: string;
    /**
     * Same-origin path of the partner's logo (PORTAL_BRAND_LOGO_PATH, e.g. "/brand/logo.svg" served from `public/`).
     * Without the variable the Tigo Business logo shipped in `public/brand/` (BRAND-02); "none" or null shows the text wordmark. Only local paths are accepted so the CSP (img-src 'self') keeps holding.
     */
    logoPath: string | null;
    supportEmail: string | null;
  };
  /** Regional settings for numbers and dates (Diagnóstico 4.5): the business is multi-country. */
  locale: string;
  timeZone: string;
  /**
   * CSPHUB-UI-05/06: which shell the portal uses. "v2" is the console and self-service redesign (phase 1), "v1" the
   * previous header and tabs. PORTAL_UI_SHELL=v2 turns it on; the flag is removed when the phase closes.
   */
  uiShell: UiShell;
}

export type UiShell = "v1" | "v2";

/** Cookie that overrides PORTAL_UI_SHELL in the simulated sign-in modes only (local runs and E2E test both shells). */
export const UI_SHELL_COOKIE = "portal-ui-shell";

/** PORTAL_UI_SHELL: "v2" turns the redesigned shell on; anything else keeps v1. */
export function readUiShell(value: string | undefined): UiShell {
  return (value ?? "").trim().toLowerCase() === "v2" ? "v2" : "v1";
}

/**
 * The shell for one request: PORTAL_UI_SHELL, or the `portal-ui-shell` cookie when the sign-in is simulated (dev/test,
 * never a production server, see {@link readAuthMode}).
 */
export function uiShellFor(config: Pick<PortalConfig, "authMode" | "uiShell">, cookie: string | undefined): UiShell {
  if (config.authMode === "msal" || cookie == null) return config.uiShell;
  return readUiShell(cookie);
}

/** WCAG relative luminance of a #rrggbb color. */
export function luminance(hex: string): number {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255)
    .map((c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

export function contrastRatio(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (hi + 0.05) / (lo + 0.05);
}

/** White or near-black text, whichever contrasts more with the brand color. */
export function readableTextOn(hex: string): string {
  return contrastRatio(hex, "#ffffff") >= contrastRatio(hex, "#111111") ? "#ffffff" : "#111111";
}

const isValidTimeZone = (tz: string) => {
  try {
    new Intl.DateTimeFormat("en", { timeZone: tz });
    return true;
  } catch {
    return false;
  }
};

export const isSimulatedAuth = (config: Pick<PortalConfig, "authMode">) => config.authMode !== "msal";

export function isAuthConfigured(config: PortalConfig): boolean {
  if (isSimulatedAuth(config)) return Boolean(config.apiBaseUrl);
  return Boolean(config.apiBaseUrl && config.entra.clientId && config.entra.tenantId && config.entra.apiScope);
}

const HEX_COLOR = /^#[0-9a-fA-F]{6}$/;

/** Default brand color: Tigo Business blue (Pantone 294 C). */
export const DEFAULT_BRAND_COLOR = "#00377B";

/** A local image path ("/brand/logo.svg"): no scheme, no protocol-relative "//", no query, only image extensions. */
const LOGO_PATH = /^\/(?!\/)[A-Za-z0-9_\-./]+\.(svg|png|jpe?g|webp)$/i;

/** Tigo Business logo shipped with the portal (BRAND-02, use authorized by the brand on 2026-11-18). */
export const DEFAULT_BRAND_LOGO_PATH = "/brand/logo-tigo-business.png";

/** Logos of the service lines, shown on the Microsoft 365 and Azure cards (BRAND-02). */
export const SERVICE_LINE_LOGOS = { Microsoft365: "/brand/logo-m365.png", Azure: "/brand/logo-azure.png" } as const;

/**
 * PORTAL_BRAND_LOGO_PATH: unset or blank uses the Tigo Business logo, "none" shows the text wordmark, any other value
 * must be a local image path (an invalid one also shows the wordmark, never a remote image).
 */
export function readBrandLogo(value: string | undefined): string | null {
  const raw = (value ?? "").trim();
  if (raw === "") return DEFAULT_BRAND_LOGO_PATH;
  if (raw.toLowerCase() === "none") return null;
  return readLogoPath(raw);
}

export function readLogoPath(value: string | undefined): string | null {
  const path = (value ?? "").trim();
  return LOGO_PATH.test(path) && !path.includes("..") ? path : null;
}

/**
 * PORTAL_AUTH_MODE, failing closed: unknown values throw, and the simulated modes throw on a production server
 * (NODE_ENV=production, i.e. `next start` and the container image), so they can only run under `next dev` or tests.
 */
export function readAuthMode(env: Record<string, string | undefined>): AuthMode {
  const mode = (env.PORTAL_AUTH_MODE ?? "").trim().toLowerCase();
  if (mode === "" || mode === "msal") return "msal";
  if (mode !== "dev" && mode !== "test") throw new Error(`PORTAL_AUTH_MODE debe ser "msal", "dev" o "test" (recibido "${mode}").`);
  if (env.NODE_ENV === "production") {
    throw new Error(`PORTAL_AUTH_MODE=${mode} solo se permite en desarrollo o pruebas, nunca en un servidor de producción.`);
  }
  return mode;
}

/** Reads configuration from environment variables (server side only). */
export function readConfigFromEnv(env: Record<string, string | undefined>): PortalConfig {
  const color = env.PORTAL_BRAND_PRIMARY_COLOR ?? "";
  return {
    apiBaseUrl: (env.PORTAL_API_BASE_URL ?? "").replace(/\/+$/, ""),
    authMode: readAuthMode(env),
    entra: {
      clientId: env.PORTAL_ENTRA_CLIENT_ID ?? "",
      tenantId: env.PORTAL_ENTRA_TENANT_ID ?? "",
      apiScope: env.PORTAL_ENTRA_API_SCOPE ?? "",
    },
    brand: {
      name: env.PORTAL_BRAND_NAME || "CSP Commerce Hub",
      // Only accept a plain hex color; the value ends up in a CSS custom property.
      primaryColor: HEX_COLOR.test(color) ? color : DEFAULT_BRAND_COLOR,
      onPrimaryColor: readableTextOn(HEX_COLOR.test(color) ? color : DEFAULT_BRAND_COLOR),
      logoPath: readBrandLogo(env.PORTAL_BRAND_LOGO_PATH),
      supportEmail: env.PORTAL_SUPPORT_EMAIL || null,
    },
    locale: /^[a-z]{2}(-[A-Z]{2})?$/.test(env.PORTAL_LOCALE ?? "") ? env.PORTAL_LOCALE! : "es-GT",
    timeZone: env.PORTAL_TIMEZONE && isValidTimeZone(env.PORTAL_TIMEZONE) ? env.PORTAL_TIMEZONE : "America/Guatemala",
    uiShell: readUiShell(env.PORTAL_UI_SHELL),
  };
}
