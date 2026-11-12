import { describe, expect, it } from "vitest";
import { customerUser, finance, operator } from "../test/fixtures";
import { isAuthConfigured, readAuthMode, readConfigFromEnv, readLogoPath } from "./config";
import { formatter } from "../test/intl";
import { customerNavigation, isConsolePath, partnerNavigation } from "./navigation";

describe("runtime config", () => {
  it("applies defaults and rejects unsafe brand colors", () => {
    const config = readConfigFromEnv({ PORTAL_BRAND_PRIMARY_COLOR: "red;}body{display:none" });
    expect(config.brand.name).toBe("CSP Commerce Hub");
    expect(config.brand.primaryColor).toBe("#00377B");
    expect(config.brand.onPrimaryColor).toBe("#ffffff");
    expect(config.brand.logoPath).toBeNull();
    expect(isAuthConfigured(config)).toBe(false);
  });

  it("reads white-label and Entra settings", () => {
    const config = readConfigFromEnv({
      PORTAL_API_BASE_URL: "https://api.example.test/",
      PORTAL_ENTRA_CLIENT_ID: "client",
      PORTAL_ENTRA_TENANT_ID: "tenant",
      PORTAL_ENTRA_API_SCOPE: "api://app/access_as_user",
      PORTAL_BRAND_NAME: "Acme Cloud",
      PORTAL_BRAND_PRIMARY_COLOR: "#123ABC",
    });
    expect(config.apiBaseUrl).toBe("https://api.example.test");
    expect(config.brand).toMatchObject({ name: "Acme Cloud", primaryColor: "#123ABC" });
    expect(isAuthConfigured(config)).toBe(true);
  });
});

describe("brand logo (PORTAL_BRAND_LOGO_PATH)", () => {
  it("accepts only same-origin image paths, so the CSP img-src 'self' keeps holding", () => {
    expect(readConfigFromEnv({ PORTAL_BRAND_LOGO_PATH: "/brand/logo.svg" }).brand.logoPath).toBe("/brand/logo.svg");
    expect(readLogoPath(" /brand/Logo_2.PNG ")).toBe("/brand/Logo_2.PNG");
    for (const bad of ["https://cdn.example.com/logo.svg", "//cdn.example.com/logo.svg", "javascript:alert(1)", "/brand/../secret.svg", "/logo.svg?x=1", "/logo.gif", "logo.svg", ""]) {
      expect(readLogoPath(bad), bad).toBeNull();
    }
  });
});

describe("simulated sign-in (PORTAL_AUTH_MODE)", () => {
  it("defaults to Microsoft Entra ID", () => {
    expect(readAuthMode({})).toBe("msal");
    expect(readAuthMode({ PORTAL_AUTH_MODE: "msal", NODE_ENV: "production" })).toBe("msal");
  });

  it("allows dev and test outside production, needing only the API URL", () => {
    expect(readAuthMode({ PORTAL_AUTH_MODE: "dev", NODE_ENV: "development" })).toBe("dev");
    expect(readAuthMode({ PORTAL_AUTH_MODE: "TEST", NODE_ENV: "test" })).toBe("test");
    const config = readConfigFromEnv({ PORTAL_AUTH_MODE: "dev", NODE_ENV: "development", PORTAL_API_BASE_URL: "http://localhost:5080" });
    expect(isAuthConfigured(config)).toBe(true);
  });

  it("refuses the simulated modes on a production server and unknown values", () => {
    expect(() => readConfigFromEnv({ PORTAL_AUTH_MODE: "dev", NODE_ENV: "production" })).toThrow(/nunca en un servidor de producción/);
    expect(() => readConfigFromEnv({ PORTAL_AUTH_MODE: "test", NODE_ENV: "production" })).toThrow(/producción/);
    expect(() => readAuthMode({ PORTAL_AUTH_MODE: "none" })).toThrow(/PORTAL_AUTH_MODE/);
  });
});

describe("navigation and formatting", () => {
  it("separates the customer portal from the partner console", () => {
    expect(customerNavigation(customerUser).map((i) => i.href)).toEqual(["/portal", "/portal/catalog", "/portal/solutions", "/portal/subscriptions", "/portal/orders", "/portal/statements"]);
    expect(partnerNavigation(customerUser)).toEqual([]);
    expect(customerNavigation(finance)).toEqual([]);
    expect(partnerNavigation(finance).map((i) => i.href)).toEqual(["/portal/admin", "/portal/admin/billing"]);
    expect(partnerNavigation(operator).map((i) => i.href)).toEqual([
      "/portal/admin", "/portal/admin/approvals", "/portal/admin/support", "/portal/admin/quotes", "/portal/admin/organizations", "/portal/admin/catalog", "/portal/admin/use-cases",
      "/portal/admin/sync",
      "/portal/admin/changes",
    ]);
    // The customer sees statements, not invoices; the console keeps "Facturación" for the Microsoft invoice side.
    expect(customerNavigation(customerUser).at(-1)?.label).toBe("statements");
    expect(partnerNavigation(finance).at(-1)?.label).toBe("billing");
    expect(isConsolePath("/portal/admin/sync")).toBe(true);
    expect(isConsolePath("/portal/catalog")).toBe(false);
  });

  it("formats USD and an optional local currency in the active language", () => {
    for (const language of ["es", "en"] as const) {
      const format = formatter(language);
      expect(format.usd(7.2)).toMatch(/7\.20/);
      expect(format.local(55.5, "GTQ")).toMatch(/55\.50/);
      expect(format.local(null, "GTQ")).toBe("—");
      expect(format.local(10, null)).toBe("—");
    }
  });
});
