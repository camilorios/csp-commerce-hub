/** Runtime configuration served by /api/config, so one image works in every environment. */
export interface PortalConfig {
  apiBaseUrl: string;
  entra: {
    clientId: string;
    tenantId: string;
    apiScope: string;
  };
  brand: {
    name: string;
    primaryColor: string;
    supportEmail: string | null;
  };
}

export function isAuthConfigured(config: PortalConfig): boolean {
  return Boolean(config.apiBaseUrl && config.entra.clientId && config.entra.tenantId && config.entra.apiScope);
}

const HEX_COLOR = /^#[0-9a-fA-F]{6}$/;

/** Reads configuration from environment variables (server side only). */
export function readConfigFromEnv(env: Record<string, string | undefined>): PortalConfig {
  const color = env.PORTAL_BRAND_PRIMARY_COLOR ?? "";
  return {
    apiBaseUrl: (env.PORTAL_API_BASE_URL ?? "").replace(/\/+$/, ""),
    entra: {
      clientId: env.PORTAL_ENTRA_CLIENT_ID ?? "",
      tenantId: env.PORTAL_ENTRA_TENANT_ID ?? "",
      apiScope: env.PORTAL_ENTRA_API_SCOPE ?? "",
    },
    brand: {
      name: env.PORTAL_BRAND_NAME || "CSP Commerce Hub",
      // Only accept a plain hex color; the value ends up in a CSS custom property.
      primaryColor: HEX_COLOR.test(color) ? color : "#0f62fe",
      supportEmail: env.PORTAL_SUPPORT_EMAIL || null,
    },
  };
}
