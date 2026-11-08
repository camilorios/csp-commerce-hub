import { describe, expect, it } from "vitest";
import { customerUser, finance, operator } from "../test/fixtures";
import { isAuthConfigured, readConfigFromEnv } from "./config";
import { formatLocal, formatUsd } from "./format";
import { customerNavigation, isConsolePath, partnerNavigation } from "./navigation";

describe("runtime config", () => {
  it("applies defaults and rejects unsafe brand colors", () => {
    const config = readConfigFromEnv({ PORTAL_BRAND_PRIMARY_COLOR: "red;}body{display:none" });
    expect(config.brand.name).toBe("CSP Commerce Hub");
    expect(config.brand.primaryColor).toBe("#0f62fe");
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

describe("navigation and formatting", () => {
  it("separates the customer portal from the partner console", () => {
    expect(customerNavigation(customerUser).map((i) => i.href)).toEqual(["/portal", "/portal/catalog", "/portal/solutions", "/portal/subscriptions", "/portal/orders", "/portal/statements"]);
    expect(partnerNavigation(customerUser)).toEqual([]);
    expect(customerNavigation(finance)).toEqual([]);
    expect(partnerNavigation(finance).map((i) => i.href)).toEqual(["/portal/admin", "/portal/admin/billing"]);
    expect(partnerNavigation(operator).map((i) => i.href)).toEqual([
      "/portal/admin", "/portal/admin/approvals", "/portal/admin/quotes", "/portal/admin/organizations", "/portal/admin/catalog", "/portal/admin/use-cases",
      "/portal/admin/sync",
    ]);
    expect(isConsolePath("/portal/admin/sync")).toBe(true);
    expect(isConsolePath("/portal/catalog")).toBe(false);
  });

  it("formats USD and an optional local currency", () => {
    expect(formatUsd(7.2)).toMatch(/7\.20/);
    expect(formatLocal(55.5, "GTQ")).toMatch(/55\.50/);
    expect(formatLocal(null, "GTQ")).toBe("—");
    expect(formatLocal(10, null)).toBe("—");
  });
});
