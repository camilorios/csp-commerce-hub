import { expect, test } from "@playwright/test";
import { apiUrl, asUser, CLOSED_WINDOW_SUBSCRIPTION, DEMO_ORG, expectAccessible, signInAs, users } from "./fixtures";

/**
 * SUBS-QTY-01 against the real API and PostgreSQL (Partner Center disabled: nothing reaches Microsoft). The customer
 * admin changes licenses from "Mis suscripciones": an increase (with the purchase terms) and a reduction inside the
 * 6-day window, each sent as its own request; the partner's approval then shows it as being applied.
 */
test.describe.configure({ mode: "serial" });

const orders = `${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders`;
const card = (page: import("@playwright/test").Page, name: string) =>
  page.locator("article.sub-card").filter({ has: page.getByRole("heading", { name, exact: true }) });

let increaseOrder = "";

test("aumentar licencias: confirmación con cantidad actual → nueva, cobro, prorrateo y condiciones de compra", async ({ page }) => {
  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  const premium = card(page, "Microsoft 365 Business Premium");
  await expect(premium.locator(".sub-qty .big")).toHaveText("5");

  await premium.getByRole("button", { name: "Más" }).click();
  await premium.getByRole("button", { name: "Más" }).click();
  await expect(premium.getByText(/Cargo adicional estimado:/)).toBeVisible();
  await premium.getByRole("button", { name: "Subir a 7" }).click();

  const dialog = page.getByRole("dialog", { name: "¿Confirmas el cambio de licencias?" });
  await expect(dialog).toBeVisible();
  const row = dialog.getByRole("table", { name: "Cambio de licencias" }).getByRole("row", { name: /Microsoft 365 Business Premium/ });
  await expect(row).toContainText("5 → 7");
  await expect(row).toContainText("1 año");
  await expect(dialog).toContainText("prorrateado");
  await expect(dialog.getByRole("note")).toContainText("Período de gracia de 6 días para cancelar");
  await expectAccessible(page, "confirmación de cambio de licencias");

  const send = dialog.getByRole("button", { name: "Enviar aumento a 7" });
  await expect(send).toBeDisabled();
  await dialog.getByLabel("Confirmo la compra y acepto las condiciones de cobro y el plazo de cancelación de 6 días").check();
  await send.click();

  const notice = page.getByText(/^Solicitud ORD-\S+ enviada: 5 → 7 licencias/);
  await expect(notice).toBeVisible();
  increaseOrder = (await notice.textContent())!.match(/ORD-\S+/)![0];
  // Pending approval: the card shows it and no second change can be started.
  await expect(premium.getByRole("status")).toContainText("Cambio a 7 licencias pendiente de aprobación");
  await expect(premium.getByRole("link", { name: increaseOrder })).toBeVisible();
  await expect(premium.getByRole("textbox", { name: "Nueva cantidad" })).toHaveCount(0);
});

test("reducir dentro de los 6 días: aviso del plazo, sin condiciones de compra", async ({ page }) => {
  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  const basic = card(page, "Microsoft 365 Business Basic");
  await basic.getByRole("textbox", { name: "Nueva cantidad" }).fill("9");
  await basic.getByRole("button", { name: "Bajar a 9" }).click();

  const dialog = page.getByRole("dialog", { name: "¿Confirmas el cambio de licencias?" });
  await expect(dialog.getByRole("row", { name: /Microsoft 365 Business Basic/ })).toContainText("10 → 9");
  await expect(dialog.getByRole("note")).toContainText("Reducción solo dentro del plazo de 6 días");
  await dialog.getByLabel("Entiendo que quedarán 9 licencias y que los usuarios sin licencia pierden el acceso").check();
  await dialog.getByRole("button", { name: "Enviar reducción a 9" }).click();

  await expect(page.getByText(/^Solicitud ORD-\S+ enviada: 10 → 9 licencias/)).toBeVisible();
  await expect(basic.getByRole("status")).toContainText("Cambio a 9 licencias pendiente de aprobación");
});

test("la API aplica las mismas reglas: plazo, mínimo 1, cambio pendiente y aprobación del partner", async ({ page, request }) => {
  const headers = asUser(users.customerAdmin);
  const change = (subscriptionId: string, newQuantity: number, acceptPurchaseTerms = false) =>
    request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/subscriptions/${subscriptionId}/quantity-change`,
      { headers, data: { newQuantity, acceptPurchaseTerms } });
  const code = async (r: Awaited<ReturnType<typeof change>>) => ((await r.json()) as { code: string }).code;

  const closed = await change(CLOSED_WINDOW_SUBSCRIPTION, 20);
  expect(closed.status()).toBe(400);
  expect(await code(closed)).toBe("subscription-quantity-window-closed");
  const zero = await change(CLOSED_WINDOW_SUBSCRIPTION, 0);
  expect(await code(zero)).toBe("subscription-quantity-below-minimum");
  const noTerms = await change(CLOSED_WINDOW_SUBSCRIPTION, 30);
  expect(await code(noTerms)).toBe("order-purchase-terms-required");

  const subs = (await (await request.get(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/subscriptions`, { headers })).json()) as
    { id: string; offerName: string; quantityChange: { orderId: string; state: string } | null }[];
  const premium = subs.find((s) => s.offerName === "Microsoft 365 Business Premium")!;
  expect(premium.quantityChange?.state).toBe("PendingApproval");
  expect(await code(await change(premium.id, 8, true))).toBe("subscription-quantity-change-pending");

  // The partner approves it; with Partner Center disabled it waits for provisioning ("applying").
  const order = (await (await request.get(`${orders}/${premium.quantityChange!.orderId}`, { headers })).json()) as { id: string; concurrencyStamp: string };
  const approved = await request.post(`${orders}/${order.id}/partner-approval`,
    { headers: asUser(users.partnerAdmin), data: { concurrencyStamp: order.concurrencyStamp } });
  expect(approved.ok()).toBeTruthy();

  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  await expect(card(page, "Microsoft 365 Business Premium").getByRole("status")).toContainText("Aplicando cambio a 7 licencias en Microsoft");
  await expectAccessible(page, "suscripciones con cambios de licencias");
});
