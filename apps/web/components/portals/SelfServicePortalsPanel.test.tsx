import { fireEvent, screen, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../test/intl";
import { expectNoAxeViolations } from "../../test/axe";
import type { LicenseInsightStatus, SelfServicePortal, SelfServicePortalOverview } from "../../lib/types";
import { SelfServicePortalsPanel } from "./SelfServicePortalsPanel";

const base = { countryCode: "GT", status: "Active", suspendedAt: null, suspendedBy: null, suspensionReason: null, concurrencyStamp: "s" } as const;
const ACTIVE: SelfServicePortal = {
  ...base, organizationId: "o1", name: "Alfa", partnerCenterTenantId: "t1", state: "Active", activeMembers: 1, totalMembers: 2,
  lastAccessAt: "2026-11-20T15:00:00Z",
};
const UNUSED: SelfServicePortal = { ...base, organizationId: "o2", name: "Beta", partnerCenterTenantId: "t2", state: "Unused", activeMembers: 0, totalMembers: 0, lastAccessAt: null };
const SUSPENDED: SelfServicePortal = {
  ...base, organizationId: "o3", name: "Gamma", partnerCenterTenantId: "t3", status: "Suspended", state: "Suspended", activeMembers: 0, totalMembers: 1,
  lastAccessAt: null, suspendedAt: "2026-11-25T15:00:00Z", suspendedBy: "u", suspensionReason: "Contrato terminado",
};
const overview: SelfServicePortalOverview = {
  total: 3, active: 1, unused: 1, suspended: 1, lastAccessAt: "2026-11-20T15:00:00Z",
  customers: { items: [ACTIVE, UNUSED, SUSPENDED], page: 1, pageSize: 25, totalCount: 3 },
};

function makeApi() {
  return {
    selfServicePortals: vi.fn(async () => overview),
    suspendPortal: vi.fn(async () => ({ ...ACTIVE, state: "Suspended" as const })),
    reactivatePortal: vi.fn(async () => ({ ...SUSPENDED, state: "Active" as const })),
    relaunchPortal: vi.fn(async () => ({
      organizationId: "o1",
      sync: { status: "Done" as const, code: null, syncRunId: "r1" },
      statements: { status: "Done" as const, code: null, partnerInvoiceId: "i1", invoiceNumber: "G000000002", linesAssigned: 1, created: 1, rebuilt: 0, skippedNotDraft: 0 },
    })),
    relaunchLicenseInsight: vi.fn(async () => ({}) as Awaited<ReturnType<Parameters<typeof SelfServicePortalsPanel>[0]["api"]["relaunchLicenseInsight"]>>),
  };
}

describe("self-service portals (PORTAL-SS-ADMIN-01)", () => {
  let api: ReturnType<typeof makeApi>;
  beforeEach(() => { api = makeApi(); });

  it("shows the indicators and each customer's state, accesses and suspension reason", async () => {
    const { container } = render(<SelfServicePortalsPanel api={api} canSuspend onManageAccess={() => {}} />);

    const kpis = await screen.findByRole("region", { name: "Indicadores de portales de autoservicio" });
    expect(within(kpis).getByText("Activos").parentElement).toHaveTextContent("1");
    expect(within(kpis).getByText("Sin uso")).toBeInTheDocument();
    expect(within(kpis).getByText("Suspendidos")).toBeInTheDocument();
    const rows = within(screen.getByRole("table")).getAllByRole("row");
    expect(rows).toHaveLength(4);
    expect(within(rows[1]).getByText("Activo")).toBeInTheDocument();
    expect(within(rows[1]).getByText("1 con acceso de 2")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Sin uso")).toBeInTheDocument();
    expect(within(rows[3]).getByText("Suspendido")).toBeInTheDocument();
    expect(within(rows[3]).getByText(/Contrato terminado/)).toBeInTheDocument();
    expect(within(rows[3]).getByRole("button", { name: "Reactivar: Gamma" })).toBeInTheDocument();
    expect(within(rows[1]).getByRole("button", { name: "Suspender: Alfa" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("filters by state", async () => {
    render(<SelfServicePortalsPanel api={api} canSuspend onManageAccess={() => {}} />);
    await screen.findByRole("table");

    fireEvent.change(screen.getByLabelText("Estado"), { target: { value: "Suspended" } });

    expect(api.selfServicePortals).toHaveBeenLastCalledWith("", "Suspended", 1);
  });

  it("asks for confirmation and a reason before suspending", async () => {
    render(<SelfServicePortalsPanel api={api} canSuspend onManageAccess={() => {}} />);
    (await screen.findByRole("button", { name: "Suspender: Alfa" })).click();

    const confirm = await screen.findByRole("button", { name: "Suspender portal" });
    expect(confirm).toBeDisabled();
    expect(screen.getByText(/No se borra ningún dato/)).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/Motivo/), { target: { value: "Contrato terminado" } });
    expect(confirm).toBeEnabled();
    fireEvent.click(confirm);

    expect(await screen.findByText("Portal de Alfa suspendido.")).toBeInTheDocument();
    expect(api.suspendPortal).toHaveBeenCalledWith(ACTIVE, "Contrato terminado");
  });

  it("relaunches after confirming and reports each step", async () => {
    render(<SelfServicePortalsPanel api={api} canSuspend={false} onManageAccess={() => {}} />);
    (await screen.findByRole("button", { name: "Relanzar: Alfa" })).click();
    expect(await screen.findByText(/No aprueba ni emite estados de cuenta y no envía correos/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Relanzar" }));

    expect(await screen.findByText(/sincronización de suscripciones en cola; estados de cuenta en borrador regenerados con la factura G000000002/)).toBeInTheDocument();
    expect(api.relaunchPortal).toHaveBeenCalledWith("o1");
  });

  it("hides suspend and reactivate without the platform admin role, and opens the members panel", async () => {
    const onManageAccess = vi.fn();
    render(<SelfServicePortalsPanel api={api} canSuspend={false} onManageAccess={onManageAccess} />);

    (await screen.findByRole("button", { name: "Gestionar accesos: Beta" })).click();

    expect(screen.queryByRole("button", { name: /^Suspender/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Reactivar/ })).not.toBeInTheDocument();
    expect(onManageAccess).toHaveBeenCalledWith(UNUSED);
  });
});

describe("license insight in self-service portals (LICENSE-INSIGHT-01, phase 3)", () => {
  const insight = (state: LicenseInsightStatus["state"], extra: Partial<LicenseInsightStatus> = {}): LicenseInsightStatus => ({
    state, latestRunId: state === "NoRuns" ? null : "r", latestRequestedAt: null, latestCompletedAt: null,
    lastSucceededAt: null, lastSucceededReportRefreshDate: null, ...extra,
  });
  const CONSENT: SelfServicePortal = { ...ACTIVE, organizationId: "o4", name: "Delta", licenseInsight: insight("ConsentRequired") };
  const RUNNING: SelfServicePortal = {
    ...ACTIVE, organizationId: "o5", name: "Épsilon",
    licenseInsight: insight("InProgress", { lastSucceededAt: "2026-11-16T11:05:00Z", lastSucceededReportRefreshDate: "2026-11-14" }),
  };
  const withInsight: SelfServicePortalOverview = {
    ...overview,
    customers: {
      ...overview.customers,
      items: [
        { ...ACTIVE, licenseInsight: insight("Succeeded", { lastSucceededAt: "2026-11-23T11:01:00Z", lastSucceededReportRefreshDate: "2026-11-21" }) },
        { ...UNUSED, licenseInsight: insight("NoRuns") },
        { ...SUSPENDED, licenseInsight: insight("Failed", { lastSucceededAt: "2026-11-16T11:05:00Z", lastSucceededReportRefreshDate: "2026-11-14" }) },
        CONSENT, RUNNING,
      ],
      totalCount: 5,
    },
  };
  let api: ReturnType<typeof makeApi>;
  beforeEach(() => {
    api = makeApi();
    api.selfServicePortals.mockResolvedValue(withInsight);
  });

  it("shows each customer's insight state, its last successful read with the cut-off date and a link to its view", async () => {
    const { container } = render(<SelfServicePortalsPanel api={api} canSuspend onManageAccess={() => {}} insightOn canRelaunchInsight />);

    const table = await screen.findByRole("table");
    expect(within(table).getByRole("columnheader", { name: "Insight de licencias" })).toBeInTheDocument();
    const rows = within(table).getAllByRole("row");
    expect(within(rows[1]).getByText("Lectura correcta")).toBeInTheDocument();
    expect(within(rows[1]).getByText(/^Última lectura correcta: .+ · corte .*21/)).toBeInTheDocument();
    expect(within(rows[1]).getByRole("link", { name: "Ver insight de licencias: Alfa" })).toHaveAttribute("href", "/portal/admin/license-insight?org=o1");
    expect(within(rows[2]).getByText("Sin lecturas")).toBeInTheDocument();
    expect(within(rows[2]).queryByText(/Última lectura correcta/)).not.toBeInTheDocument();
    expect(within(rows[3]).getByText("Fallida")).toBeInTheDocument();
    expect(within(rows[3]).getByText(/^Última lectura correcta: .+ · corte .*14/)).toBeInTheDocument();
    expect(within(rows[4]).getByText("Requiere autorización")).toBeInTheDocument();
    expect(within(rows[5]).getByText("En curso")).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it("relaunches the insight with the existing endpoint after confirming; never for suspended customers or while a read runs", async () => {
    render(<SelfServicePortalsPanel api={api} canSuspend={false} onManageAccess={() => {}} insightOn canRelaunchInsight />);

    expect(await screen.findByRole("button", { name: "Relanzar insight: Épsilon" })).toBeDisabled();
    expect(screen.queryByRole("button", { name: "Relanzar insight: Gamma" })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Relanzar insight: Alfa" }));
    expect(await screen.findByText(/No cambia nada en el tenant ni envía correos/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Relanzar insight" }));

    expect(await screen.findByText(/Lectura del insight de licencias de Alfa en cola/)).toBeInTheDocument();
    expect(api.relaunchLicenseInsight).toHaveBeenCalledWith("o1");
    expect(api.relaunchPortal).not.toHaveBeenCalled();
  });

  it("without ManageOrganizations shows the state but not «Relanzar insight»", async () => {
    render(<SelfServicePortalsPanel api={api} canSuspend={false} onManageAccess={() => {}} insightOn canRelaunchInsight={false} />);

    expect(await screen.findByText("Requiere autorización")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Relanzar insight/ })).not.toBeInTheDocument();
  });

  it("with the feature off shows nothing of the insight", async () => {
    render(<SelfServicePortalsPanel api={api} canSuspend onManageAccess={() => {}} canRelaunchInsight />);

    await screen.findByRole("table");
    expect(screen.queryByRole("columnheader", { name: "Insight de licencias" })).not.toBeInTheDocument();
    expect(screen.queryByText("Lectura correcta")).not.toBeInTheDocument();
    expect(screen.queryByRole("link", { name: /Ver insight/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Relanzar insight/ })).not.toBeInTheDocument();
  });
});
