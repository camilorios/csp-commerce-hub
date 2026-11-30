import { expect, test } from "@playwright/test";
import { expectAccessible, signInAs, users } from "./fixtures";

// LICENSE-INSIGHT-01 (phase 2): «Uso de licencias» for the customer's Global Administrator and the console view. The E2E
// API has the feature on and the weekly job off, so there is no read yet: both views show the empty state, never Graph.

test("el Administrador global del cliente ve «Uso de licencias» (solo lectura)", async ({ page }) => {
  await signInAs(page, users.customerAdmin);
  await page.getByRole("link", { name: "Uso de licencias" }).first().click();
  await expect(page.getByRole("heading", { level: 1, name: "Uso de licencias" })).toBeVisible();
  await expect(page.getByTestId("license-insight-cutoff")).toContainText("Fecha de corte:");
  await expect(page.getByText("Todavía no hay datos de uso de licencias")).toBeVisible();
  await expect(page.getByRole("button", { name: "Relanzar" })).toHaveCount(0);
  await expectAccessible(page, "uso de licencias (cliente)");
});

test("la consola del partner muestra el insight por cliente con «Relanzar» para PlatformAdmin", async ({ page }) => {
  await signInAs(page, users.partnerAdmin, "/portal/admin/license-insight");
  await expect(page.getByRole("heading", { level: 1, name: "Uso de licencias de clientes" })).toBeVisible();
  await page.getByLabel("Buscar cliente").fill("Contoso");
  await page.getByRole("button", { name: "Buscar" }).click();
  await page.getByRole("list", { name: "Clientes encontrados" }).getByRole("button").first().click();
  await expect(page.getByRole("heading", { level: 2, name: /^Uso de licencias de / })).toBeVisible();
  await expect(page.getByRole("button", { name: "Relanzar" })).toBeVisible();
  await expectAccessible(page, "uso de licencias (consola)");
});
