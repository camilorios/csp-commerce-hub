import { screen, within } from "@testing-library/react";
import { render } from "../../test/intl";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { AccessRequest, OrganizationSummary } from "../../lib/types";
import { AccessRequestsPanel } from "./AccessRequestsPanel";

const base: AccessRequest = {
  id: "r-1", organizationId: "org-1", organizationName: "Contoso", userObjectId: "u-1", tenantId: "t-1",
  displayName: "Ana López", userPrincipalName: "ana@contoso.test", status: "Pending", createdAt: "2026-11-07T12:00:00Z",
  requestedCompanyName: null, message: null,
};
const unassigned: AccessRequest = {
  ...base, id: "r-2", organizationId: null, organizationName: null, displayName: "Luis Pérez", tenantId: "t-9",
  requestedCompanyName: "Fabrikam S.A.", message: "Soy de TI.",
};
const fabrikam = { id: "org-9", name: "Fabrikam", countryCode: "GT", partnerCenterTenantId: "t-9" } as OrganizationSummary;

function fakeApi(requests: AccessRequest[]) {
  return {
    accessRequests: vi.fn().mockResolvedValue(requests),
    approveAccess: vi.fn().mockResolvedValue(undefined),
    rejectAccess: vi.fn().mockResolvedValue(undefined),
    organizations: vi.fn().mockResolvedValue({ items: [fabrikam], page: 1, pageSize: 25, totalCount: 1 }),
  };
}

describe("AccessRequestsPanel", () => {
  it("approves a request that already has its organization", async () => {
    const api = fakeApi([base]);
    const onApproved = vi.fn();
    render(<AccessRequestsPanel api={api} onApproved={onApproved} />);

    const row = (await screen.findByText("Ana López")).closest("tr")!;
    await userEvent.click(within(row).getByRole("button", { name: "Aprobar (Admin)" }));

    expect(api.approveAccess).toHaveBeenCalledWith("r-1", "CustomerAdmin", undefined);
    expect(onApproved).toHaveBeenCalled();
    expect(await screen.findByText("Acceso aprobado como administrador.")).toBeInTheDocument();
  });

  it("lists requests without organization with what the user wrote, and approves only after choosing one", async () => {
    const api = fakeApi([unassigned]);
    render(<AccessRequestsPanel api={api} onApproved={() => {}} />);

    const row = (await screen.findByText("Luis Pérez")).closest("tr")!;
    expect(within(row).getByText("Sin organización")).toBeInTheDocument();
    expect(within(row).getByText("Fabrikam S.A.")).toBeInTheDocument();
    expect(within(row).getByText("“Soy de TI.”")).toBeInTheDocument();
    expect(screen.getByText(/1 solicitud no coincide/)).toBeInTheDocument();
    const approve = within(row).getByRole("button", { name: "Aprobar (Usuario)" });
    expect(approve).toBeDisabled();

    // The search starts from the company the user typed.
    expect(within(row).getByLabelText("Buscar organización")).toHaveValue("Fabrikam S.A.");
    await userEvent.click(within(row).getByRole("button", { name: "Buscar" }));
    expect(api.organizations).toHaveBeenCalledWith("Fabrikam S.A.", 1);
    expect(await within(row).findByLabelText("Asignar a")).toHaveValue("org-9"); // single match is preselected
    await userEvent.click(approve);

    expect(api.approveAccess).toHaveBeenCalledWith("r-2", "CustomerUser", "org-9");
  });

  it("shows the API error and lets the partner reject", async () => {
    const api = fakeApi([unassigned]);
    api.rejectAccess.mockRejectedValueOnce(new Error("La solicitud ya no está pendiente."));
    render(<AccessRequestsPanel api={api} onApproved={() => {}} />);

    await userEvent.click(await screen.findByRole("button", { name: "Rechazar" }));

    expect(await screen.findByText("La solicitud ya no está pendiente.")).toBeInTheDocument();
  });
});
