import { expect, test } from "@playwright/test";
import { expectAccessible } from "./fixtures";

// Sign-in error screen (AUTH-01). With the simulated sign-in, an Entra error response in the address is handled like
// MSAL raises it after the redirect, so the screen is tested without Microsoft Entra.

const PORTAL_CLIENT_ID = "00000000-0000-4000-8000-0000000e2e01";
const TENANT = "9e3d6e01-5b2a-4c3d-9e8f-0a1b2c3d4e5f";

function entraError(error: string, description: string) {
  return `/portal?${new URLSearchParams({ error, error_description: description })}`;
}

const consentRequired = entraError("invalid_client",
  `AADSTS650052: The app is trying to access a service '260de6b2-077a-4abb-8605-e4c4fd0f8e98'(csp-commerce-hub-api-dev) that your organization '${TENANT}' lacks a service principal for. Contact your IT Admin to review the configuration of your service subscriptions or consent to the application in order to create the required service principal.\r\nTrace ID: 1c9b2f4e-0d3a-4b5c-8e7f-a1b2c3d4e500\r\nCorrelation ID: 0f1e2d3c-4b5a-4968-8776-655443322110\r\nTimestamp: 2026-11-08 20:01:02Z`);

const notConsented = entraError("invalid_grant",
  `AADSTS65001: The user or administrator has not consented to use the application with ID '${PORTAL_CLIENT_ID}' named 'csp-commerce-hub-portal-dev'.\r\nTrace ID: 1c9b2f4e-0d3a-4b5c-8e7f-a1b2c3d4e500\r\nCorrelation ID: 0f1e2d3c-4b5a-4968-8776-655443322110\r\nTimestamp: 2026-11-08 20:01:02Z`);

test("AADSTS65001: mensaje claro y enlace de consentimiento del administrador (una sola app)", async ({ page }) => {
  await page.goto(notConsented);
  await expect(page.getByRole("heading", { level: 1, name: "Tu organización aún no ha autorizado CSP Commerce Hub" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Autorizar como administrador" }))
    .toHaveAttribute("href", new RegExp(`^https://login\\.microsoftonline\\.com/organizations/adminconsent\\?client_id=${PORTAL_CLIENT_ID}`));
});

test("AADSTS650052: motivo propio, sin enlace de consentimiento, y detalles plegados", async ({ page }) => {
  await page.goto(consentRequired);
  await expect(page.getByRole("heading", { level: 1, name: "Falta autorizar una aplicación del proveedor" })).toBeVisible();
  await expect(page.getByText(/lacks a service principal/)).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Autorizar como administrador" })).toHaveCount(0);
  // The error response does not stay in the address.
  await expect(page).toHaveURL(/\/portal$/);
  await expectAccessible(page, "error de inicio de sesión");

  await page.getByText("Detalles técnicos para soporte").click();
  await expect(page.getByText("AADSTS650052 (invalid_client)")).toBeVisible();
  await expect(page.getByText("0f1e2d3c-4b5a-4968-8776-655443322110")).toBeVisible();
  await expectAccessible(page, "error de inicio de sesión con detalles");

  await page.getByRole("button", { name: "Volver a intentar" }).click();
  await expect(page.getByLabel("Usuario de prueba")).toBeVisible();
});

test("error de inicio de sesión en móvil y en inglés", async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto(entraError("access_denied", "AADSTS53003: Access has been blocked by Conditional Access policies."));
  await expect(page.getByRole("heading", { level: 1, name: "Tu organización bloqueó este inicio de sesión" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Autorizar como administrador" })).toHaveCount(0);
  await expectAccessible(page, "error de acceso condicional (móvil)");

  await page.getByRole("button", { name: "EN English" }).click();
  await expect(page.getByRole("heading", { level: 1, name: "Your organization blocked this sign-in" })).toBeVisible();
});
