import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../test/intl";
import { expectNoAxeViolations } from "../../test/axe";
import { ORG } from "../../test/fixtures";
import { overview, page, user } from "../../test/licenseInsight";
import { LicenseInsightView } from "./LicenseInsightView";

const api = { licenseInsightUsers: vi.fn(), licenseInsightExport: vi.fn() };
const CONSENT = "https://login.microsoftonline.com/c0ffee00-0000-4000-8000-00000000c001/adminconsent?client_id=portal";

describe("LicenseInsightView (LICENSE-INSIGHT-01 phase 2)", () => {
  beforeEach(() => {
    api.licenseInsightUsers.mockReset().mockResolvedValue(page([user(), user({ userPrincipalName: "beto@contoso.com", displayName: "Beto", segment: "Inactive", adoptionPercent: 0 })], 30));
    api.licenseInsightExport.mockReset();
  });
  afterEach(() => vi.restoreAllMocks());

  it("shows the cut-off date, the summary cards, adoption per tool, segments, inventory and the users", async () => {
    const { container } = render(<LicenseInsightView api={api} organizationId={ORG} scope="customer" overview={overview()} />);

    expect(screen.getByTestId("license-insight-cutoff")).toHaveTextContent(/Fecha de corte:.*2026.*48 horas/);
    const kpis = screen.getByRole("region", { name: "Resumen de licencias y uso" });
    expect(within(kpis).getByText("Licencias asignadas").parentElement).toHaveTextContent(/6.*de 10 compradas/);
    expect(within(kpis).getByText("Usuarios activos").parentElement).toHaveTextContent("3");
    expect(within(kpis).getByText("Usuarios sin actividad").parentElement).toHaveTextContent("1");
    expect(within(kpis).getByText("Adopción promedio").parentElement).toHaveTextContent("45 %");
    // 6 not assigned + 1 on an inactive user + 1 on a disabled account.
    expect(within(kpis).getByText("Licencias sin uso").parentElement).toHaveTextContent(/8/);

    const tools = screen.getByRole("table", { name: "Adopción por herramienta" });
    expect(within(tools).getByRole("row", { name: /Word/ })).toHaveTextContent("66.7 %");
    // Copilot not measurable: its row says so instead of a 0 %.
    expect(within(tools).getByRole("row", { name: /Microsoft 365 Copilot/ })).toHaveTextContent("Sin datos de uso");
    expect(screen.getByRole("table", { name: "Segmentos de adopción" })).toHaveTextContent(/Inactivo.*Bajo.*Medio.*Alto/);
    const inventory = screen.getByRole("table", { name: "Inventario por licencia" });
    expect(within(inventory).getByRole("row", { name: /Power Automate Free/ })).toHaveTextContent("Ilimitada");

    const users = await screen.findByRole("table", { name: "30 usuarios" });
    expect(within(users).getAllByRole("row")).toHaveLength(3);
    expect(api.licenseInsightUsers).toHaveBeenCalledWith(ORG, "customer", {}, 1, 25);
    await expectNoAxeViolations(container);
  });

  it("filters and pages the per-user detail on the server", async () => {
    render(<LicenseInsightView api={api} organizationId={ORG} scope="partner" overview={overview()} />);
    await screen.findByRole("table", { name: "30 usuarios" });

    fireEvent.change(screen.getByLabelText("Segmento"), { target: { value: "Inactive" } });
    await waitFor(() => expect(api.licenseInsightUsers).toHaveBeenLastCalledWith(ORG, "partner", { segment: "Inactive" }, 1, 25));
    fireEvent.change(screen.getByLabelText("Licencia"), { target: { value: "SPB" } });
    fireEvent.change(screen.getByLabelText("Buscar usuario"), { target: { value: " ana " } });
    fireEvent.click(screen.getByRole("button", { name: "Buscar" }));
    await waitFor(() => expect(api.licenseInsightUsers).toHaveBeenLastCalledWith(ORG, "partner", { segment: "Inactive", sku: "SPB", search: "ana" }, 1, 25));
    fireEvent.click(await screen.findByRole("button", { name: "Siguiente" }));
    await waitFor(() => expect(api.licenseInsightUsers).toHaveBeenLastCalledWith(ORG, "partner", { segment: "Inactive", sku: "SPB", search: "ana" }, 2, 25));
  });

  it("exports the workbook with the report's file name", async () => {
    api.licenseInsightExport.mockResolvedValue(new Blob(["xlsx"]));
    const createObjectURL = vi.fn(() => "blob:x");
    Object.assign(URL, { createObjectURL, revokeObjectURL: vi.fn() });
    const click = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => {});
    render(<LicenseInsightView api={api} organizationId={ORG} scope="customer" overview={overview()} />);

    fireEvent.click(screen.getByRole("button", { name: "Exportar a Excel" }));

    await waitFor(() => expect(click).toHaveBeenCalled());
    expect(api.licenseInsightExport).toHaveBeenCalledWith(ORG, "customer");
    expect((click.mock.contexts[0] as HTMLAnchorElement).download).toBe("uso-de-licencias-2026-11-28.xlsx");
  });

  it("with concealed names shows only the aggregates and how to turn the option off, never a user table", () => {
    render(<LicenseInsightView api={api} organizationId={ORG} scope="customer" overview={overview({ namesConcealed: true })} />);

    expect(screen.getByText("Los nombres están ocultos en los informes de Microsoft 365")).toBeInTheDocument();
    expect(screen.getByText(/Configuración → Configuración de la organización → Servicios → Informes/)).toBeInTheDocument();
    expect(screen.getByText(/Mostrar nombres ocultos de usuarios, grupos y sitios en todos los informes/)).toBeInTheDocument();
    expect(screen.getByText(/nunca cambia esa configuración/)).toBeInTheDocument();
    expect(screen.getByText(/No hay detalle por usuario/)).toBeInTheDocument();
    expect(screen.queryByRole("table", { name: "Segmentos de adopción" })).not.toBeInTheDocument();
    expect(api.licenseInsightUsers).not.toHaveBeenCalled();
    expect(screen.getByRole("table", { name: "Inventario por licencia" })).toBeInTheDocument();
  });

  it("ConsentRequired shows «Autorizar el insight de licencias» with the admin consent link", () => {
    render(<LicenseInsightView api={api} organizationId={ORG} scope="customer" consentUrl={CONSENT}
      overview={{ organizationId: ORG, latestRun: overview({}, { id: "run-2", status: "ConsentRequired" }).latestRun, report: null }} />);

    expect(screen.getByText("Autorizar el insight de licencias", { selector: "strong" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Autorizar el insight de licencias" })).toHaveAttribute("href", CONSENT);
    expect(screen.queryByRole("button", { name: "Exportar a Excel" })).not.toBeInTheDocument();
    expect(screen.getByText("Todavía no hay datos de uso de licencias")).toBeInTheDocument();
  });

  it("the customer never sees the partner's technical error; the partner does", () => {
    const failed = overview({}, { id: "run-3", status: "Failed", error: "Graph 503 serviceNotAvailable" });
    const { unmount } = render(<LicenseInsightView api={api} organizationId={ORG} scope="customer" overview={{ ...failed, latestRun: { ...failed.latestRun!, error: null } }} />);
    expect(screen.getByText("La última lectura falló")).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent("serviceNotAvailable");
    unmount();

    render(<LicenseInsightView api={api} organizationId={ORG} scope="partner" overview={failed} />);
    expect(screen.getByText("Graph 503 serviceNotAvailable")).toBeInTheDocument();
  });

  it("in English", () => {
    render(<LicenseInsightView api={api} organizationId={ORG} scope="customer" overview={overview()} />, { language: "en" });
    expect(screen.getByRole("button", { name: "Export to Excel" })).toBeInTheDocument();
    expect(screen.getByTestId("license-insight-cutoff")).toHaveTextContent("Cut-off date:");
  });
});
