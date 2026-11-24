import AxeBuilder from "@axe-core/playwright";
import { expect, type Page } from "@playwright/test";

/** Users of the API's simulated sign-in (apps/api/Security/DevAuthentication.cs), seeded by DevDataSeeder. */
export const users = {
  partnerAdmin: { key: "partner-admin", name: "Ana Admin (partner)" },
  customerAdmin: { key: "customer-admin", name: "Carla Cliente (admin)" },
  /** ACCESS-AUTO-01: customer-tenant user without Global Administrator in wids: sees the access denied screen. */
  customerUser: { key: "customer-user", name: "Bruno Comprador" },
  /** ACCESS-AUTO-01: Global Administrator of the demo customer without a seeded membership: enters automatically. */
  newCustomer: { key: "customer-new", name: "Nora Nueva" },
} as const;

type User = (typeof users)[keyof typeof users];

/** Signs in through the portal's simulated sign-in and waits for the portal shell. */
export async function signInAs(page: Page, user: User, path = "/portal") {
  await page.goto("/");
  await expect(page.getByText("Modo de desarrollo: inicio de sesión simulado")).toBeVisible();
  const select = page.getByLabel("Usuario de prueba");
  await expect(select).toBeEnabled();
  await select.selectOption(user.key);
  await page.getByRole("button", { name: "Entrar" }).click();
  await expect(page.getByText(`inicio de sesión simulado como ${user.name}`)).toBeVisible();
  await expect(page.getByRole("banner")).toBeVisible();
  if (path !== "/portal") await page.goto(path);
}

const SEVERE = new Set(["serious", "critical"]);

/**
 * Runs axe (WCAG 2.x A/AA) on the current page and fails on serious or critical violations. Next.js' development
 * overlay is not part of the product and is excluded.
 */
export async function expectAccessible(page: Page, label = page.url()) {
  await page.waitForLoadState("networkidle").catch(() => undefined);
  await expect(page.locator(".skeleton").first()).toHaveCount(0);
  const results = await new AxeBuilder({ page })
    .withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"])
    .exclude("nextjs-portal")
    .analyze();
  const severe = results.violations.filter((v) => SEVERE.has(v.impact ?? ""));
  const report = severe.map((v) => `${v.impact} ${v.id}: ${v.help}\n${v.nodes.map((n) => `  ${n.target.join(" ")} — ${n.failureSummary?.split("\n").join(" ")}`).join("\n")}`);
  // Soft: a flow keeps going and the report lists every page with problems; the test still fails.
  expect.soft(severe.map((v) => v.id), `Violaciones de accesibilidad en ${label}:\n${report.join("\n")}`).toEqual([]);
}

/** Order number shown in the cart ("Pedido ORD-…"). */
export async function cartOrderNumber(page: Page): Promise<string> {
  const text = await page.getByText(/^Pedido ORD-/).first().textContent();
  return text!.replace("Pedido ", "").trim();
}

/** Adds one license of a catalog plan from the marketplace. */
export async function addFromCatalog(page: Page, productName: string) {
  await page.goto("/portal/catalog");
  const card = page.locator("article.plan-card").filter({ has: page.getByRole("heading", { name: productName, exact: true }) }).first();
  await expect(card).toBeVisible();
  await card.getByRole("button", { name: /^Agregar/ }).click();
  await expect(page.getByText(new RegExp(`Agregaste \\d+ × ${productName}`))).toBeVisible();
}

/** Opens the cart and submits it through the final review dialog. */
export async function submitCart(page: Page): Promise<string> {
  await page.goto("/portal/cart");
  await expect(page.getByRole("heading", { name: "Carrito" })).toBeVisible();
  await page.getByRole("button", { name: "Revisar y enviar" }).click();
  const dialog = page.getByRole("dialog", { name: /¿Estás seguro de tu compra\?/ });
  await expect(dialog).toBeVisible();
  await expectAccessible(page, "diálogo de envío");
  // Term licenses (CART-TERMS-01) are accepted with their billing conditions; other orders with the general terms.
  await dialog.getByLabel(/Confirmo la compra y acepto las condiciones de cobro|Acepto los términos/).check();
  const number = await cartOrderNumber(page);
  await dialog.getByRole("button", { name: "Enviar pedido" }).click();
  await expect(page.getByRole("heading", { name: `Pedido ${number} enviado` })).toBeVisible();
  return number;
}

export const apiUrl = `http://localhost:${process.env.E2E_API_PORT ?? 5190}`;
export const DEMO_ORG = "de000000-0000-4000-8000-0000000000a1";
export const CLOSED_WINDOW_SUBSCRIPTION = "de000000-0000-4000-8000-0000000000c2";
/** Seeded purchase made through the portal an hour ago, not yet listed by Microsoft (SUBS-NEW-01). */
export const RECENT_PURCHASE_SUBSCRIPTION = "de000000-0000-4000-8000-0000000000c3";

/** Headers of a direct API call as a simulated user, to assert what the API itself allows. */
export const asUser = (user: User) => ({ Authorization: `Bearer dev.${user.key}` });

/**
 * CSPHUB-UI-08: "Mis suscripciones" is a table; each subscription's detail (licenses, cancellation, its state) opens in
 * a side panel from the product name in its row. Opens that panel (closing another one first) and returns it.
 */
export async function openSubscription(page: Page, name: string) {
  const panel = page.getByRole("dialog", { name, exact: true });
  if (await panel.isVisible()) return panel;
  const other = page.locator("[role='dialog'][aria-modal='true']");
  if (await other.count()) {
    await other.getByRole("button", { name: "Cerrar" }).first().click();
    await expect(other).toHaveCount(0);
  }
  await page.getByRole("table", { name: "Suscripciones de tu empresa" }).getByRole("button", { name, exact: true }).click();
  await expect(panel).toBeVisible();
  return panel;
}
