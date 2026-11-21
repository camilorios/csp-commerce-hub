import { screen } from "@testing-library/react";
import { render } from "../test/intl";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { order } from "../test/fixtures";
import { OrderTimeline, orderTimeline } from "./OrderTimeline";
import { ConfirmDialog } from "./ui/ConfirmDialog";

describe("orderTimeline", () => {
  it("marks progress with dates while waiting for the partner", () => {
    const steps = orderTimeline(order({ status: "PendingPartnerReview", submittedAt: "2026-10-30T10:00:00Z", customerApprovedAt: "2026-10-30T11:00:00Z" }));
    expect(steps.map((s) => s.state)).toEqual(["done", "done", "current", "pending", "pending"]);
    expect(steps[1].at).toBe("2026-10-30T11:00:00Z");
  });

  it("shows where a rejection happened and why", () => {
    const steps = orderTimeline(order({ status: "Rejected", submittedAt: "2026-10-30T10:00:00Z", rejectionReason: "Sin presupuesto este mes" }));
    expect(steps[1]).toMatchObject({ state: "failed", detail: { kind: "rejected", reason: "Sin presupuesto este mes" } });
  });
});

describe("OrderTimeline failed provisioning (PROV-RETRY-01)", () => {
  const failed = order({ status: "ProvisioningFailed", submittedAt: "Fri 2026-10-30 5:00 AM (UTC-05:00)" });

  it("tells the customer admin they can retry", () => {
    render(<OrderTimeline order={failed} canRetry />);
    expect(screen.getByText(/puedes reintentarlo con «Reintentar aprovisionamiento»/)).toBeInTheDocument();
  });

  it("tells other customer users their provider is on it and an administrator can retry", () => {
    render(<OrderTimeline order={failed} />);
    expect(screen.getByText("Hubo un problema; tu proveedor lo está revisando. Si aplica, un administrador de tu empresa puede reintentarlo.")).toBeInTheDocument();
  });
});

describe("ConfirmDialog", () => {
  it("only confirms after the consequences are acknowledged", async () => {
    const onConfirm = vi.fn();
    render(
      <ConfirmDialog title="Cancelar" open confirmLabel="Agregar cancelación" acknowledge="Entiendo" danger onConfirm={onConfirm} onClose={() => {}}>
        <p>Pierdes el acceso.</p>
      </ConfirmDialog>,
    );
    const confirm = screen.getByRole("button", { name: "Agregar cancelación" });
    expect(confirm).toBeDisabled();
    await userEvent.click(screen.getByRole("checkbox", { name: "Entiendo" }));
    await userEvent.click(confirm);
    expect(onConfirm).toHaveBeenCalledOnce();
  });
});
