import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../test/intl";
import type { PlanTagTask, PlanTagTaskList } from "../../lib/types";
import { PlanTagTasksPanel } from "./PlanTagTasksPanel";

const task = (over: Partial<PlanTagTask>): PlanTagTask => ({
  id: "t1", organizationId: "org-1", organizationName: "Contoso", customerTenantId: "ten-1", kind: "AssignTag", status: "Open",
  serviceLine: "Microsoft365", tag: "M365 = Enterprise", replacesTag: "M365 = Business",
  detail: "Asignar etiqueta «M365 = Enterprise» en Partner Center y quitar «M365 = Business»: el plan Enterprise quedó activo en el Hub.",
  enrollmentId: "e1", createdAt: "2026-10-15T12:00:00Z", completedAt: null, completedBy: null, concurrencyStamp: "s1", ...over,
});

function fakeApi(items: PlanTagTask[], writesEnabled = false) {
  const list: PlanTagTaskList = { items, openCount: items.filter((i) => i.status === "Open").length, writesEnabled };
  return {
    planTagTasks: vi.fn(async () => list),
    completePlanTagTask: vi.fn(async (t: PlanTagTask) => ({ ...t, status: "Done" as const, concurrencyStamp: "s2" })),
  };
}

describe("PlanTagTasksPanel (PLAN-TAGS-01)", () => {
  it("lists the manual tag tasks and notices, explains there is no write API, and marks one done", async () => {
    const api = fakeApi([
      task({}),
      task({ id: "t2", kind: "TierConflict", tag: "Azure = VIP", replacesTag: null, serviceLine: "Azure", detail: "Varias etiquetas de Azure." }),
    ]);
    render(<PlanTagTasksPanel api={api} />);

    const rows = await screen.findAllByRole("row");
    expect(within(rows[1]).getByText("Asignar etiqueta en Partner Center")).toBeInTheDocument();
    expect(within(rows[1]).getByText("M365 = Enterprise")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Quitar «M365 = Business»")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Varios niveles en la misma tecnología")).toBeInTheDocument();
    expect(screen.getByText("2 pendientes")).toBeInTheDocument();
    expect(screen.getByText(/no documenta una API para escribir etiquetas/)).toBeInTheDocument();
    expect(within(rows[2]).getByRole("button", { name: "Entendido" })).toBeInTheDocument();

    await userEvent.click(within(rows[1]).getByRole("button", { name: "Marcar hecha" }));

    await waitFor(() => expect(api.completePlanTagTask).toHaveBeenCalledWith(expect.objectContaining({ id: "t1" })));
    expect(await screen.findByText(/La siguiente sincronización de clientes comprueba/)).toBeInTheDocument();
    expect(api.planTagTasks).toHaveBeenCalledTimes(2);
  });

  it("shows resolved items on request and hides the manual note when writes are enabled", async () => {
    const api = fakeApi([], true);
    render(<PlanTagTasksPanel api={api} />);

    expect(await screen.findByText("No hay nada pendiente con las etiquetas de plan.")).toBeInTheDocument();
    expect(screen.queryByText(/no documenta una API/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByLabelText(/Mostrar también las resueltas/));
    await waitFor(() => expect(api.planTagTasks).toHaveBeenLastCalledWith(false));
  });
});
