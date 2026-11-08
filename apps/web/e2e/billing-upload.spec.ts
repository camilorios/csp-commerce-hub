import path from "node:path";
import { expect, test } from "@playwright/test";
import { expectAccessible, signInAs, users } from "./fixtures";

// The reconciliation file exactly as Partner Center downloads it (official columns, UTF-8 with BOM), shared with the API tests.
const fixture = path.resolve(__dirname, "../../../tests/CspCommerce.Api.Tests/Fixtures/Billing/nce-billed-invoice-recon-G016907411.csv");

test("facturación: cargar la conciliación de Partner Center sin permiso de Graph", async ({ page }) => {
  await signInAs(page, users.partnerAdmin, "/portal/admin/billing");
  await expect(page.getByRole("heading", { name: "Cargar la conciliación de Partner Center" })).toBeVisible();
  // The monthly import is off by default and needs Graph: the card says so and the manual relaunch is disabled.
  await expect(page.getByRole("heading", { name: "Importación automática mensual" })).toBeVisible();
  await expect(page.getByText("Inactiva", { exact: true })).toBeVisible();
  await expectAccessible(page, "facturación (carga)");

  await page.getByLabel("Archivo de conciliación de la factura").setInputFiles(fixture);
  await page.getByRole("button", { name: "Cargar archivo" }).click();
  await expect(page.getByText("Archivo recibido.")).toBeVisible();

  const row = page.getByRole("row").filter({ hasText: "G016907411" });
  await expect(async () => {
    await page.getByRole("button", { name: "Actualizar", exact: true }).click();
    await expect(row.getByText("Ingerida", { exact: true })).toBeVisible({ timeout: 2_000 });
  }).toPass({ timeout: 60_000 });
  await expect(row.getByText("Archivo cargado: nce-billed-invoice-recon-G016907411.csv")).toBeVisible();
  await expect(row.getByRole("cell", { name: "4", exact: true })).toBeVisible();
});
