import { expect, test, type Page } from "@playwright/test";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { expectAccessible, signInAs, users } from "./fixtures";

// Diagnóstico UX-12: Spanish by default, English on request (selector or Accept-Language), with <html lang> following
// the choice and the page still passing axe.

test("la portada cambia a inglés con el selector, lo recuerda y pasa axe", async ({ page }) => {
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("lang", "es");
  await expect(page.getByRole("heading", { level: 1, name: "Tus licencias Microsoft, en autoservicio" })).toBeVisible();

  await page.getByRole("group", { name: "Idioma" }).getByRole("button", { name: "EN English" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.getByRole("heading", { level: 1, name: "Your Microsoft licenses, self-service" })).toBeVisible();
  await expect(page.getByRole("button", { name: "EN English" })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByLabel("Test user")).toBeEnabled();
  await expectAccessible(page, "portada en inglés");

  // The choice is a cookie read by the server: it survives a reload, before any client code runs.
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.getByRole("heading", { level: 1, name: "Your Microsoft licenses, self-service" })).toBeVisible();

  await page.getByRole("group", { name: "Language" }).getByRole("button", { name: "ES Español" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "es");
  await expect(page.getByRole("heading", { level: 1, name: "Tus licencias Microsoft, en autoservicio" })).toBeVisible();
});

test("un navegador en inglés recibe el portal en inglés sin elegirlo", async ({ browser }) => {
  const context = await browser.newContext({ locale: "en-US" });
  const page = await context.newPage();
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.getByText("Development mode: simulated sign-in")).toBeVisible();
  await context.close();
});

// Signed-in screens in English: the selector in the portal header switches the whole customer portal and the partner
// console (every screen's texts come from messages/*.json), <html lang> follows and each page still passes axe.
const en = JSON.parse(readFileSync(join(__dirname, "..", "messages", "en.json"), "utf8"));

async function switchToEnglish(page: Page) {
  await page.getByRole("banner").getByRole("group", { name: "Idioma" }).getByRole("button", { name: "EN English" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
}

const customerPagesEn: [path: string, title: string | RegExp][] = [
  ["/portal", new RegExp(`^${en.dashboard.hello}`)],
  ["/portal/catalog", en.catalog.title],
  ["/portal/catalog/compare", en.compare.title],
  ["/portal/solutions", en.solutions.title],
  ["/portal/subscriptions", en.subscriptions.title],
  ["/portal/cart", en.cart.title],
  ["/portal/orders", en.orders.title],
  ["/portal/statements", en.statements.title],
];

test("el portal del cliente en inglés, con axe en cada pantalla", async ({ page }) => {
  await signInAs(page, users.customerAdmin);
  await switchToEnglish(page);
  await expect(page.getByRole("navigation").first().getByRole("link", { name: en.nav.marketplace })).toBeVisible();
  for (const [path, title] of customerPagesEn) {
    await test.step(path, async () => {
      await page.goto(path);
      await expect(page.locator("html")).toHaveAttribute("lang", "en");
      await expect(page.getByRole("heading", { level: 1 }).first()).toHaveText(title);
      await expectAccessible(page, `${path} (en)`);
    });
  }
  await test.step("ficha de producto", async () => {
    await page.goto("/portal/catalog/DEV-M365-STANDARD-P1M");
    await expect(page.getByRole("heading", { level: 1 }).first()).toBeVisible();
    await expectAccessible(page, "ficha de producto (en)");
  });
});

const partnerPagesEn: [path: string, title: string][] = [
  ["/portal/admin", en.console.title],
  ["/portal/admin/approvals", en.approvals.title],
  ["/portal/admin/renewals", en.renewals.title],
  ["/portal/admin/support", en.supportDesk.title],
  ["/portal/admin/quotes", en.quotes.title],
  ["/portal/admin/new-sale", en.newSale.title],
  ["/portal/admin/organizations", en.organizations.title],
  ["/portal/admin/catalog", en.catalogAdmin.title],
  ["/portal/admin/use-cases", en.useCasesAdmin.title],
  ["/portal/admin/sync", en.sync.title],
  ["/portal/admin/billing", en.billing.title],
];

test("la consola del partner en inglés, con axe en cada pantalla", async ({ page }) => {
  await signInAs(page, users.partnerAdmin);
  await switchToEnglish(page);
  for (const [path, title] of partnerPagesEn) {
    await test.step(path, async () => {
      await page.goto(path);
      await expect(page.locator("html")).toHaveAttribute("lang", "en");
      await expect(page.getByRole("heading", { level: 1 }).first()).toHaveText(title);
      await expectAccessible(page, `${path} (en)`);
    });
  }
  // Back to Spanish from the header: the console follows without signing in again.
  await page.getByRole("banner").getByRole("group", { name: "Language" }).getByRole("button", { name: "ES Español" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "es");
  await expect(page.getByRole("heading", { level: 1 }).first()).toHaveText("Facturación");
});
