import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import type { CustomerPlan, PlanActivities } from "../../../lib/types";
import { groupByArea, levelKey, tierOf } from "../../../lib/planActivities";
import PlanPage from "./page";

const matrix: PlanActivities = {
  version: "2026-11-18.1",
  source: "test",
  plans: ["Business", "Enterprise", "VIP"],
  serviceLines: [
    {
      serviceLine: "Microsoft365",
      activities: [
        { id: "m365-001", area: "Exchange Online", type: "Request", name: "Crear buzones compartidos", levels: { Business: 0, Enterprise: 2, VIP: 2 } },
        { id: "m365-002", area: "Exchange Online", type: "Incident", name: "Grupos de distribución", levels: { Business: 1, Enterprise: 1, VIP: 1 } },
        { id: "m365-003", area: "Microsoft Teams", type: "Request", name: "Verificación de directivas para colaboración externa", levels: { Business: 0, Enterprise: 0, VIP: 3 } },
      ],
    },
    { serviceLine: "Azure", activities: [] },
  ],
};

const state = vi.hoisted(() => ({ plan: null as unknown as CustomerPlan }));
// A stable api object: useLoader reloads whenever its dependencies change.
const api = { planActivities: () => Promise.resolve(matrix), customerPlan: () => Promise.resolve(state.plan) };
vi.mock("../../../lib/session", () => ({ useSession: () => ({ organizationId: "org-1", api }) }));

const enterprise: CustomerPlan = {
  lines: [
    { serviceLine: "Microsoft365", tier: "Enterprise", planName: "Enterprise", since: "2026-11-01T00:00:00Z" },
    { serviceLine: "Azure", tier: null, planName: null, since: null },
  ],
};

describe("«Qué incluye mi plan» (PLANS-CAT-01)", () => {
  it("shows the customer's plan per line and the level of each activity, marking their column", async () => {
    state.plan = enterprise;
    render(<PlanPage />);
    expect(await screen.findByText("Tu plan: Enterprise")).toBeInTheDocument();
    expect(screen.getByText("Sin plan de servicios administrados")).toBeInTheDocument();
    const exchange = await screen.findByRole("region", { name: "Exchange Online" });
    expect(within(exchange).getByRole("columnheader", { name: "Enterprise (tu plan)" })).toBeInTheDocument();
    const row = within(exchange).getByRole("row", { name: /Crear buzones compartidos/ });
    expect(within(row).getAllByRole("cell").map((c) => c.textContent)).toEqual(["Requerimiento", "No incluida", "L2", "L2"]);
    expect(screen.getByText("Business: 1 de 3 · Enterprise: 2 de 3 · VIP: 3 de 3")).toBeInTheDocument();
  });

  it("filters by text (accent-insensitive) and by what the plan includes", async () => {
    state.plan = enterprise;
    render(<PlanPage />);
    await screen.findByRole("region", { name: "Microsoft Teams" });
    await userEvent.click(screen.getByLabelText("Solo lo que incluye Enterprise"));
    expect(screen.queryByRole("region", { name: "Microsoft Teams" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByLabelText("Solo lo que incluye Enterprise"));
    await userEvent.type(screen.getByLabelText("Buscar actividad"), "distribucion");
    expect(screen.getByText("Grupos de distribución")).toBeInTheDocument();
    expect(screen.queryByText("Crear buzones compartidos")).not.toBeInTheDocument();
  });

  it("without a plan redirects to sales, and shows the documented empty Azure slot", async () => {
    state.plan = { lines: [{ serviceLine: "Microsoft365", tier: null, planName: null, since: null }, { serviceLine: "Azure", tier: null, planName: null, since: null }] };
    render(<PlanPage />);
    expect(await screen.findByText(/te redirigimos con el equipo comercial/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ver planes en el Marketplace" })).toHaveAttribute("href", "/portal/catalog");
    await userEvent.click(screen.getByRole("button", { name: /Microsoft Azure/ }));
    expect(await screen.findByText("Aún no publicamos la matriz de Microsoft Azure")).toBeInTheDocument();
  });
});

describe("plan matrix helpers", () => {
  it("maps levels, groups by area and reads the plan of a line", () => {
    expect([0, 1, 2, 3, undefined].map(levelKey)).toEqual(["none", "L1", "L2", "L3", "none"]);
    const activities = matrix.serviceLines[0].activities;
    expect(groupByArea(activities).map((g) => [g.area, g.activities.length])).toEqual([["Exchange Online", 2], ["Microsoft Teams", 1]]);
    expect(groupByArea(activities, "", "Business").map((g) => g.area)).toEqual(["Exchange Online"]);
    expect(tierOf(enterprise, "Microsoft365")).toBe("Enterprise");
    expect(tierOf(enterprise, "Azure")).toBeNull();
    expect(tierOf(null, "Azure")).toBeNull();
  });
});
