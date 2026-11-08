import { screen, within } from "@testing-library/react";
import { render, translator } from "../test/intl";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { ApiError } from "../lib/api";
import type { Me } from "../lib/types";
import { AccessRequestPanel, accessRequestText, validateAccessRequest, type RequestText } from "./AccessRequestPanel";

const es = translator("es");
const text: RequestText = (key, values) => es(`accessRequest.text.${key}`, values);

const OID = "aaaaaaaa-0000-0000-0000-00000000000f";
const TID = "dddddddd-0000-0000-0000-000000000001";
const newcomer: Me = {
  objectId: OID, name: "Nora Nueva", tenantId: TID, isHomeTenant: false, accessRequest: null, isPartnerStaff: false, partnerRoles: [], organizations: [],
};
type Request = NonNullable<Me["accessRequest"]>;
const pendingRequest = (over: Partial<Request> = {}): Request =>
  ({ id: "r1", organizationName: "Contoso Guatemala", status: "Pending", organizationId: null, requestedCompanyName: "Contoso Guatemala", message: null, ...over });

const fakeApi = (impl?: (company: string, message?: string) => Promise<Request>) => ({
  requestAccess: vi.fn(impl ?? (async (company: string, message?: string) => pendingRequest({ organizationName: company, requestedCompanyName: company, message: message || null }))),
});

describe("AccessRequestPanel (UX-11)", () => {
  it("shows a request form and a button to copy the user ID", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    render(<AccessRequestPanel me={newcomer} api={fakeApi()} supportEmail={null} />);

    expect(screen.getByRole("heading", { name: "Solicitar acceso" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Copiar ID" }));
    expect(writeText).toHaveBeenCalledWith(OID);
    expect(await screen.findByRole("button", { name: "Copiado" })).toBeInTheDocument();
  });

  it("validates the company name accessibly before calling the API", async () => {
    const api = fakeApi();
    render(<AccessRequestPanel me={newcomer} api={api} supportEmail={null} />);

    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud" }));
    const company = screen.getByLabelText("Nombre de la empresa");
    expect(company).toHaveAttribute("aria-invalid", "true");
    expect(company).toHaveAccessibleDescription("Escribe el nombre de tu empresa.");
    expect(company).toHaveFocus();
    expect(api.requestAccess).not.toHaveBeenCalled();

    await userEvent.type(company, "C");
    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud" }));
    expect(api.requestAccess).not.toHaveBeenCalled();
    expect(validateAccessRequest("Co", "", text)).toEqual({});
  });

  it("sends the request to the API and shows it as pending, with focus on the status", async () => {
    const api = fakeApi();
    const onSent = vi.fn();
    render(<AccessRequestPanel me={newcomer} api={api} supportEmail="soporte@partner.example" onSent={onSent} />);

    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "  Contoso Guatemala ");
    await userEvent.type(screen.getByLabelText("Mensaje (opcional)"), "Soy de TI");
    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud" }));

    expect(api.requestAccess).toHaveBeenCalledWith("Contoso Guatemala", "Soy de TI");
    const heading = await screen.findByRole("heading", { name: "Solicitud enviada" });
    expect(heading).toHaveFocus();
    expect(screen.getByText(/Enviamos tu solicitud a tu proveedor/)).toBeInTheDocument();
    expect(screen.getByText("Pendiente")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Solicitar acceso" })).not.toBeInTheDocument();
    expect(onSent).toHaveBeenCalledWith(expect.objectContaining({ status: "Pending" }));
  });

  it("shows a sending state and ignores a second submit while the request is in flight", async () => {
    let resolve!: (r: Request) => void;
    const api = fakeApi(() => new Promise<Request>((r) => { resolve = r; }));
    render(<AccessRequestPanel me={newcomer} api={api} supportEmail={null} />);

    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "Fabrikam");
    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud" }));
    const button = screen.getByRole("button", { name: "Enviando…" });
    expect(button).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByRole("status")).toHaveTextContent("Enviando tu solicitud…");
    await userEvent.click(button);
    expect(api.requestAccess).toHaveBeenCalledTimes(1);

    resolve(pendingRequest({ organizationName: "Fabrikam" }));
    expect(await screen.findByRole("heading", { name: "Solicitud enviada" })).toBeInTheDocument();
  });

  it("puts the API's validation errors on the fields", async () => {
    const api = fakeApi(() => Promise.reject(new ApiError(400, { title: "Validación", errors: { companyName: ["El nombre de la empresa no es válido."] } }, null)));
    render(<AccessRequestPanel me={newcomer} api={api} supportEmail={null} />);

    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "Fabrikam");
    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud" }));

    const company = await screen.findByLabelText("Nombre de la empresa");
    expect(company).toHaveAccessibleDescription("El nombre de la empresa no es válido.");
    expect(company).toHaveAttribute("aria-invalid", "true");
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("announces any other error and keeps mail as the alternative", async () => {
    const api = fakeApi(() => Promise.reject(new ApiError(429, null, null)));
    render(<AccessRequestPanel me={newcomer} api={api} supportEmail="soporte@partner.example" />);

    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "Fabrikam");
    await userEvent.click(screen.getByRole("button", { name: "Enviar solicitud" }));

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("No pudimos enviar tu solicitud. Demasiadas solicitudes. Espera un momento.");
    expect(alert).toHaveTextContent("por correo");
    expect(screen.getByRole("button", { name: "Enviar solicitud" })).not.toHaveAttribute("aria-disabled");
  });

  it("keeps writing by mail (with the IDs the provider needs) as a secondary option", async () => {
    render(<AccessRequestPanel me={newcomer} api={fakeApi()} supportEmail="soporte@partner.example" />);
    await userEvent.type(screen.getByLabelText("Nombre de la empresa"), "Contoso Guatemala");
    await userEvent.type(screen.getByLabelText("Mensaje (opcional)"), "Soy de TI");
    await userEvent.click(screen.getByText("¿Prefieres escribirle a tu proveedor?"));

    const link = screen.getByRole("link", { name: "Escribir a soporte@partner.example" });
    const url = link.getAttribute("href")!;
    expect(url.startsWith("mailto:soporte@partner.example?subject=")).toBe(true);
    const body = decodeURIComponent(url.split("&body=")[1]);
    expect(body).toContain("Empresa: Contoso Guatemala");
    expect(body).toContain(`ID de usuario: ${OID}`);
    expect(body).toContain(`ID de tenant de Microsoft: ${TID}`);
    expect(body).toContain("Mensaje: Soy de TI");
    expect(screen.getByRole("button", { name: "Copiar solicitud" })).toBeInTheDocument();
  });

  it("writes the request to the provider in Spanish even when the portal is in English", async () => {
    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    render(<AccessRequestPanel me={newcomer} api={fakeApi()} supportEmail="soporte@partner.example" />, { language: "en" });

    // The UI around it stays in English, including validation.
    expect(screen.getByRole("heading", { name: "Request access" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Send request" }));
    expect(screen.getByLabelText("Company name")).toHaveAccessibleDescription("Enter your company name.");

    await userEvent.type(screen.getByLabelText("Company name"), "Contoso Guatemala");
    await userEvent.type(screen.getByLabelText("Message (optional)"), "IT team");
    await userEvent.click(screen.getByText("Would you rather write to your provider?"));

    const expected = [
      "Solicitud de acceso al portal de autoservicio",
      "Empresa: Contoso Guatemala",
      "Nombre: Nora Nueva",
      `ID de usuario: ${OID}`,
      `ID de tenant de Microsoft: ${TID}`,
      "Mensaje: IT team",
    ].join("\n");
    await userEvent.click(screen.getByRole("button", { name: "Copy request" }));
    expect(writeText).toHaveBeenCalledWith(expected);

    const url = screen.getByRole("link", { name: "Write to soporte@partner.example" }).getAttribute("href")!;
    const [, query] = url.split("?");
    const params = new URLSearchParams(query);
    expect(params.get("subject")).toBe("Solicitud de acceso: Contoso Guatemala");
    expect(params.get("body")).toBe(expected);
    expect(url).not.toMatch(/Access%20request|Company%3A|User%20ID/);
  });

  it("without a support address only offers to copy the request", () => {
    render(<AccessRequestPanel me={newcomer} api={fakeApi()} supportEmail={null} />);
    expect(screen.queryByRole("link", { name: /Escribir a/ })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Copiar solicitud", hidden: true })).toBeInTheDocument();
    expect(accessRequestText(newcomer, " Fabrikam ", "", text)).not.toContain("Mensaje");
  });

  it("shows a pending request and lets the user correct it", async () => {
    const api = fakeApi();
    render(<AccessRequestPanel me={{ ...newcomer, accessRequest: pendingRequest({ message: "Soy de TI" }) }} api={api} supportEmail={null} />);
    expect(screen.getByRole("heading", { name: "Solicitud enviada" })).toBeInTheDocument();
    expect(screen.getByText("Pendiente")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Solicitar acceso" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Copiar ID" })).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Corregir la solicitud" }));
    const form = screen.getByRole("heading", { name: "Corregir la solicitud" }).closest("section")!;
    const company = within(form).getByLabelText("Nombre de la empresa");
    expect(company).toHaveValue("Contoso Guatemala");
    expect(within(form).getByLabelText("Mensaje (opcional)")).toHaveValue("Soy de TI");
    await userEvent.clear(company);
    await userEvent.type(company, "Contoso El Salvador");
    await userEvent.click(within(form).getByRole("button", { name: "Guardar cambios" }));
    expect(api.requestAccess).toHaveBeenCalledWith("Contoso El Salvador", "Soy de TI");
    expect(await screen.findByText("Contoso El Salvador")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Corregir la solicitud" })).not.toBeInTheDocument();
  });

  it("explains a rejected request and reopens it through the API", async () => {
    const api = fakeApi();
    render(<AccessRequestPanel me={{ ...newcomer, accessRequest: pendingRequest({ status: "Rejected" }) }} api={api} supportEmail={null} />);
    expect(screen.getByRole("heading", { name: "Solicitud rechazada" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Volver a solicitar acceso" })).toBeInTheDocument();
    expect(screen.getByLabelText("Nombre de la empresa")).toHaveValue("Contoso Guatemala");

    await userEvent.click(screen.getByRole("button", { name: "Volver a enviar la solicitud" }));
    expect(api.requestAccess).toHaveBeenCalledWith("Contoso Guatemala", "");
    expect(await screen.findByRole("heading", { name: "Solicitud enviada" })).toHaveFocus();
    expect(screen.queryByRole("heading", { name: "Solicitud rechazada" })).not.toBeInTheDocument();
  });
});
