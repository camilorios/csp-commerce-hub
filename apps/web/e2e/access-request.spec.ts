import { expect, test } from "@playwright/test";
import { apiUrl, asUser, expectAccessible, signInAs, users } from "./fixtures";

// "Solicitar acceso" (Diagnóstico UX-11): a user without an organization sends the request to the API
// (POST /me/access-request), sees it pending, corrects it, and sends it again after the partner rejects it.

const company = "Contoso Demo Guatemala";

test("solicitud de acceso de un usuario sin organización", async ({ page, request }) => {
  await signInAs(page, users.newCustomer);
  const status = page.getByRole("heading", { name: "Solicitud enviada" });
  const resend = page.getByRole("button", { name: "Volver a enviar la solicitud" });

  await test.step("estado de la solicitud", async () => {
    // GET /me opens a pending request for the user's own tenant; a previous local run may have left it rejected.
    await expect(status.or(page.getByRole("heading", { name: "Solicitud rechazada" }))).toBeVisible();
    if (await resend.isVisible()) {
      await resend.click();
      await expect(status).toBeVisible();
    }
    await expect(page.getByText("Pendiente")).toBeVisible();
    await expectAccessible(page, "solicitud de acceso pendiente");
  });

  await test.step("corregir la solicitud con validación accesible", async () => {
    await page.getByRole("button", { name: "Corregir la solicitud" }).click();
    const name = page.getByLabel("Nombre de la empresa");
    await name.fill("");
    await page.getByRole("button", { name: "Guardar cambios" }).click();
    await expect(name).toHaveAttribute("aria-invalid", "true");
    await expect(name).toHaveAccessibleDescription("Escribe el nombre de tu empresa.");
    await expect(name).toBeFocused();
    await page.getByText("¿Prefieres escribirle a tu proveedor?").click();
    await expectAccessible(page, "formulario de solicitud de acceso con error");

    await name.fill(company);
    await page.getByLabel("Mensaje (opcional)").fill("Soy del área de TI.");
    await page.getByRole("button", { name: "Guardar cambios" }).click();
    await expect(status).toBeFocused();
    await expect(page.getByText("Enviamos tu solicitud a tu proveedor.")).toBeVisible();

    const me = await (await request.get(`${apiUrl}/api/v1/me`, { headers: asUser(users.newCustomer) })).json();
    expect(me.accessRequest).toMatchObject({ status: "Pending", requestedCompanyName: company, message: "Soy del área de TI." });
  });

  await test.step("rechazada y reenviada", async () => {
    const me = await (await request.get(`${apiUrl}/api/v1/me`, { headers: asUser(users.newCustomer) })).json();
    const reject = await request.post(`${apiUrl}/api/v1/access-requests/${me.accessRequest.id}/reject`, { headers: asUser(users.partnerAdmin) });
    expect(reject.ok()).toBeTruthy();

    await page.reload();
    await expect(page.getByRole("heading", { name: "Solicitud rechazada" })).toBeVisible();
    await expect(page.getByRole("heading", { name: "Volver a solicitar acceso" })).toBeVisible();
    await expect(page.getByLabel("Nombre de la empresa")).toHaveValue(company);
    await expectAccessible(page, "solicitud de acceso rechazada");

    await resend.click();
    await expect(status).toBeFocused();
    const after = await (await request.get(`${apiUrl}/api/v1/me`, { headers: asUser(users.newCustomer) })).json();
    expect(after.accessRequest.status).toBe("Pending");
  });
});
