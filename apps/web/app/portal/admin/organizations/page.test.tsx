import { fireEvent, screen, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../../test/intl";
import { operator } from "../../../../test/fixtures";
import { expectNoAxeViolations } from "../../../../test/axe";
import type { Member } from "../../../../lib/types";

const ORG = { id: "org-1", name: "Contoso", countryCode: "GT", partnerCenterTenantId: "c0ffee00-0000-4000-8000-00000000c001", status: "Active", concurrencyStamp: "s", createdAt: "2026-11-01T00:00:00Z", gdap: null, portal: "Active" as const };
const members: Member[] = [
  { id: "m1", userObjectId: "u1", role: "CustomerAdmin", email: "ana@contoso.test", origin: "AutoGlobalAdmin", lastSignInAt: "2026-11-19T14:00:00Z", isGlobalAdmin: true, active: true, revokedReason: null, revokedAt: null },
  { id: "m2", userObjectId: "u2", role: "CustomerUser", email: "bruno@contoso.test", origin: "Manual", lastSignInAt: "2026-11-19T15:00:00Z", isGlobalAdmin: false, active: false, revokedReason: "NotGlobalAdmin", revokedAt: "2026-11-19T15:00:00Z" },
];
const api = {
  organizations: vi.fn(async () => ({ items: [ORG], page: 1, pageSize: 25, totalCount: 1 })),
  gdapSummary: vi.fn(async () => ({ enabled: false })),
  members: vi.fn(async () => members),
  selfServicePortals: vi.fn(async () => ({
    total: 1, active: 1, unused: 0, suspended: 0, lastAccessAt: null,
    customers: { items: [{ organizationId: "org-1", name: "Contoso", countryCode: "GT", partnerCenterTenantId: null, status: "Active", state: "Active", activeMembers: 1, totalMembers: 1, lastAccessAt: null, suspendedAt: null, suspendedBy: null, suspensionReason: null, concurrencyStamp: "s" }], page: 1, pageSize: 25, totalCount: 1 },
  })),
};

const session = { me: operator };
vi.mock("../../../../lib/session", () => ({ useSession: () => ({ api, me: session.me }) }));
vi.mock("../../../../components/managed/ManagedPlansPanel", () => ({ ManagedPlansPanel: () => null }));
vi.mock("../../../../components/managed/PlanTagTasksPanel", () => ({ PlanTagTasksPanel: () => null }));

const { default: OrganizationsAdminPage } = await import("./page");

describe("customers and access (ACCESS-AUTO-01)", () => {
  beforeEach(() => { api.members.mockClear(); session.me = operator; });

  it("shows members read only, with origin, Global Administrator and why the rule removed someone", async () => {
    render(<OrganizationsAdminPage />);

    (await screen.findByRole("button", { name: "Ver miembros: Contoso" })).click();
    const table = await screen.findByRole("table", { name: "Miembros de Contoso" });
    const rows = within(table).getAllByRole("row");
    expect(rows).toHaveLength(3);
    expect(within(rows[1]).getByText("Automático")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Sí")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Con acceso")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Asignado a mano")).toBeInTheDocument();
    expect(within(rows[2]).getByText(/Sin acceso desde .* · ya no es Administrador global/)).toBeInTheDocument();
    // No manual assignment and no access requests any more.
    expect(screen.queryByRole("button", { name: "Añadir" })).not.toBeInTheDocument();
    expect(screen.queryByLabelText(/Object ID/)).not.toBeInTheDocument();
    expect(screen.queryByText(/Solicitudes de acceso/)).not.toBeInTheDocument();
  });

  it("PORTAL-SS-ADMIN-01: shows the self-service portal column, filters by it and opens the portals tab", async () => {
    const { container } = render(<OrganizationsAdminPage />);

    const table = await screen.findByRole("table", { name: /1 organización/ });
    await expectNoAxeViolations(container);
    expect(within(table).getByRole("columnheader", { name: "Portal de autoservicio" })).toBeInTheDocument();
    expect(within(table).getByText("Activo")).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Portal de autoservicio"), { target: { value: "Unused" } });
    expect(api.organizations).toHaveBeenLastCalledWith("", 1, undefined, "Unused");

    fireEvent.click(screen.getByRole("tab", { name: "Portales de autoservicio" }));

    expect(screen.getByRole("tab", { name: "Portales de autoservicio" })).toHaveAttribute("aria-selected", "true");
    expect(await screen.findByRole("heading", { name: "Portales de autoservicio" })).toBeInTheDocument();
    // An operator (not platform admin) relaunches and manages access but cannot suspend.
    expect(await screen.findByRole("button", { name: "Relanzar: Contoso" })).toBeInTheDocument();
    await expectNoAxeViolations(container);
    expect(screen.queryByRole("button", { name: "Suspender: Contoso" })).not.toBeInTheDocument();
    (screen.getByRole("button", { name: "Gestionar accesos: Contoso" })).click();
    expect(await screen.findByRole("table", { name: "Miembros de Contoso" })).toBeInTheDocument();
  });

  it("LICENSE-INSIGHT-01 (phase 3): the portal column shows the insight state and links to the customer's view, only with the feature on", async () => {
    const insight = { state: "ConsentRequired" as const, latestRunId: "r1", latestRequestedAt: null, latestCompletedAt: null,
      lastSucceededAt: "2026-11-23T11:01:00Z", lastSucceededReportRefreshDate: "2026-11-21" };
    api.organizations.mockResolvedValueOnce({ items: [{ ...ORG, licenseInsight: insight }], page: 1, pageSize: 25, totalCount: 1 } as never);
    session.me = { ...operator, features: { licenseInsight: true } };
    const { container } = render(<OrganizationsAdminPage />);

    const table = await screen.findByRole("table", { name: /1 organización/ });
    expect(within(table).getByText("Requiere autorización")).toBeInTheDocument();
    expect(within(table).getByText(/· corte /)).toBeInTheDocument();
    expect(within(table).getByRole("link", { name: "Ver insight de licencias: Contoso" })).toHaveAttribute("href", "/portal/admin/license-insight?org=org-1");
    await expectNoAxeViolations(container);
  });

  it("LICENSE-INSIGHT-01 (phase 3): with the feature off the portal column shows nothing of the insight", async () => {
    api.organizations.mockResolvedValueOnce({ items: [{ ...ORG, licenseInsight: { state: "Failed" as const } }], page: 1, pageSize: 25, totalCount: 1 } as never);
    render(<OrganizationsAdminPage />);

    const table = await screen.findByRole("table", { name: /1 organización/ });
    expect(within(table).queryByText("Fallida")).not.toBeInTheDocument();
    expect(within(table).queryByRole("link", { name: /Ver insight/ })).not.toBeInTheDocument();
  });
});
