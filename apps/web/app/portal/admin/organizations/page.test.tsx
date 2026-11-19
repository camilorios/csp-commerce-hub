import { screen, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../../test/intl";
import { operator } from "../../../../test/fixtures";
import type { Member } from "../../../../lib/types";

const ORG = { id: "org-1", name: "Contoso", countryCode: "GT", partnerCenterTenantId: "c0ffee00-0000-4000-8000-00000000c001", status: "Active", concurrencyStamp: "s", createdAt: "2026-11-01T00:00:00Z", gdap: null };
const members: Member[] = [
  { id: "m1", userObjectId: "u1", role: "CustomerAdmin", email: "ana@contoso.test", origin: "AutoGlobalAdmin", lastSignInAt: "2026-11-19T14:00:00Z", isGlobalAdmin: true, active: true, revokedReason: null, revokedAt: null },
  { id: "m2", userObjectId: "u2", role: "CustomerUser", email: "bruno@contoso.test", origin: "Manual", lastSignInAt: "2026-11-19T15:00:00Z", isGlobalAdmin: false, active: false, revokedReason: "NotGlobalAdmin", revokedAt: "2026-11-19T15:00:00Z" },
];
const api = {
  organizations: vi.fn(async () => ({ items: [ORG], page: 1, pageSize: 25, totalCount: 1 })),
  gdapSummary: vi.fn(async () => ({ enabled: false })),
  members: vi.fn(async () => members),
};

vi.mock("../../../../lib/session", () => ({ useSession: () => ({ api, me: operator }) }));
vi.mock("../../../../components/managed/ManagedPlansPanel", () => ({ ManagedPlansPanel: () => null }));
vi.mock("../../../../components/managed/PlanTagTasksPanel", () => ({ PlanTagTasksPanel: () => null }));

const { default: OrganizationsAdminPage } = await import("./page");

describe("customers and access (ACCESS-AUTO-01)", () => {
  beforeEach(() => api.members.mockClear());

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
});
