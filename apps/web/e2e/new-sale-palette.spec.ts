import { expect, test } from "@playwright/test";
import { expectAccessible, signInAs, users } from "./fixtures";

/**
 * CSPHUB-UI Fase 2 against the real API (Partner Center disabled). «Nueva venta»: the demo partner admin is not a member of
 * any customer, so the wizard explains why there is nobody to sell to (the API only lets members create orders) and keeps
 * «Continuar» disabled with its reason. Ctrl K: the global search opens as a modal dialog, moves with the arrows and Esc
 * closes it; it passes axe with the flag on and off.
 */
for (const shell of ["v1", "v2"] as const) {
  test.describe(`PORTAL_UI_SHELL=${shell}`, () => {
    test.beforeEach(async ({ page, baseURL }) => {
      await page.context().addCookies([{ name: "portal-ui-shell", value: shell, url: baseURL! }]);
    });

    test("nueva venta: pasos, motivo del botón deshabilitado y aviso de acceso", async ({ page }) => {
      await signInAs(page, users.partnerAdmin, "/portal/admin/new-sale");
      await expect(page.getByRole("heading", { level: 1, name: "Nueva venta" })).toBeVisible();
      const stepper = page.getByRole("list", { name: "Pasos de la venta" });
      await expect(stepper.getByRole("listitem")).toHaveCount(4);
      await expect(stepper.locator('[aria-current="step"]')).toContainText("Cliente");
      await expect(page.getByText("Tu usuario no es miembro de ningún cliente")).toBeVisible();
      await expect(page.getByRole("button", { name: "Continuar" })).toBeDisabled();
      await expectAccessible(page, `nueva venta (${shell})`);
    });

    test("Ctrl K: búsqueda global accesible con teclado", async ({ page }) => {
      await signInAs(page, users.partnerAdmin, "/portal/admin");
      await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
      await page.keyboard.press("Control+k");
      const dialog = page.getByRole("dialog", { name: "Búsqueda global" });
      await expect(dialog).toBeVisible();
      const input = dialog.getByRole("combobox");
      await expect(input).toBeFocused();
      await expectAccessible(page, `búsqueda global (${shell})`);
      await input.fill("aprob");
      const option = dialog.getByRole("option", { name: /Aprobaciones/ });
      await expect(option).toBeVisible();
      await expect(input).toHaveAttribute("aria-activedescendant", (await option.getAttribute("id"))!);
      await page.keyboard.press("Enter");
      await expect(page).toHaveURL(/\/portal\/admin\/approvals$/);
      await expect(dialog).toBeHidden();
      await page.keyboard.press("Meta+k");
      await expect(dialog).toBeVisible();
      await page.keyboard.press("Escape");
      await expect(dialog).toBeHidden();
    });
  });
}
