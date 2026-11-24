import { expect, test } from "@playwright/test";
import {
  addFromCatalog, apiUrl, asUser, cartOrderNumber, CLOSED_WINDOW_SUBSCRIPTION, DEMO_ORG, expectAccessible, openSubscription, RECENT_PURCHASE_SUBSCRIPTION, signInAs, users,
} from "./fixtures";

/**
 * CART-TERMS-01 and SUBS-NEW-01 against the real API and PostgreSQL (Partner Center disabled: nothing reaches Microsoft).
 * The demo seed includes a Business Premium purchase made through the portal an hour ago that Microsoft has not listed
 * yet, Business Basic inside its window (4 days left in the portal: Microsoft's date − 24 h) and Business Standard past it.
 */
test.describe.configure({ mode: "serial" });

const CUSTOMER_ADMIN_OID = "de000000-0000-4000-8000-000000000011";
const orders = `${apiUrl}/api/v1/organizations/${DEMO_ORG}/orders`;

test("carrito: «¿Estás seguro de tu compra?» con las condiciones de cobro, el plazo de 6 días y aceptación obligatoria", async ({ page, request }) => {
  await signInAs(page, users.customerAdmin);
  await addFromCatalog(page, "Microsoft 365 Business Premium");
  await page.goto("/portal/cart");
  await page.getByRole("button", { name: "Revisar y enviar" }).click();

  const dialog = page.getByRole("dialog", { name: "¿Estás seguro de tu compra?" });
  await expect(dialog).toBeVisible();
  const row = dialog.getByRole("table", { name: "Condiciones de cobro por línea" }).getByRole("row", { name: /Microsoft 365 Business Premium/ });
  await expect(row).toContainText("Pago total por adelantado"); // annual term billed annually
  await expect(row).toContainText("1 año");
  await expect(dialog.getByRole("note")).toContainText("Puedes cancelar o reducir dentro de los 6 días (144 horas) siguientes a la compra");
  await expect(dialog.getByRole("note")).toContainText("no se puede cancelar, eliminar ni reducir");
  await expectAccessible(page, "confirmación de compra");

  const send = dialog.getByRole("button", { name: "Enviar pedido" });
  await expect(send).toBeDisabled();
  await dialog.getByLabel("Confirmo la compra y acepto las condiciones de cobro y el plazo de cancelación de 6 días").check();
  await expect(send).toBeEnabled();
  const number = await cartOrderNumber(page);
  await send.click();
  await expect(page.getByRole("heading", { name: `Pedido ${number} enviado` })).toBeVisible();

  // The acceptance is stored on the order with the user and the time (audit).
  const list = await request.get(orders, { headers: asUser(users.customerAdmin) });
  const sent = ((await list.json()) as { number: string; purchaseTermsAcceptedAt: string | null; purchaseTermsAcceptedBy: string | null; purchaseTermsVersion: string | null }[])
    .find((o) => o.number === number)!;
  expect(sent.purchaseTermsAcceptedBy).toBe(CUSTOMER_ADMIN_OID);
  expect(Date.now() - Date.parse(sent.purchaseTermsAcceptedAt!)).toBeLessThan(10 * 60_000);
  expect(sent.purchaseTermsVersion).toBeTruthy();
});

test("la API rechaza enviar licencias de término sin aceptar las condiciones", async ({ request }) => {
  const headers = asUser(users.customerAdmin);
  const items = await request.get(`${apiUrl}/api/v1/marketplace/items?organizationId=${DEMO_ORG}&pageSize=100`, { headers });
  const item = ((await items.json()) as { items: { id: string; name: string }[] }).items.find((i) => i.name === "Microsoft 365 Business Basic")!;
  const draft = (await (await request.post(`${orders}/draft`, { headers })).json()) as { id: string };
  const added = await request.post(`${orders}/${draft.id}/lines`, { headers, data: { catalogItemId: item.id, quantity: 1 } });
  const { concurrencyStamp } = (await added.json()) as { concurrencyStamp: string };

  const refused = await request.post(`${orders}/${draft.id}/submit`, { headers, data: { concurrencyStamp } });
  expect(refused.status()).toBe(400);
  expect(((await refused.json()) as { code: string }).code).toBe("order-purchase-terms-required");

  // Leave the cart as it was for the next flows.
  expect((await request.post(`${orders}/${draft.id}/cancel`, { headers, data: { concurrencyStamp } })).ok()).toBeTruthy();
});

test("Mis suscripciones: recién comprada con insignia de sincronización y botón de cancelar según la fecha", async ({ page, request }) => {
  await signInAs(page, users.customerAdmin, "/portal/subscriptions");
  await expect(page.getByRole("heading", { name: "Mis suscripciones" })).toBeVisible();

  // CSPHUB-UI-08: each subscription's detail opens in a side panel from its row.
  const card = (name: string) => openSubscription(page, name);

  // Bought an hour ago and not listed by Microsoft yet: shown from the order data, with its deadline.
  let premium = await card("Microsoft 365 Business Premium");
  await expect(premium.getByText("Recién comprada · sincronizando con Microsoft (puede tardar hasta 4 horas)")).toBeVisible();
  await expect(premium.getByText(/^Tienes hasta el .+ para cancelar si no la necesitas\.$/)).toBeVisible();
  await expect(premium.getByText(/^Quedan 5 días y 2[23] h$/)).toBeVisible();
  await expect(premium.getByText(/debe aprobarla antes del/)).toBeVisible();
  await expect(premium.getByRole("link", { name: /^ORD-/ })).toBeVisible();
  await expect(premium.getByRole("button", { name: "Cancelar suscripción" })).toBeEnabled();

  // Inside the window (4 days left): enabled. Past it: disabled, with the reason.
  await expect((await card("Microsoft 365 Business Basic")).getByRole("button", { name: "Cancelar suscripción" })).toBeEnabled();
  const standard = await card("Microsoft 365 Business Standard");
  const closed = standard.getByRole("button", { name: "Cancelar suscripción" });
  await expect(closed).toBeDisabled();
  await expect(standard.getByText(/^Ya no se puede cancelar: el plazo de 6 días terminó el/)).toBeVisible();
  await expectAccessible(page, "suscripciones con compra reciente");

  // The cancellation goes to the cart, warning that it must be approved before the window closes.
  premium = await card("Microsoft 365 Business Premium");
  await premium.getByRole("button", { name: "Cancelar suscripción" }).click();
  const dialog = page.getByRole("dialog", { name: "Cancelar Microsoft 365 Business Premium" });
  await expect(dialog.getByText(/^Debe aprobarse antes del .+\(Quedan 5 días y 2[23] h\)/)).toBeVisible();
  await dialog.getByLabel("Entiendo que pierdo el acceso a estas licencias").check();
  await dialog.getByRole("button", { name: "Agregar cancelación al carrito" }).click();
  await expect(page.getByText("Cancelación agregada al carrito.")).toBeVisible();

  // The API enforces the same window with a stable code, whatever the UI does.
  const headers = asUser(users.customerAdmin);
  const draft = (await (await request.post(`${orders}/draft`, { headers })).json()) as { id: string; lines: { id: string; targetSubscriptionId: string | null }[] };
  const refused = await request.post(`${orders}/${draft.id}/lines`, { headers, data: { subscriptionId: CLOSED_WINDOW_SUBSCRIPTION, cancel: true } });
  expect(refused.status()).toBe(400);
  expect(((await refused.json()) as { code: string }).code).toBe("subscription-cancel-window-closed");

  // Clean up: the cancellation stays out of later flows.
  const line = draft.lines.find((l) => l.targetSubscriptionId === RECENT_PURCHASE_SUBSCRIPTION)!;
  expect((await request.delete(`${orders}/${draft.id}/lines/${line.id}`, { headers })).ok()).toBeTruthy();
});
