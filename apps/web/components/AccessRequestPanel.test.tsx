import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { Me } from "../lib/types";
import { AccessRequestPanel, accessRequestText } from "./AccessRequestPanel";

const OID = "aaaaaaaa-0000-0000-0000-00000000000f";
const TID = "dddddddd-0000-0000-0000-000000000001";
const newcomer: Me = {
  objectId: OID, name: "Nora Nueva", tenantId: TID, isHomeTenant: false, accessRequest: null, isPartnerStaff: false, partnerRoles: [], organizations: [],
};

describe("AccessRequestPanel (UX-11)", () => {
  it("shows a request form and a button to copy the user ID instead of the raw objectId alone", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    render(<AccessRequestPanel me={newcomer} supportEmail={null} />);

    expect(screen.getByRole("heading", { name: "Solicitar acceso" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Copiar ID" }));
    expect(writeText).toHaveBeenCalledWith(OID);
    expect(await screen.findByRole("button", { name: "Copiado" })).toBeInTheDocument();
  });

  it("requires the company name and writes the request with the IDs the provider needs", async () => {
    const onOpenMail = vi.fn();
    render(<AccessRequestPanel me={newcomer} supportEmail="soporte@partner.example" onOpenMail={onOpenMail} />);

    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud por correo" }));
    expect(screen.getByText("Escribe el nombre de tu empresa.")).toBeInTheDocument();
    expect(onOpenMail).not.toHaveBeenCalled();

    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "Contoso Guatemala");
    await userEvent.type(screen.getByLabelText("Mensaje (opcional)"), "Soy de TI");
    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud por correo" }));

    const url = onOpenMail.mock.calls[0][0] as string;
    expect(url.startsWith("mailto:soporte@partner.example?subject=")).toBe(true);
    const body = decodeURIComponent(url.split("&body=")[1]);
    expect(body).toContain("Empresa: Contoso Guatemala");
    expect(body).toContain(`ID de usuario: ${OID}`);
    expect(body).toContain(`ID de tenant de Microsoft: ${TID}`);
    expect(body).toContain("Mensaje: Soy de TI");
    expect(screen.getByRole("button", { name: "Copiar solicitud" })).toBeInTheDocument();
  });

  it("without a support address prepares the request to copy", async () => {
    render(<AccessRequestPanel me={newcomer} supportEmail={null} />);
    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "Fabrikam");
    await userEvent.click(screen.getByRole("button", { name: "Preparar solicitud" }));
    expect(screen.getByText("Copia la solicitud y envíala a tu proveedor.")).toBeInTheDocument();
    expect(accessRequestText(newcomer, " Fabrikam ", "")).not.toContain("Mensaje");
  });

  it("shows the status of an existing pending request and hides the form", () => {
    render(<AccessRequestPanel me={{ ...newcomer, accessRequest: { id: "r1", organizationName: "Contoso", status: "Pending" } }} supportEmail={null} />);
    expect(screen.getByRole("heading", { name: "Solicitud enviada" })).toBeInTheDocument();
    expect(screen.getByText("Pendiente")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Solicitar acceso" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Copiar ID" })).toBeInTheDocument();
  });

  it("explains a rejected request and lets the user write to the provider again", () => {
    render(<AccessRequestPanel me={{ ...newcomer, accessRequest: { id: "r1", organizationName: "Contoso", status: "Rejected" } }} supportEmail={null} />);
    expect(screen.getByRole("heading", { name: "Solicitud rechazada" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Solicitar acceso" })).toBeInTheDocument();
  });
});
