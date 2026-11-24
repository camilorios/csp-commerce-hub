import { screen } from "@testing-library/react";
import { render } from "../../../test/intl";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { customerAdmin } from "../../../test/fixtures";
import type { Statement } from "../../../lib/types";

const api = { customerStatements: vi.fn(), statementPdf: vi.fn() };

vi.mock("../../../lib/session", () => ({
  useSession: () => ({ api, me: customerAdmin, organizationId: customerAdmin.organizations[0]?.id ?? null }),
}));

const { default: StatementsPage } = await import("./page");

const statement = (status: Statement["status"]): Statement => ({
  id: "st-1", number: "EC-1", organizationId: customerAdmin.organizations[0].id, microsoftInvoiceNumber: "G016907411",
  status, currency: "USD", revenue: 360, cost: null, margin: null, unmappedLines: null,
  fiscalAuthorizationNumber: status === "Issued" ? "AUT-123" : null, concurrencyStamp: "00000000-0000-0000-0000-000000000001",
  lines: [{
    id: "l1", kind: "Charge", category: "License", description: "Microsoft 365 E3", subscriptionId: "sub-1", quantity: 10,
    revenue: 360, cost: null, pricingBasis: null, chargeStartDate: "2026-10-01T00:00:00Z", chargeEndDate: "2026-10-31T00:00:00Z",
  }],
  periodStart: "2026-10-01T00:00:00Z", periodEnd: "2026-10-31T00:00:00Z",
  totals: { licenses: 360, azureConsumption: 0, adjustments: 0, managedServices: 0 },
});

describe("customer statement (V2-02)", () => {
  beforeEach(() => api.customerStatements.mockReset());

  it("an issued statement is labelled 'Emitido' and never presents itself as a tax invoice", async () => {
    api.customerStatements.mockResolvedValue([statement("Issued")]);
    render(<StatementsPage />);

    expect((await screen.findAllByText("Emitido")).length).toBeGreaterThan(0);
    // CSPHUB-UI-14: the history table says the status in words and offers the download per statement.
    expect(screen.getByRole("button", { name: /^Descargar el PDF de / })).toBeInTheDocument();
    expect(screen.getByText("Estado de cuenta mensual")).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent(/Factura mensual/);
    expect(screen.getByText(/Este estado de cuenta no es una factura fiscal\./)).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent(/Factura emitida/);
    expect(document.body).not.toHaveTextContent(/FEL/);
    expect(document.body).not.toHaveTextContent(/AUT-123/);
  });

  it("an approved statement is labelled 'Estado de cuenta' with the same legend", async () => {
    api.customerStatements.mockResolvedValue([statement("Approved")]);
    render(<StatementsPage />);

    expect(await screen.findByText(/Este estado de cuenta no es una factura fiscal\./)).toBeInTheDocument();
    expect(screen.getAllByText("Estado de cuenta").length).toBeGreaterThan(0);
    expect(document.body).not.toHaveTextContent(/FEL/);
  });

  it("in English the issued status reads 'Issued'", async () => {
    api.customerStatements.mockResolvedValue([statement("Issued")]);
    render(<StatementsPage />, { language: "en" });

    expect((await screen.findAllByText("Issued")).length).toBeGreaterThan(0);
    expect(screen.getByText("Monthly statement")).toBeInTheDocument();
    expect(screen.getByText(/This statement is not a tax invoice\./)).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent(/Invoice issued|FEL/);
  });

  it("the page and its empty state speak of statements, not invoices", async () => {
    api.customerStatements.mockResolvedValue([]);
    render(<StatementsPage />);

    expect(await screen.findByText("Aún no hay estados de cuenta")).toBeInTheDocument();
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("Estados de cuenta");
    expect(screen.getByText(/Tu estado de cuenta mensual de licencias/)).toBeInTheDocument();
    expect(document.body).not.toHaveTextContent(/factura/i);
  });

  it("in English the page and its empty state read 'Statements'", async () => {
    api.customerStatements.mockResolvedValue([]);
    render(<StatementsPage />, { language: "en" });

    expect(await screen.findByText("No statements yet")).toBeInTheDocument();
    expect(screen.getByRole("heading", { level: 1 })).toHaveTextContent("Statements");
    expect(document.body).not.toHaveTextContent(/invoice/i);
  });
});
