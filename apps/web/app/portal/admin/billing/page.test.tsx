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
