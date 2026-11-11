import { expect, test } from "@playwright/test";
import { apiUrl, asUser, CLOSED_WINDOW_SUBSCRIPTION, DEMO_ORG, expectAccessible, signInAs, users } from "./fixtures";

/**
 * SYNC-ONLINE-01 against the real API and PostgreSQL (Partner Center disabled: nothing reaches Microsoft). "Mis
 * suscripciones" follows a license change on its own: with the page open, the partner's approval shows up without
 * reloading and without any manual sync, because the page polls lightly while a change is pending. The change also
 * appears in the console's change log. Runs after subscription-quantity.spec (file order), on Business Standard.
 */
test.describe.configure({ mode: "serial" });

const org = `${apiUrl}/api/v1/organizations/${DEMO_ORG}`;
const card = (page: import("@playwright/test").Page, name: string) =>
  page.locator("article.sub-card").filter({ has: page.getByRole("heading", { name, exact: true }) });

test("tras un cambio de cantidad, Mis suscripciones se actualiza sola, sin sincronización manual", async ({ page, request }) => {
  const headers = asUser(users.customerAdmin);
  // 25 → 26 licencias de Business Standard (an increase: allowed after the 6-day window, with the purchase terms).
  const requested = await request.post(`${org}/subscriptions/${CLOSED_WINDOW_SUBSCRIPTION}/quantity-change`,
    { headers, data: { newQuantity: 26, acceptPurchaseTerms: true } });
  // A retried run finds the change it created on the first attempt.
  expect([200, 409]).toContain(requested.status());

  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  const standard = card(page, "Microsoft 365 Business Standard");
  await expect(page.getByText(/^Actualizado hace /)).toBeVisible();
  const subs = (await (await request.get(`${org}/subscriptions`, { headers })).json()) as
    { id: string; quantityChange: { orderId: string; state: string } | null }[];
  const change = subs.find((s) => s.id === CLOSED_WINDOW_SUBSCRIPTION)!.quantityChange!;

  if (change.state === "PendingApproval") {
    await expect(standard.getByRole("status")).toContainText("Cambio a 26 licencias pendiente de aprobación");
    // The partner approves in the console while the customer keeps the page open.
    const order = (await (await request.get(`${org}/orders/${change.orderId}`, { headers })).json()) as { id: string; concurrencyStamp: string };
    const approved = await request.post(`${org}/orders/${order.id}/partner-approval`,
      { headers: asUser(users.partnerAdmin), data: { concurrencyStamp: order.concurrencyStamp } });
    expect(approved.ok()).toBeTruthy();
  }

  // No reload, no "Sincronizar": the light polling (every 10 s while pending) brings the new state.
  await expect(standard.getByRole("status")).toContainText("Aplicando cambio a 26 licencias en Microsoft", { timeout: 30_000 });
  await expectAccessible(page, "mis suscripciones con actualización en línea");

  // The freshness endpoint says a change is pending; "Actualizar" needs Partner Center, which is off here.
  const status = (await (await request.get(`${org}/subscriptions/sync-status`, { headers })).json()) as { hasPendingChanges: boolean; refreshAvailable: boolean };
  expect(status).toMatchObject({ hasPendingChanges: true, refreshAvailable: false });
  const refresh = await request.post(`${org}/subscriptions/refresh`, { headers });
  expect(refresh.status()).toBe(503);
  expect(((await refresh.json()) as { code: string }).code).toBe("subscription-refresh-unavailable");
});

test("el registro de cambios muestra la solicitud del cliente al partner, con filtros y exportación", async ({ page, request }) => {
  const log = await request.get(`${apiUrl}/api/v1/subscription-changes?organizationId=${DEMO_ORG}&action=Increase&source=SelfServicePortal`,
    { headers: asUser(users.partnerAdmin) });
  expect(log.ok()).toBeTruthy();
  expect(((await log.json()) as { totalCount: number }).totalCount).toBeGreaterThan(0);
  // Customers cannot read the console's log, and it has no delete.
  expect((await request.get(`${apiUrl}/api/v1/subscription-changes`, { headers: asUser(users.customerAdmin) })).status()).toBe(403);

  await signInAs(page, users.partnerAdmin, "/portal/admin/changes");
  await expect(page.getByRole("heading", { name: "Registro de cambios de suscripciones" })).toBeVisible();
  const table = page.getByRole("table", { name: "Registro de cambios de suscripciones" });
  await expect(table.getByRole("row").filter({ hasText: "Portal autoservicio" }).filter({ hasText: "Aumento" }).first()).toBeVisible();
  // CHANGELOG-APPLIED-01: each step has its own label ("Solicitado"…), and an order's steps can be seen together.
  const requestRow = table.getByRole("row").filter({ hasText: "Aumento" }).filter({ has: page.locator(".badge", { hasText: /^Solicitado$/ }) }).first();
  await expect(requestRow).toBeVisible();
  const orderButton = requestRow.getByRole("button", { name: /^ORD-/ });
  const orderNumber = (await orderButton.textContent())!.trim();
  await orderButton.click();
  await expect(page.getByRole("rowgroup", { name: `Pedido ${orderNumber}` })).toBeVisible();
  await expect(page.getByRole("checkbox", { name: "Agrupar por pedido" })).toBeChecked();
  await expect(page.getByRole("button", { name: "Exportar CSV" })).toBeEnabled();
  await expectAccessible(page, "registro de cambios");
});
