import { expect, test } from "@playwright/test";
import { apiUrl, asUser, CLOSED_WINDOW_SUBSCRIPTION, DEMO_ORG, expectAccessible, signInAs, users } from "./fixtures";

/**
 * QTY-REJECT-01 against the real API and PostgreSQL (Partner Center disabled: nothing reaches Microsoft). The partner
 * rejects a license increase: the subscription keeps its licenses and stays active, the card says the change was
 * rejected without changes, and the console's change log records "Rechazado — sin cambios en la suscripción". Runs before
 * subscription-quantity.spec and sync-online.spec (file order) and leaves nothing pending.
 */
test.describe.configure({ mode: "serial" });

const org = `${apiUrl}/api/v1/organizations/${DEMO_ORG}`;
const card = (page: import("@playwright/test").Page, name: string) =>
  page.locator("article.sub-card").filter({ has: page.getByRole("heading", { name, exact: true }) });

type Sub = { id: string; quantity: number; status: string; missingFromSourceSince: string | null; quantityChange: { orderId: string; state: string } | null };

test("el partner rechaza un aumento: la suscripción conserva sus licencias y sigue activa", async ({ page, request }) => {
  const headers = asUser(users.customerAdmin);
  const read = async () => ((await (await request.get(`${org}/subscriptions`, { headers })).json()) as Sub[]).find((s) => s.id === CLOSED_WINDOW_SUBSCRIPTION)!;
  const before = await read();
  expect(before.status).toBe("active");

  const requested = await request.post(`${org}/subscriptions/${CLOSED_WINDOW_SUBSCRIPTION}/quantity-change`,
    { headers, data: { newQuantity: before.quantity + 1, acceptPurchaseTerms: true } });
  // A retried run finds the change it created on the first attempt.
  expect([200, 409]).toContain(requested.status());
  const pending = (await read()).quantityChange!;
  expect(pending.state).toBe("PendingApproval");

  const order = (await (await request.get(`${org}/orders/${pending.orderId}`, { headers })).json()) as { id: string; concurrencyStamp: string };
  const rejected = await request.post(`${org}/orders/${order.id}/reject`,
    { headers: asUser(users.partnerAdmin), data: { concurrencyStamp: order.concurrencyStamp, reason: "No aprobamos este aumento por ahora." } });
  expect(rejected.ok()).toBeTruthy();

  // Same licenses, still active, never "not found in Microsoft".
  const after = await read();
  expect(after).toMatchObject({ quantity: before.quantity, status: "active", missingFromSourceSince: null });

  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  const standard = card(page, "Microsoft 365 Business Standard");
  await expect(standard.getByRole("status")).toContainText(
    `Cambio a ${before.quantity + 1} licencias rechazado: tu suscripción sigue con ${before.quantity} licencias, sin cambios.`);
  await expect(standard.locator(".sub-qty .big")).toHaveText(String(before.quantity));
  await expect(standard.getByText("Activa")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Inactivas" })).toHaveCount(0);
  await expectAccessible(page, "cambio de licencias rechazado");
});

test("el registro de cambios anota el rechazo sin cambios en la suscripción", async ({ page, request }) => {
  const log = await request.get(`${apiUrl}/api/v1/subscription-changes?organizationId=${DEMO_ORG}&result=Rejected`,
    { headers: asUser(users.partnerAdmin) });
  expect(log.ok()).toBeTruthy();
  const rows = ((await log.json()) as { items: { quantityBefore: number; quantityAfter: number; statusBefore: string; statusAfter: string; detail: string }[] }).items;
  expect(rows.length).toBeGreaterThan(0);
  expect(rows[0]).toMatchObject({ statusBefore: "active", statusAfter: "active", detail: "Rechazado — sin cambios en la suscripción" });
  expect(rows[0].quantityAfter).toBe(rows[0].quantityBefore);

  await signInAs(page, users.partnerAdmin, "/portal/admin/changes");
  const table = page.getByRole("table", { name: "Registro de cambios de suscripciones" });
  await expect(table.getByRole("row").filter({ hasText: "Rechazado — sin cambios en la suscripción" }).first()).toBeVisible();
});
