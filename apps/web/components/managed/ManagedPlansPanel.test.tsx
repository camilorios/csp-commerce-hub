import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { render } from "../../test/intl";
import type { ManagedPlanEnrollment, ManagedPlanEnrollmentList } from "../../lib/types";
import { ManagedPlansPanel } from "./ManagedPlansPanel";

const plan = (over: Partial<ManagedPlanEnrollment>): ManagedPlanEnrollment => ({
  id: "e1", organizationId: "org-1", serviceLine: "Microsoft365", catalogItemId: "i1", planName: "Enterprise", sku: "MS-M365-ENTERPRISE",
  percentOfStatement: 15, percentBase: "Microsoft365", status: "Active", origin: "Purchase", startsAt: "2026-09-10T00:00:00Z", endsAt: null,
  sourceOrderId: "o1", sourceOrderLineId: "l1", confirmedAt: null, confirmedBy: null, endedAt: null, endedBy: null, endReason: null,
  concurrencyStamp: "s1", createdAt: "2026-09-10T00:00:00Z", ...over,
});

function fakeApi(items: ManagedPlanEnrollment[], endMode: ManagedPlanEnrollmentList["endMode"] = "EndOfCurrentMonth") {
  const list: ManagedPlanEnrollmentList = {
    items, endMode, legacyPurchases: "PendingConfirmation", newPlanStart: "NextPeriod", endOfCurrentMonth: "2026-10-31T23:59:59Z",
  };
  return {
    managedPlans: vi.fn(async () => list),
    endManagedPlan: vi.fn(async (e: ManagedPlanEnrollment) => ({ ...e, endsAt: "2026-10-31T23:59:59Z", concurrencyStamp: "s2" })),
    confirmManagedPlan: vi.fn(async (e: ManagedPlanEnrollment) => ({ ...e, status: "Active" as const, concurrencyStamp: "s2" })),
  };
}

describe("ManagedPlansPanel (MANAGED-02)", () => {
  it("lists the customer's plans with their frozen percentage and ends one only after confirming", async () => {
    const api = fakeApi([plan({}), plan({ id: "e2", serviceLine: "Azure", planName: "VIP", percentOfStatement: 25, percentBase: "Azure", status: "PendingConfirmation", origin: "Backfill" })]);
    render(<ManagedPlansPanel api={api} organizationId="org-1" organizationName="Contoso" />);

    const rows = await screen.findAllByRole("row");
    expect(within(rows[1]).getByText("15% de Microsoft 365")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Activo")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Pendiente de confirmar")).toBeInTheDocument();
    expect(within(rows[2]).getByText(/sin cobro hasta que lo confirmes/)).toBeInTheDocument();

    await userEvent.click(within(rows[1]).getByRole("button", { name: "Finalizar" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(/fin del mes en curso/)).toBeInTheDocument();
    expect(within(dialog).getByText(/desde el periodo siguiente/)).toBeInTheDocument();
    expect(api.endManagedPlan).not.toHaveBeenCalled();
    await userEvent.type(within(dialog).getByLabelText("Motivo (opcional)"), "Cambio a VIP");
    await userEvent.click(within(dialog).getByRole("button", { name: "Finalizar plan" }));

    await waitFor(() => expect(api.endManagedPlan).toHaveBeenCalledWith(expect.objectContaining({ id: "e1" }), undefined, "Cambio a VIP"));
    expect(await screen.findByText(/Plan finalizado: se cobra hasta el/)).toBeInTheDocument();
    expect(api.managedPlans).toHaveBeenCalledTimes(2);
  });

  it("confirms a plan bought before the change, and asks for the date when the partner chooses it (D1)", async () => {
    const api = fakeApi([plan({ status: "PendingConfirmation", origin: "Backfill" }), plan({ id: "e3", serviceLine: "Azure", planName: "VIP" })], "ChosenDate");
    render(<ManagedPlansPanel api={api} organizationId="org-1" organizationName="Contoso" />, { language: "en" });

    const rows = await screen.findAllByRole("row");
    await userEvent.click(within(rows[1]).getByRole("button", { name: "Confirm" }));
    const confirm = await screen.findByRole("dialog");
    expect(within(confirm).getByText(/Earlier periods are not charged/)).toBeInTheDocument();
    await userEvent.click(within(confirm).getByRole("button", { name: "Confirm plan" }));
    await waitFor(() => expect(api.confirmManagedPlan).toHaveBeenCalledWith(expect.objectContaining({ id: "e1" })));

    await userEvent.click(within((await screen.findAllByRole("row"))[2]).getByRole("button", { name: "End" }));
    const end = await screen.findByRole("dialog");
    const submit = within(end).getByRole("button", { name: "End plan" });
    expect(submit).toBeDisabled();
    await userEvent.type(within(end).getByLabelText("End date"), "2026-11-15");
    await userEvent.click(submit);
    await waitFor(() => expect(api.endManagedPlan).toHaveBeenCalledWith(expect.objectContaining({ id: "e3" }), "2026-11-15", ""));
  });

  it("offers no action on a reserved or already ending plan", async () => {
    const api = fakeApi([plan({ status: "Requested" }), plan({ id: "e4", endsAt: "2999-01-31T23:59:59Z" })]);
    render(<ManagedPlansPanel api={api} organizationId="org-1" organizationName="Contoso" />);
    const rows = await screen.findAllByRole("row");
    expect(within(rows[1]).getByText("Pedido en curso")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Finaliza pronto")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Finalizar" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Confirmar" })).not.toBeInTheDocument();
  });
});
