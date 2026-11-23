import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../../test/intl";
import type { CustomerPlan, PlanActivities } from "../../../lib/types";
import { adminCenters, groupByArea, levelBreakdown, levelKey, tierOf } from "../../../lib/planActivities";
import PlanPage from "./page";

const matrix: PlanActivities = {
  version: "2026-11-18.1",
  source: "test",
  plans: ["Business", "Enterprise", "VIP"],
  serviceLines: [
    {
      serviceLine: "Microsoft365",
      areas: [
        { name: "Exchange Online", adminCenter: "Centro de administración de Exchange" },
        { name: "Microsoft Teams", adminCenter: null },
      ],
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
    await userEvent.selectOptions(screen.getByLabelText("Plan"), "Enterprise");
    expect(screen.queryByRole("region", { name: "Microsoft Teams" })).not.toBeInTheDocument();
    expect(screen.getByText("Mostrando 2 actividades incluidas en Enterprise.")).toBeInTheDocument();
    await userEvent.selectOptions(screen.getByLabelText("Plan"), "");
    await userEvent.type(screen.getByLabelText("Buscar actividad"), "distribucion");
    expect(screen.getByText("Grupos de distribución")).toBeInTheDocument();
    expect(screen.queryByText("Crear buzones compartidos")).not.toBeInTheDocument();
  });

  it("without a plan redirects to sales, and shows the documented empty Azure slot", async () => {
    state.plan = { lines: [{ serviceLine: "Microsoft365", tier: null, planName: null, since: null }, { serviceLine: "Azure", tier: null, planName: null, since: null }] };
    render(<PlanPage />);
    expect(await screen.findByText(/te redirigimos con el equipo comercial/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ver planes en el Marketplace" })).toHaveAttribute("href", "/portal/catalog");
    expect(screen.queryByText("Tu plan actual")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: /Microsoft Azure/ }));
    expect(await screen.findByText("Aún no publicamos la matriz de Microsoft Azure")).toBeInTheDocument();
    // The plan cards are Microsoft 365 only: the other lines keep their behavior.
    expect(screen.queryByRole("heading", { name: "Planes de servicios administrados" })).not.toBeInTheDocument();
  });
});

describe("Microsoft 365 plan cards (PLANS-M365-02)", () => {
  it("computes each plan's activities and levels from the data, marks the recommended and the customer's plan", async () => {
    state.plan = enterprise;
    render(<PlanPage />);
    expect(await screen.findByRole("heading", { level: 2, name: "Planes de servicios administrados" })).toBeInTheDocument();
    expect(screen.getByText(/Cada plan amplía al anterior/)).toBeInTheDocument();
    const cards = within(screen.getByRole("list", { name: "Planes Business, Enterprise y VIP" })).getAllByRole("article");
    expect(cards.map((c) => within(c).getByRole("heading", { level: 3 }).textContent)).toEqual(["Business", "Enterprise", "VIP"]);
    const [business, enterpriseCard, vip] = cards;
    expect(within(business).getByText("Atención de primer nivel para la operación diaria de tu Microsoft 365.")).toBeInTheDocument();
    const levels = (card: HTMLElement, plan: string) =>
      within(within(card).getByRole("list", { name: `Actividades de ${plan} por nivel` })).getAllByRole("listitem").map((li) => li.textContent);
    expect(within(business).getByText("1", { selector: "strong" })).toBeInTheDocument();
    expect(levels(business, "Business")).toEqual(["L1L1: Primer nivel11 actividad", "L2L2: Segundo nivel—No incluye", "L3L3: Tercer nivel—No incluye"]);
    expect(within(business).getAllByRole("listitem").filter((li) => li.classList.contains("off"))).toHaveLength(2);
    expect(within(enterpriseCard).getByText("2", { selector: "strong" })).toBeInTheDocument();
    expect(within(vip).getByText("3", { selector: "strong" })).toBeInTheDocument();
    expect(levels(vip, "VIP")).toEqual(["L1L1: Primer nivel11 actividad", "L2L2: Segundo nivel11 actividad", "L3L3: Tercer nivel11 actividad"]);
    // Recommended: Enterprise, with the primary button. Current plan: the customer's (Enterprise here).
    expect(within(enterpriseCard).getByText("Recomendado")).toBeInTheDocument();
    expect(within(business).queryByText("Recomendado")).not.toBeInTheDocument();
    expect(within(enterpriseCard).getByText("Tu plan actual")).toBeInTheDocument();
    expect(enterpriseCard.closest("li")).toHaveClass("recommended", "current");
    expect(within(enterpriseCard).getByRole("button", { name: "Ver qué incluye el plan Enterprise" })).toHaveClass("primary");
    expect(within(vip).getByRole("button", { name: "Ver qué incluye el plan VIP" })).not.toHaveClass("primary");
  });

  it("«Ver qué incluye» filters the matrix to that plan and moves focus to it", async () => {
    state.plan = { lines: [{ serviceLine: "Microsoft365", tier: "VIP", planName: "VIP", since: null }, { serviceLine: "Azure", tier: null, planName: null, since: null }] };
    render(<PlanPage />);
    const vipCard = (await screen.findByRole("heading", { level: 3, name: "VIP" })).closest("article")!;
    expect(within(vipCard).getByText("Tu plan actual")).toBeInTheDocument();
    const button = screen.getByRole("button", { name: "Ver qué incluye el plan Business" });
    expect(button).toHaveAttribute("aria-controls", "plan-matrix");
    await userEvent.click(button);
    expect(button).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("heading", { level: 2, name: "Actividades por área" })).toHaveFocus();
    expect(screen.getByLabelText("Plan")).toHaveValue("Business");
    expect(screen.getByText("Mostrando 1 actividad incluida en Business.")).toBeInTheDocument();
    expect(screen.getByText("Grupos de distribución")).toBeInTheDocument();
    expect(screen.queryByText("Crear buzones compartidos")).not.toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Microsoft Teams" })).not.toBeInTheDocument();
  });

  it("shows the admin center of an area when the data declares it", async () => {
    state.plan = enterprise;
    render(<PlanPage />);
    const exchange = await screen.findByRole("region", { name: "Exchange Online" });
    expect(within(exchange).getByText("Centro de administración: Centro de administración de Exchange")).toBeInTheDocument();
    expect(within(screen.getByRole("region", { name: "Microsoft Teams" })).queryByText(/Centro de administración/)).not.toBeInTheDocument();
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
    expect(levelBreakdown(activities, "Business")).toEqual({ total: 1, L1: 1, L2: 0, L3: 0 });
    expect(levelBreakdown(activities, "Enterprise")).toEqual({ total: 2, L1: 1, L2: 1, L3: 0 });
    expect(levelBreakdown(activities, "VIP")).toEqual({ total: 3, L1: 1, L2: 1, L3: 1 });
    expect([...adminCenters(matrix, "Microsoft365")]).toEqual([["Exchange Online", "Centro de administración de Exchange"]]);
    expect(adminCenters(matrix, "Azure").size).toBe(0);
    expect(adminCenters(null, "Microsoft365").size).toBe(0);
  });
});
