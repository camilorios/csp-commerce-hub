import { expect, test, type Browser } from "@playwright/test";
import {
  addFromCatalog, apiUrl, asUser, CLOSED_WINDOW_SUBSCRIPTION, DEMO_ORG, expectAccessible, signInAs, submitCart, users,
} from "./fixtures";

// The flows hand orders to one another (submitted → approved by the customer → approved by the partner).
test.describe.configure({ mode: "serial" });

let adminOrder = "";
let userOrder = "";

async function newPage(browser: Browser) {
  const context = await browser.newContext();
  return context.newPage();
}

test("catálogo → agregar → carrito → enviar (administradora del cliente)", async ({ page }) => {
  await signInAs(page, users.customerAdmin);
  await expectAccessible(page, "inicio del cliente");

  await addFromCatalog(page, "Microsoft 365 Business Basic");
  await expectAccessible(page, "marketplace");

  await page.goto("/portal/cart");
  await expect(page.getByText("Microsoft 365 Business Basic").first()).toBeVisible();
  await expectAccessible(page, "carrito");

  adminOrder = await submitCart(page);
  await expect(page.getByText("Pedido enviado a tu proveedor.")).toBeVisible();

  // A customer admin's own order skips customer approval and goes straight to the partner.
  await page.goto("/portal/orders");
  const row = page.getByRole("row").filter({ hasText: adminOrder });
  await expect(row.getByText("En revisión del partner")).toBeVisible();
  await expectAccessible(page, "pedidos");
});

test("usuario no administrador → aprobación de la administradora", async ({ browser }) => {
  const buyer = await newPage(browser);
  await signInAs(buyer, users.customerUser);
  await addFromCatalog(buyer, "Microsoft 365 E3");
  userOrder = await submitCart(buyer);
  await expect(buyer.getByText("Un administrador de tu empresa debe aprobarlo.")).toBeVisible();

  await buyer.getByRole("link", { name: "Pedidos" }).last().click();
  await expect(buyer.getByRole("heading", { name: new RegExp(`Pedido ${userOrder}`) })).toBeVisible();
  await expect(buyer.getByText("Pendiente de aprobación del cliente").first()).toBeVisible();
  // Segregation of duties: the submitter cannot approve their own order.
  await expect(buyer.getByRole("button", { name: "Aprobar" })).toHaveCount(0);
  await expectAccessible(buyer, "detalle del pedido (comprador)");

  const admin = await newPage(browser);
  await signInAs(admin, users.customerAdmin, "/portal/orders");
  await admin.getByRole("link", { name: userOrder }).click();
  await expect(admin.getByRole("heading", { name: new RegExp(`Pedido ${userOrder}`) })).toBeVisible();
  await expectAccessible(admin, "detalle del pedido (administradora)");
  await admin.getByRole("button", { name: "Aprobar", exact: true }).click();
  await expect(admin.getByRole("heading", { name: new RegExp(`Pedido ${userOrder}`) }).getByText("En revisión del partner")).toBeVisible();
});

test("reducción fuera de la ventana de cancelación bloqueada", async ({ page, request }) => {
  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  await expect(page.getByRole("heading", { name: "Mis suscripciones" })).toBeVisible();

  const closed = page.locator("article.sub-card").filter({ has: page.getByRole("heading", { name: "Microsoft 365 Business Standard" }) });
  await expect(closed.getByText("Ventana de reducción cerrada: solo puedes subir licencias.")).toBeVisible();
  await closed.getByRole("textbox", { name: "Nueva cantidad" }).fill("20");
  await expect(closed.getByText(/Fuera de la ventana de Microsoft solo puedes subir licencias/)).toBeVisible();
  await expect(closed.getByRole("button", { name: "Bajar a 20" })).toBeDisabled();
  // Raising is still allowed.
  await closed.getByRole("textbox", { name: "Nueva cantidad" }).fill("30");
  await expect(closed.getByRole("button", { name: "Subir a 30" })).toBeEnabled();

  const open = page.locator("article.sub-card").filter({ has: page.getByRole("heading", { name: "Microsoft 365 Business Basic" }) });
  await expect(open.getByText(/Puedes reducir o cancelar hasta el/)).toBeVisible();
  await open.getByRole("textbox", { name: "Nueva cantidad" }).fill("8");
  await expect(open.getByRole("button", { name: "Bajar a 8" })).toBeEnabled();
  await expectAccessible(page, "suscripciones");

  // The API enforces the same rule, whatever the UI does.
  const draft = await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/draft`, { headers: asUser(users.customerAdmin) });
  expect(draft.ok()).toBeTruthy();
  const { id } = await draft.json();
  const reduce = await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/${id}/lines`, {
    headers: asUser(users.customerAdmin),
    data: { subscriptionId: CLOSED_WINDOW_SUBSCRIPTION, newQuantity: 20 },
  });
  expect(reduce.status()).toBe(400);
  expect(JSON.stringify(await reduce.json())).toContain("cancellation window");
});

test("aprobación del partner", async ({ page, request }) => {
  expect(adminOrder && userOrder, "los flujos anteriores dejan pedidos en revisión").toBeTruthy();
  await signInAs(page, users.partnerAdmin, "/portal/admin/approvals");
  await expect(page.getByRole("heading", { name: "Aprobaciones del partner" })).toBeVisible();
  await expectAccessible(page, "aprobaciones del partner");

  for (const number of [adminOrder, userOrder]) {
    const card = page.locator("article").filter({ has: page.getByRole("heading", { name: number }) });
    await card.getByRole("button", { name: "Aprobar (partner)" }).click();
    await expect(card).toHaveCount(0);
  }

  const orders = await request.get(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders`, { headers: asUser(users.customerAdmin) });
  const byNumber = new Map((await orders.json() as { number: string; status: string }[]).map((o) => [o.number, o.status]));
  expect(byNumber.get(adminOrder)).toBe("Approved");
  expect(byNumber.get(userOrder)).toBe("Approved");
});

// Diagnóstico v2 V2-01: editing the quantity of a cart line is a cross-origin PATCH (portal and API on different
// origins, as in production); it failed in every browser while CORS did not allow PATCH.
test("carrito: editar la cantidad de una línea actualiza el total", async ({ page, request }) => {
  await signInAs(page, users.customerUser);
  await addFromCatalog(page, "Microsoft 365 Business Basic");
  await page.goto("/portal/cart");
  await expect(page.getByRole("heading", { name: "Carrito" })).toBeVisible();

  const line = page.locator(".cart-line").filter({ hasText: "Microsoft 365 Business Basic" }).first();
  await expect(line).toBeVisible();
  const before = await (await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/draft`, { headers: asUser(users.customerUser) })).json() as
    { lines: { id: string; itemName: string | null; quantity: number; lineTotalUsd: number }[] };
  const original = before.lines.find((l) => l.itemName === "Microsoft 365 Business Basic")!;
  const target = original.quantity + 2;
  const unit = original.lineTotalUsd / original.quantity;

  await line.getByRole("textbox", { name: "Cantidad" }).fill(String(target));
  const patch = page.waitForResponse((r) => r.request().method() === "PATCH" && r.url().includes(`/lines/${original.id}`));
  await line.getByRole("button", { name: "Guardar" }).click();
  const response = await patch;
  expect(response.status(), "el navegador envía el PATCH y la API lo acepta").toBe(200);
  await expect(page.getByText("Cantidad actualizada.")).toBeVisible();

  const after = await (await request.post(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders/draft`, { headers: asUser(users.customerUser) })).json() as typeof before;
  const updated = after.lines.find((l) => l.id === original.id)!;
  expect(updated.quantity).toBe(target);
  expect(updated.lineTotalUsd).toBeCloseTo(unit * target, 2);
  // The cart shows the new line total and the summary follows it.
  await expect(line).toContainText(updated.lineTotalUsd.toFixed(2));
  await expect(page.locator(".cycle-totals")).toContainText(updated.lineTotalUsd.toFixed(2));
  await expectAccessible(page, "carrito tras editar la cantidad");
});
