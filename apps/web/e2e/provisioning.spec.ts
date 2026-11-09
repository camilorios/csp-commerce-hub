import { expect, test, type APIRequestContext } from "@playwright/test";
import { apiUrl, asUser, DEMO_ORG, expectAccessible, signInAs, users } from "./fixtures";

/**
 * PROV-AUTO-01 in the E2E environment (PartnerCenter disabled, writes Disabled, no automatic provisioning): a partner's
 * approval leaves the order "Aprobado, pendiente de aprovisionamiento" with the reason, nothing is sent to Microsoft,
 * and pressing "Aprovisionar en Microsoft" explains which safeguard is missing (with a support reference) instead of
 * "Ocurrió un error inesperado". Nothing here reaches Partner Center.
 */
test.describe.configure({ mode: "serial" });

const PARTNER_ADMIN_OID = "de000000-0000-4000-8000-000000000001";

async function submittedOrder(request: APIRequestContext): Promise<{ id: string; number: string }> {
  const headers = asUser(users.customerAdmin);
  const items = await request.get(`${apiUrl}/api/v1/marketplace/items?organizationId=${DEMO_ORG}&pageSize=100`, { headers });
  const item = ((await items.json()) as { items: { id: string; name: string }[] }).items.find((i) => i.name === "Microsoft 365 Business Basic");
  expect(item, "la semilla incluye Microsoft 365 Business Basic").toBeTruthy();

  const draft = await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders`, { headers });
  expect(draft.ok()).toBeTruthy();
  const orderId = ((await draft.json()) as { id: string }).id;
  const added = await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/${orderId}/lines`, {
    headers, data: { catalogItemId: item!.id, quantity: 1 },
  });
  expect(added.ok()).toBeTruthy();
  const withLine = (await added.json()) as { concurrencyStamp: string };
  const submitted = await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/${orderId}/submit`, {
    headers, data: { concurrencyStamp: withLine.concurrencyStamp, acceptPurchaseTerms: true },
  });
  expect(submitted.ok()).toBeTruthy();
  const order = (await submitted.json()) as { id: string; number: string; status: string };
  expect(order.status).toBe("PendingPartnerReview");
  return order;
}

test("aprobación del partner sin escritura habilitada: queda pendiente con la causa y el error es claro", async ({ page, browser, request }) => {
  const order = await submittedOrder(request);

  // The partner approves from the approvals screen.
  await signInAs(page, users.partnerAdmin, "/portal/admin/approvals");
  const card = page.locator("article").filter({ has: page.getByRole("heading", { name: order.number }) });
  await card.getByRole("button", { name: "Aprobar (partner)" }).click();
  await expect(card).toHaveCount(0);

  // Approved, not provisioned: writes are Disabled here, so nothing was queued.
  const readiness = await request.get(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/${order.id}/provisioning/readiness`, {
    headers: asUser(users.partnerAdmin),
  });
  expect(await readiness.json()).toMatchObject({ writeMode: "Disabled", automatic: false, blockedCode: "provisioning-write-disabled" });
  const ops = await request.get(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/${order.id}/provisioning`, { headers: asUser(users.partnerAdmin) });
  expect(await ops.json()).toEqual([]);

  // The customer sees a plain status, without configuration details.
  const customer = await (await browser.newContext()).newPage();
  await signInAs(customer, users.customerAdmin, `/portal/orders/${order.id}`);
  const timeline = customer.getByRole("list", { name: "Estado del pedido" });
  await expect(timeline.getByText("Aprobado, pendiente de aprovisionamiento")).toBeVisible();
  await expect(timeline.getByText("Tu proveedor completará el aprovisionamiento en Microsoft.")).toBeVisible();
  await expect(timeline.getByText(/PARTNER_CENTER/)).toHaveCount(0);
  await expectAccessible(customer, "pedido aprobado (cliente)");

  // The platform admin opens the order (as a member of the demo organization) and sees why it is held.
  const member = await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/members`, {
    headers: asUser(users.partnerAdmin), data: { userObjectId: PARTNER_ADMIN_OID, role: "CustomerUser" },
  });
  expect([201, 409]).toContain(member.status());
  const admin = await (await browser.newContext()).newPage();
  await signInAs(admin, users.partnerAdmin, `/portal/orders/${order.id}`);
  const adminTimeline = admin.getByRole("list", { name: "Estado del pedido" });
  await expect(adminTimeline.getByText(/No se aprovisiona automáticamente: el modo de escritura de Partner Center está deshabilitado/)).toBeVisible();

  // Manual provisioning stays available and now says exactly what is missing.
  await admin.getByLabel(`Escribe ${order.number} para confirmar`).fill(order.number);
  await admin.getByRole("button", { name: "Aprovisionar en Microsoft" }).click();
  const alert = admin.locator(".alert").filter({ hasText: "No se pudo aprovisionar" });
  await expect(alert).toContainText("el modo de escritura de Partner Center está deshabilitado (PARTNER_CENTER_WRITE_MODE=Disabled)");
  await expect(alert).toContainText(/\(ref\. [0-9a-f]{8,}\)/);
  await expect(admin.getByText("Ocurrió un error inesperado. Inténtalo de nuevo.")).toHaveCount(0);
  await expectAccessible(admin, "pedido aprobado (partner)");
});
