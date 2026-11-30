import { expect, test } from "@playwright/test";
import { expectAccessible, signInAs, users } from "./fixtures";

// axe on every page of the portal (Diagnóstico 4.6): serious and critical WCAG 2.x A/AA violations fail the run.

test("portada sin sesión", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible();
  await expect(page.getByLabel("Usuario de prueba")).toBeEnabled();
  await expectAccessible(page, "portada");
});

const customerPages = [
  "/portal",
  "/portal/catalog",
  "/portal/catalog/DEV-M365-STANDARD-P1M",
  "/portal/catalog/compare",
  "/portal/solutions",
  "/portal/solutions/device-management",
  "/portal/subscriptions",
  "/portal/cart",
  "/portal/orders",
  "/portal/statements",
  // LICENSE-INSIGHT-01 (phase 2): the E2E API runs with LicenseInsight:Enabled (no scheduled reads).
  "/portal/license-usage",
];

test("páginas del cliente", async ({ page }) => {
  await signInAs(page, users.customerAdmin);
  for (const path of customerPages) {
    await test.step(path, async () => {
      await page.goto(path);
      await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
      await expectAccessible(page, path);
    });
  }
  await test.step("detalle de un pedido", async () => {
    await page.goto("/portal/orders");
    const first = page.getByRole("row").nth(1).getByRole("link");
    if (await first.count()) {
      await first.click();
      await expect(page.getByRole("heading", { name: /^Pedido / })).toBeVisible();
      await expectAccessible(page, "detalle del pedido");
    }
  });
});

const partnerPages = [
  "/portal/admin",
  "/portal/admin/approvals",
  "/portal/admin/renewals",
  "/portal/admin/support",
  "/portal/admin/quotes",
  "/portal/admin/new-sale",
  "/portal/admin/organizations",
  "/portal/admin/catalog",
  "/portal/admin/sync",
  "/portal/admin/billing",
  "/portal/admin/license-insight",
];

test("consola del partner", async ({ page }) => {
  await signInAs(page, users.partnerAdmin);
  for (const path of partnerPages) {
    await test.step(path, async () => {
      await page.goto(path);
      await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
      await expectAccessible(page, path);
    });
  }
  await test.step("editor del catálogo (diálogo)", async () => {
    await page.goto("/portal/admin/catalog");
    const edit = page.getByRole("button", { name: /^Editar/ }).first();
    if (await edit.count()) {
      await edit.click();
      await expect(page.getByRole("dialog")).toBeVisible();
      await expectAccessible(page, "editor del catálogo");
    }
  });
});

// CSPHUB-UI-05/06: the same pages with the redesigned shell (PORTAL_UI_SHELL=v2). The simulated sign-in lets the
// `portal-ui-shell` cookie choose the shell per test, so one run covers the flag on and off.
test.describe("con PORTAL_UI_SHELL=v2", () => {
  test.beforeEach(async ({ page, baseURL }) => {
    await page.context().addCookies([{ name: "portal-ui-shell", value: "v2", url: baseURL! }]);
  });

  test("consola del partner (v2)", async ({ page }) => {
    await signInAs(page, users.partnerAdmin, "/portal/admin");
    await expect(page.getByRole("banner")).toHaveAttribute("data-shell", "console");
    for (const path of partnerPages) {
      await test.step(path, async () => {
        await page.goto(path);
        await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
        await expectAccessible(page, `${path} (v2)`);
      });
    }
  });

  test("consola del partner en 390 px: barra superior de 56 px sin envolver", async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await signInAs(page, users.partnerAdmin, "/portal/admin");
    const banner = page.getByRole("banner");
    await expect(banner).toHaveAttribute("data-shell", "console");
    const box = await banner.boundingBox();
    expect(Math.round(box!.height)).toBe(56);
    expect(await banner.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);
    const toggle = banner.getByRole("button", { name: "Menú de la consola" });
    await expect(toggle).toHaveAttribute("aria-expanded", "false");
    await toggle.click();
    await expect(toggle).toHaveAttribute("aria-expanded", "true");
    await expect(page.getByRole("navigation", { name: "Consola del partner" }).getByRole("link", { name: "Facturación" })).toBeVisible();
    await expectAccessible(page, "consola 390 px (v2)");
  });

  test("páginas del cliente (v2)", async ({ page }) => {
    await signInAs(page, users.customerAdmin);
    await expect(page.getByRole("banner")).toHaveAttribute("data-shell", "customer");
    for (const path of customerPages) {
      await test.step(path, async () => {
        await page.goto(path);
        await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
        await expectAccessible(page, `${path} (v2)`);
      });
    }
  });

  test("portal del cliente en 390 px: cabecera de 56 px como máximo y barra inferior", async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await signInAs(page, users.customerAdmin);
    const banner = page.getByRole("banner");
    await expect(banner).toHaveAttribute("data-shell", "customer");
    expect(Math.round((await banner.boundingBox())!.height)).toBeLessThanOrEqual(56);
    expect(await banner.evaluate((el) => el.scrollWidth <= el.clientWidth)).toBe(true);
    const bottom = page.getByRole("navigation", { name: "Destinos principales" });
    await expect(bottom.getByRole("link")).toHaveCount(5);
    await expect(bottom.getByRole("link", { name: "Inicio" })).toHaveAttribute("aria-current", "page");
    for (const link of await bottom.getByRole("link").all()) expect((await link.boundingBox())!.height).toBeGreaterThanOrEqual(44);
    await bottom.getByRole("link", { name: "Suscripciones" }).click();
    await expect(page.getByRole("heading", { level: 1, name: "Mis suscripciones" })).toBeVisible();
    await expect(bottom.getByRole("link", { name: "Suscripciones" })).toHaveAttribute("aria-current", "page");
    await expectAccessible(page, "portal 390 px (v2)");
  });
});
