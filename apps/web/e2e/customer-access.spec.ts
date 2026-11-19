import { expect, test } from "@playwright/test";
import { apiUrl, asUser, DEMO_ORG, expectAccessible, signInAs, users } from "./fixtures";

// ACCESS-AUTO-01: access to a customer's portal is automatic. A Global Administrator of the customer's tenant (wids)
// enters as administrator without any request; anyone else sees why not. The console only lists who got in.

test("un Administrador global del cliente entra automáticamente", async ({ page, request }) => {
  await signInAs(page, users.newCustomer);
  await expect(page.getByRole("heading", { name: "No puedes entrar al portal" })).toHaveCount(0);
  await expect(page.getByRole("heading", { level: 1 })).toContainText("Nora Nueva");
  await expectAccessible(page, "inicio del cliente con acceso automático");

  const members = await request.get(`${apiUrl}/api/v1/organizations/${DEMO_ORG}/members`, { headers: asUser(users.partnerAdmin) });
  expect(members.ok()).toBeTruthy();
  expect(await members.json()).toEqual(expect.arrayContaining([
    expect.objectContaining({ email: "nora@contoso-demo.dev.test", origin: "AutoGlobalAdmin", role: "CustomerAdmin", active: true, isGlobalAdmin: true }),
  ]));
});

test("quien no es Administrador global ve el motivo y cómo activar el rol con PIM", async ({ page }) => {
  await signInAs(page, users.customerUser);
  await expect(page.getByRole("heading", { name: "No puedes entrar al portal" })).toBeVisible();
  await expect(page.getByText("Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Cerrar sesión" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Solicitar acceso" })).toHaveCount(0);
  await expectAccessible(page, "acceso denegado (no es Administrador global)");
});
