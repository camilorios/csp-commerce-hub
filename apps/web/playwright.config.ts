import { defineConfig, devices } from "@playwright/test";

/**
 * End-to-end tests (Diagnóstico 4.6) against the real API and PostgreSQL, with the simulated sign-in on both sides:
 * the API in Development with Auth:Mode=Dev and the demo seed, the portal under `next dev` with PORTAL_AUTH_MODE=test
 * (the simulated modes are refused by production builds). Ports and the database can be overridden for local runs.
 */
const apiPort = Number(process.env.E2E_API_PORT ?? 5190);
const webPort = Number(process.env.E2E_WEB_PORT ?? 3190);
const apiUrl = `http://localhost:${apiPort}`;
const webUrl = `http://localhost:${webPort}`;
const postgres = process.env.E2E_POSTGRES ?? "Host=localhost;Port=5432;Database=cspch_e2e;Username=cspch;Password=ci-only-password";
const ci = !!process.env.CI;

export default defineConfig({
  testDir: "./e2e",
  // The flows share one seeded database and move the same orders through their states.
  fullyParallel: false,
  workers: 1,
  forbidOnly: ci,
  retries: ci ? 1 : 0,
  timeout: 120_000,
  expect: { timeout: 20_000 },
  reporter: [["list"], ["html", { outputFolder: "playwright-report", open: "never" }]],
  use: {
    baseURL: webUrl,
    locale: "es-GT",
    trace: "retain-on-failure",
    screenshot: "only-on-failure",
    // Local runs on machines without Playwright's browser build (e.g. linux-arm64) can point to a system Chromium.
    launchOptions: process.env.E2E_CHROMIUM_PATH ? { executablePath: process.env.E2E_CHROMIUM_PATH } : {},
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
  webServer: [
    {
      command: "dotnet run --project ../api/CspCommerce.Api.csproj --no-launch-profile",
      url: `${apiUrl}/health/ready`,
      timeout: 300_000,
      reuseExistingServer: !ci,
      stdout: "pipe",
      env: {
        ASPNETCORE_ENVIRONMENT: "Development",
        ASPNETCORE_URLS: apiUrl,
        ConnectionStrings__Postgres: postgres,
        Database__MigrateOnStartup: "true",
        Database__SeedDevData: "true",
        Auth__Mode: "Dev",
        Authentication__EntraId__TenantId: "00000000-0000-4000-8000-00000000d001",
        Authentication__EntraId__Audience: "api://csp-commerce-hub-e2e",
        Cors__AllowedOrigins__0: webUrl,
        PartnerCenter__Enabled: "false",
        RateLimiting__PermitPerMinute: "10000",
        // LICENSE-INSIGHT-01 (phase 2): the sections are on; the weekly job is off, so Microsoft Graph is never called.
        LicenseInsight__Enabled: "true",
        LicenseInsight__Schedule__Enabled: "false",
      },
    },
    {
      command: `npx next dev -p ${webPort}`,
      url: webUrl,
      timeout: 300_000,
      reuseExistingServer: !ci,
      env: {
        PORTAL_AUTH_MODE: "test",
        PORTAL_API_BASE_URL: apiUrl,
        // Only feeds the admin consent link of the sign-in error screen (AUTH-01); the simulated sign-in ignores it.
        PORTAL_ENTRA_CLIENT_ID: "00000000-0000-4000-8000-0000000e2e01",
        NEXT_TELEMETRY_DISABLED: "1",
      },
    },
  ],
});
