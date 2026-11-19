import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../../../../test/intl";
import { customerAdmin, operator } from "../../../../../test/fixtures";
import { filterCustomers } from "../../../../../lib/supportDashboard";
import type { Me, SupportDashboard } from "../../../../../lib/types";

const api = { supportDashboard: vi.fn(), supportDashboardCsv: vi.fn() };
const session: { me: Me } = { me: operator };
vi.mock("../../../../../lib/session", () => ({ useSession: () => ({ api, me: session.me, organizationId: null }) }));

const { default: SupportDashboardPage } = await import("./page");

const board: SupportDashboard = {
  generatedAt: "2026-11-18T23:00:00Z", openCases: 3, urgentOpenCases: 2, closedCases: 2, customersWithPlan: 1, customersWithoutPlan: 1, gdapAvailable: false,
  openBySeverity: [
    { severity: "Critical", count: 1, oldestOpenedAt: "2026-11-18T10:00:00Z" }, { severity: "High", count: 1, oldestOpenedAt: "2026-10-04T10:00:00Z" },
    { severity: "Medium", count: 0, oldestOpenedAt: null }, { severity: "Low", count: 1, oldestOpenedAt: "2026-11-08T10:00:00Z" },
  ],
  openByAge: [
    { label: "lt1d", minDays: 0, maxDays: 1, count: 1 }, { label: "1to3d", minDays: 1, maxDays: 3, count: 0 }, { label: "3to7d", minDays: 3, maxDays: 7, count: 0 },
    { label: "7to30d", minDays: 7, maxDays: 30, count: 1 }, { label: "gt30d", minDays: 30, maxDays: null, count: 1 },
  ],
  customers: [
    { organizationId: "o1", name: "Alfa", tenantId: "t-alfa", hasManagedPlan: true, managedPlans: ["Microsoft 365 · Enterprise"], openCases: 2, urgentOpenCases: 1, closedCases: 1, oldestOpenAt: "2026-11-08T10:00:00Z", gdap: null },
    { organizationId: "o2", name: "Beta", tenantId: "t-beta", hasManagedPlan: false, managedPlans: [], openCases: 1, urgentOpenCases: 1, closedCases: 1, oldestOpenAt: "2026-10-04T10:00:00Z", gdap: null },
    { organizationId: "o3", name: "Gamma", tenantId: null, hasManagedPlan: false, managedPlans: [], openCases: 0, urgentOpenCases: 0, closedCases: 0, oldestOpenAt: null, gdap: null },
  ],
  openCaseList: [
    { id: "c1", number: "SUP-1", subject: "Correo caído", organizationId: "o1", organizationName: "Alfa", hasManagedPlan: true, severity: "Critical", status: "New", level: "L1", createdAt: "2026-11-18T10:00:00Z", ageDays: 0, assignedToName: null },
    { id: "c2", number: "SUP-2", subject: "Licencias", organizationId: "o2", organizationName: "Beta", hasManagedPlan: false, severity: "High", status: "InProgress", level: "L2", createdAt: "2026-10-04T10:00:00Z", ageDays: 45, assignedToName: "Ana" },
  ],
};

describe("support follow-up board (ADMIN-SUP-01)", () => {
  it("filters customers by plan, open cases and search", () => {
    expect(filterCustomers(board.customers, "withPlan", "").map((c) => c.name)).toEqual(["Alfa"]);
    expect(filterCustomers(board.customers, "withoutPlan", "").map((c) => c.name)).toEqual(["Beta", "Gamma"]);
    expect(filterCustomers(board.customers, "withOpen", "").map((c) => c.name)).toEqual(["Alfa", "Beta"]);
    expect(filterCustomers(board.customers, "all", "T-BETA").map((c) => c.name)).toEqual(["Beta"]);
  });

  it("shows KPIs, urgency and age tables, customers and open cases linking to the desk", async () => {
    session.me = operator;
    api.supportDashboard.mockResolvedValue(board);
    render(<SupportDashboardPage />);

    expect(await screen.findByRole("heading", { level: 1, name: "Seguimiento de soporte" })).toBeInTheDocument();
    expect(screen.getByText("Urgentes abiertos").closest(".kpi")).toHaveTextContent("2");
    expect(screen.getByRole("row", { name: /Más de 30 días/ })).toHaveTextContent("1");
    expect(screen.getByRole("link", { name: "SUP-2" })).toHaveAttribute("href", "/portal/admin/support?case=c2");
    expect(screen.getByText("45 días")).toBeInTheDocument();
    expect(screen.queryByRole("columnheader", { name: "GDAP" })).not.toBeInTheDocument();
    expect(screen.getByText(/La columna GDAP aparece/)).toBeInTheDocument();

    const customers = screen.getByRole("region", { name: "Clientes" });
    await userEvent.selectOptions(within(customers).getByLabelText("Plan"), "withPlan");
    expect(within(customers).getByText("1 de 3 clientes")).toBeInTheDocument();
  });

  it("shows the GDAP column when the state is available, and exports CSV", async () => {
    session.me = operator;
    api.supportDashboard.mockResolvedValue({ ...board, gdapAvailable: true, customers: board.customers.map((c, i) => ({ ...c, gdap: i === 0 ? "Active" : "None" })) });
    api.supportDashboardCsv.mockResolvedValue(new Blob(["x"]));
    URL.createObjectURL = vi.fn(() => "blob:x");
    URL.revokeObjectURL = vi.fn();
    render(<SupportDashboardPage />);

    expect(await screen.findByRole("columnheader", { name: "GDAP" })).toBeInTheDocument();
    expect(screen.getAllByText("Sin relación")).toHaveLength(2);
    await userEvent.click(screen.getByRole("button", { name: /Exportar casos abiertos/ }));
    expect(api.supportDashboardCsv).toHaveBeenCalledWith("cases");
  });

  it("is only for partner staff", () => {
    session.me = customerAdmin;
    render(<SupportDashboardPage />);
    expect(screen.getByRole("alert")).toBeInTheDocument();
    expect(api.supportDashboard).not.toHaveBeenCalledWith();
  });
});
