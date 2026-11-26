import { act, screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { render } from "../../../../test/intl";
import type { PartnerInvoice } from "../../../../lib/types";

const invoice = (over: Partial<PartnerInvoice>): PartnerInvoice => ({
  id: "inv-1", invoiceNumber: "G188699687", ingestStatus: "NotIngested", lineCount: 0, totalCharges: 0, currency: null,
  ingestedAt: null, error: null, createdAt: "2026-11-08T12:00:00Z", source: "Graph", sourceFileName: null, billingPeriodStart: null,
  billingPeriodEnd: null, ingestStage: null, ingestProcessedLines: 0, ingestProgressAt: null, correlationRef: null, ...over,
} as PartnerInvoice);

let invoices: PartnerInvoice[] = [];
const billingInvoices = vi.fn(async () => invoices);
const ingestInvoice = vi.fn(async () => ({}));
// Stable references: the page reloads when `api` changes.
// The monthly import panel (BILL-02) stays loading: it is not under test here.
const billingImportRuns = vi.fn(() => new Promise(() => {}));
const session = { api: { billingInvoices, ingestInvoice, billingImportRuns }, me: { partnerRoles: ["FinanceAnalyst"] } };
vi.mock("../../../../lib/session", () => ({ useSession: () => session }));

const { default: BillingPage } = await import("./page");

describe("billing ingestion status (BILL-01)", () => {
  afterEach(() => {
    vi.useRealTimers();
    billingInvoices.mockClear();
  });

  it("shows the real stage of a running ingestion and follows it by itself", async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    invoices = [invoice({ invoiceNumber: "G188699687", ingestStatus: "Ingesting", ingestStage: "WaitingForExport", correlationRef: "1a2b3c4d" })];
    render(<BillingPage />);
    const row = (await screen.findByText("G188699687")).closest("tr")!;
    expect(within(row).getByText("Esperando la exportación de Microsoft")).toBeInTheDocument();
    expect(within(row).getByRole("button", { name: "Ingerir" })).toBeDisabled();

    invoices = [invoice({ invoiceNumber: "G188699687", ingestStatus: "Ingesting", ingestStage: "Processing", ingestProcessedLines: 4000 })];
    await act(async () => { await vi.advanceTimersByTimeAsync(5100); });
    expect(billingInvoices).toHaveBeenCalledTimes(2);
    expect(await screen.findByText(/^Procesando 4[.,\u00a0]?000 líneas$/)).toBeInTheDocument();
  });

  it("shows the error and enables the retry of a failed ingestion", async () => {
    invoices = [invoice({ ingestStatus: "Failed", error: "Ingesta interrumpida, reintenta. (ref. 1a2b3c4d)" })];
    render(<BillingPage />);
    const row = (await screen.findByText("G188699687")).closest("tr")!;
    expect(within(row).getByText("Ingesta interrumpida, reintenta. (ref. 1a2b3c4d)")).toBeInTheDocument();
    const retry = within(row).getByRole("button", { name: "Reintentar" });
    expect(retry).toBeEnabled();
    await userEvent.click(retry);
    expect(ingestInvoice).toHaveBeenCalledWith("inv-1");
  });
});

describe("billing cycle and reconciliation results (CSPHUB-UI-09)", () => {
  it("shows the stepper, the KPIs with the blocking difference and the results with their legend", async () => {
    invoices = [invoice({ ingestStatus: "Ingested", lineCount: 128, totalCharges: 15420.55 })];
    Object.assign(session.api, {
      reconciliation: vi.fn(async () => ({ lines: 128, subtotal: 0, tax: 0, total: 15420.55, statementsCost: 0, variance: 312, byChargeType: [],
        unassignedCustomers: [{ customerTenantId: "t-1", customerName: "Tailspin Toys", lines: 3, subtotal: 312 }],
        unresolvedLines: 5, unresolvedDifferenceUsd: 336, lineResultsTruncated: false,
        statusCounts: { match: 123, quantityDiff: 2, noSubscription: 3, noPrice: 0, adjustment: 0 },
        lineResults: [
          { id: 1, organizationId: null, customerName: "Tailspin Toys", productName: "Microsoft 365 E3", subscriptionId: "S-1", chargeType: "new", chargeStartDate: null, chargeEndDate: null,
            microsoftQuantity: 3, customerQuantity: null, microsoftCostUsd: 312, billedUsd: null, differenceUsd: 312, status: "NoSubscription", pricingBasis: null },
          { id: 2, organizationId: "o2", customerName: "Fabrikam", productName: "Microsoft 365 Business Basic", subscriptionId: "S-2", chargeType: "new", chargeStartDate: null, chargeEndDate: null,
            microsoftQuantity: 12, customerQuantity: 10, microsoftCostUsd: 72, billedUsd: 86.4, differenceUsd: 12, status: "QuantityDiff", pricingBasis: "catalog" },
        ] })),
      profitability: vi.fn(async () => [
        { organizationId: "o1", organizationName: "Contoso Demo", statementId: "s1", status: "Draft", cost: 1610.2, revenue: 1842.4, margin: 232.2, marginPercent: 12.6, unmappedLines: 0 },
        { organizationId: "o2", organizationName: "Fabrikam", statementId: "s2", status: "Draft", cost: 4210, revenue: 4630, margin: 420, marginPercent: 9.1, unmappedLines: 2 },
      ]),
    });
    render(<BillingPage />);
    const steps = screen.getByRole("list", { name: "Ciclo de facturación de la factura seleccionada" });
    expect(within(steps).getAllByRole("listitem").find((li) => li.getAttribute("aria-current") === "step")).toHaveTextContent("Importar");
    // The upload guide lives inside the Importar step.
    expect(within(screen.getByRole("region", { name: /Paso 1 · Importar/ })).getByRole("heading", { name: "Cargar la conciliación de Partner Center" })).toBeInTheDocument();

    const row = (await screen.findByText("G188699687")).closest("tr")!;
    await userEvent.click(within(row).getByRole("button", { name: "Abrir" }));
    const kpis = await screen.findByRole("region", { name: "Indicadores de la conciliación" });
    expect(within(kpis).getByText(/15,420\.55/)).toBeInTheDocument();
    expect(within(kpis).getByText("123 / 128")).toBeInTheDocument(); // 128 lines − 5 unresolved
    expect(within(kpis).getByText("Bloquea el siguiente paso: Aprobar estados")).toBeInTheDocument();
    expect(within(steps).getAllByRole("listitem").find((li) => li.getAttribute("aria-current") === "step")).toHaveTextContent("Revisar márgenes");

    // DIFF-LINE-01: one row per line of Microsoft's invoice, with chips that count every line.
    const lines = screen.getByRole("table", { name: "Diferencia por línea" });
    const diff = within(lines).getByRole("row", { name: /Fabrikam/ });
    expect(diff).toHaveTextContent("Diferencia de cantidad");
    expect(diff).toHaveTextContent(/\+\s?US?D?\$?\s?12\.00/);
    expect(within(lines).getByRole("row", { name: /Tailspin Toys/ })).toHaveTextContent("Sin suscripción en portal");
    const chips = screen.getByRole("group", { name: "Filtrar líneas por resultado" });
    expect(within(chips).getByRole("button", { name: "Todas 128" })).toBeInTheDocument();
    expect(within(chips).getByRole("button", { name: "Coincide 123" })).toBeInTheDocument();
    expect(within(chips).getByRole("button", { name: "Sin suscripción en portal 3" })).toBeInTheDocument();
    expect(within(chips).getByRole("button", { name: "Diferencia de cantidad 2" })).toBeInTheDocument();
    // Per customer: cost, billed and the signed difference, with the statement to open.
    const table = screen.getByRole("table", { name: "Por cliente" });
    expect(within(table).getByRole("row", { name: /Contoso Demo/ })).toHaveTextContent(/−\s?US?D?\$?\s?232\.20/);
    expect(within(table).getByRole("row", { name: /Tailspin Toys/ })).toHaveTextContent(/\+\s?US?D?\$?\s?312\.00/);
    expect(screen.getAllByText(/positivo = el partner pierde margen/)).toHaveLength(2); // per line and per customer
  });
});
