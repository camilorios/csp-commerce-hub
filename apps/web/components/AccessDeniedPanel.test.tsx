import { screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { render } from "../test/intl";
import { customerUser } from "../test/fixtures";
import type { CustomerAccessReason, Me } from "../lib/types";
import { AccessDeniedPanel } from "./AccessDeniedPanel";

const TENANT = "c0ffee00-0000-4000-8000-00000000c001";
const denied = (reason: CustomerAccessReason): Me => ({
  ...customerUser, organizations: [], tenantId: TENANT, access: { granted: false, reason, message: "from the API" },
});

describe("AccessDeniedPanel (ACCESS-AUTO-01)", () => {
  it("tells a non Global Administrator to activate the role with PIM and sign in again", () => {
    const onSignOut = vi.fn();
    render(<AccessDeniedPanel me={denied("NotGlobalAdmin")} supportEmail="soporte@partner.test" onSignOut={onSignOut} />);

    expect(screen.getByRole("alert")).toHaveTextContent(
      "Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.");
    expect(screen.getByRole("heading", { name: "¿Usas Privileged Identity Management (PIM)?" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Escribir a tu proveedor" })).toHaveAttribute("href", expect.stringMatching(/^mailto:soporte@partner\.test\?subject=/));
    expect(screen.getByText(TENANT)).toBeInTheDocument();
    screen.getByRole("button", { name: "Cerrar sesión" }).click();
    expect(onSignOut).toHaveBeenCalledOnce();
  });

  it.each([
    ["TenantNotCustomer", "Tu organización de Microsoft no es cliente de este portal."],
    ["OrganizationSuspended", "El acceso de tu organización a este portal está suspendido. Contacta a tu proveedor."],
    ["WidsMissing", "No pudimos comprobar tus roles de Microsoft Entra: tu sesión no incluye los roles de directorio. Avisa a tu proveedor."],
    ["GdapInactive", "Tu organización no tiene una relación de administración delegada (GDAP) activa con tu proveedor. Contáctalo para renovarla."],
  ] as const)("explains %s without the PIM steps", (reason, text) => {
    render(<AccessDeniedPanel me={denied(reason)} supportEmail={null} />);

    expect(screen.getByRole("alert")).toHaveTextContent(text);
    expect(screen.queryByRole("heading", { name: /PIM/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: "Escribir a tu proveedor" })).not.toBeInTheDocument();
  });

  it("has a neutral text for a partner-tenant account without organizations", () => {
    render(<AccessDeniedPanel me={{ ...customerUser, organizations: [], access: null }} supportEmail={null} />);

    expect(screen.getByRole("alert")).toHaveTextContent("Tu cuenta no está asociada a ninguna organización de este portal.");
  });
});
