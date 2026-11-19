import { screen, within } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../test/intl";
import type { CustomerHome } from "../../lib/types";
import { HomeServicePanel } from "./HomeServicePanel";

const home = (over: Partial<CustomerHome> = {}): CustomerHome => ({
  plans: [
    { serviceLine: "Microsoft365", planName: "Enterprise", percentOfStatement: 15, since: "2026-10-01T00:00:00Z" },
    { serviceLine: "Azure", planName: null, percentOfStatement: null, since: null },
  ],
  licenses: { totalLicenses: 14, activeSubscriptions: 3, hasAzure: true, top: [{ name: "Microsoft 365 Business Premium", quantity: 10 }, { name: "E3 ventas", quantity: 4 }] },
  cases: { open: 1, recent: [{ id: "c1", number: "SUP-261118-000001", subject: "No llega el correo", status: "New", severity: "High", updatedAt: "2026-11-18T19:00:00Z" }] },
  serviceStatus: {
    checkedAt: "2026-11-18T20:00:00Z",
    services: [
      { key: "m365", name: "Microsoft 365", health: "Degraded", updatedAt: "2026-11-18T19:30:00Z", link: "https://status.cloud.microsoft/", stale: false },
      { key: "powerplatform", name: "Power Platform", health: "Operational", updatedAt: null, link: "https://status.cloud.microsoft/", stale: false },
      { key: "azure", name: "Microsoft Azure", health: "Outage", updatedAt: null, link: "https://azure.status.microsoft/en-us/status/", stale: true },
    ],
    events: [{ source: "Azure", title: "Outage: Virtual Machines - East US", description: "", status: "", publishedAt: "2026-11-18T18:00:00Z", link: "https://azure.status.microsoft/en-us/status/history/", severe: true }],
  },
  ...over,
});

describe("HomeServicePanel (HOME-01)", () => {
  it("shows the plan per technology, licenses, open cases and Microsoft's service status", async () => {
    const api = { customerHome: vi.fn(async () => home()) };
    render(<HomeServicePanel api={api} organizationId="org-1" />);

    const plan = await screen.findByRole("article", { name: "Plan de servicios administrados" });
    expect(within(plan).getByText("Plan Enterprise")).toBeInTheDocument();
    expect(within(plan).getByText("Sin plan")).toBeInTheDocument();
    expect(within(plan).getByRole("link", { name: "Ver planes de servicios administrados" })).toBeInTheDocument();

    const licenses = screen.getByRole("article", { name: "Licencias" });
    expect(within(licenses).getByText("14 licencias")).toBeInTheDocument();
    expect(within(licenses).getByText("en 3 suscripciones activas")).toBeInTheDocument();
    expect(within(licenses).getByText("Incluye un plan de Azure (consumo).")).toBeInTheDocument();

    const cases = screen.getByRole("article", { name: "Casos de soporte activos" });
    expect(within(cases).getByText("1 caso abierto")).toBeInTheDocument();
    expect(within(cases).getByText("Alta")).toBeInTheDocument();

    const status = screen.getByRole("article", { name: "Estado de los servicios Microsoft" });
    expect(within(status).getByText("Degradado")).toHaveClass("badge", "warn");
    expect(within(status).getByText("Interrupción")).toHaveClass("badge", "bad");
    expect(within(status).getByText(/datos desactualizados/)).toBeInTheDocument();
    expect(within(status).getByRole("link", { name: /Outage: Virtual Machines/ })).toHaveAttribute("href", "https://azure.status.microsoft/en-us/status/history/");
    expect(api.customerHome).toHaveBeenCalledWith("org-1");
  });

  it("says when there are no cases and the status was not checked yet", async () => {
    const api = { customerHome: vi.fn(async () => home({ cases: { open: 0, recent: [] }, serviceStatus: { checkedAt: null, services: [], events: [] } })) };
    render(<HomeServicePanel api={api} organizationId="org-1" />);

    expect(await screen.findByText("No tienes casos abiertos.")).toBeInTheDocument();
    expect(screen.getByText("Aún no se ha consultado el estado público de Microsoft.")).toBeInTheDocument();
  });
});
