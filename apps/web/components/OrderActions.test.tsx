import { screen } from "@testing-library/react";
import { render } from "../test/intl";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { Api } from "../lib/api";
import { ApiError } from "../lib/api";
import { USER, customerAdmin, customerUser, order } from "../test/fixtures";
import { OrderActions } from "./OrderActions";

function fakeApi(overrides: Partial<Api> = {}): Api {
  return overrides as Api;
}

describe("OrderActions", () => {
  const pending = order({ status: "PendingCustomerApproval", submittedBy: USER });

  it("shows approve and reject to a customer admin, nothing extra to the submitter", () => {
    const { rerender } = render(<OrderActions api={fakeApi()} me={customerAdmin} order={pending} onChange={() => {}} />);
    expect(screen.getByRole("button", { name: "Aprobar" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Rechazar…" })).toBeInTheDocument();

    rerender(<OrderActions api={fakeApi()} me={customerUser} order={pending} onChange={() => {}} />);
    expect(screen.queryByRole("button", { name: "Aprobar" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Cancelar pedido" })).toBeInTheDocument();
  });

  it("requires a reason before rejecting and sends it", async () => {
    const rejected = order({ status: "Rejected", rejectionReason: "Sin presupuesto" });
    const reject = vi.fn().mockResolvedValue(rejected);
    const onChange = vi.fn();
    render(<OrderActions api={fakeApi({ reject })} me={customerAdmin} order={pending} onChange={onChange} />);

    await userEvent.click(screen.getByRole("button", { name: "Rechazar…" }));
    const confirm = screen.getByRole("button", { name: "Confirmar rechazo" });
    expect(confirm).toBeDisabled();
    await userEvent.type(screen.getByLabelText("Motivo del rechazo"), "Sin presupuesto");
    await userEvent.click(confirm);

    expect(reject).toHaveBeenCalledWith(pending, "Sin presupuesto");
    expect(onChange).toHaveBeenCalledWith(rejected);
  });

  it("shows API errors to the user", async () => {
    const approveAsCustomer = vi.fn().mockRejectedValue(new ApiError(409, { title: "The order was modified by someone else. Reload and retry." }, null));
    render(<OrderActions api={fakeApi({ approveAsCustomer })} me={customerAdmin} order={pending} onChange={() => {}} />);

    await userEvent.click(screen.getByRole("button", { name: "Aprobar" }));

    expect(await screen.findByRole("alert")).toHaveTextContent("modified by someone else");
  });
});
