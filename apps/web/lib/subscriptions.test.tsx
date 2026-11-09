import { fireEvent, screen, within } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { order } from "../test/fixtures";
import { render, renderHook } from "../test/intl";
import { ApiError, createApi, orderErrorKey } from "./api";
import { useErrorMessage } from "./i18n";
import { billingFrequency, cancelWindow, isSyncing, isTermCommitment, NCE_CANCEL_WINDOW_MS, remainingParts, termLines } from "./subscriptions";
import type { Order, Subscription } from "./types";

const NOW = new Date("2026-11-09T16:00:00Z");

export function subscription(overrides: Partial<Subscription> = {}): Subscription {
  return {
    id: "s1", partnerCenterSubscriptionId: "pc-1", offerId: null, offerName: "Microsoft 365 E5", friendlyName: null, productType: "OnlineServicesNCE",
    quantity: 1, status: "active", billingCycle: "monthly", termDuration: "P1Y", autoRenewEnabled: true, isTrial: false, commitmentEndDate: null,
    cancellationAllowedUntilDate: null, lastSyncedAt: NOW.toISOString(), missingFromSourceSince: null, minQuantity: null, maxQuantity: null,
    unitPriceUsd: null, sourceOrderId: null, sourceOrderNumber: null, purchasedAt: null, pendingSourceSince: null, isTermBased: true,
    cancelAllowedUntil: null, awaitingSubscriptionId: false, ...overrides,
  };
}

describe("cancellation window (SUBS-NEW-01)", () => {
  it("uses the API's effective date (Partner Center's, or purchase + 168 h)", () => {
    const until = new Date(NOW.getTime() + 3 * 3600_000).toISOString();
    expect(cancelWindow(subscription({ cancelAllowedUntil: until }), NOW)).toEqual({ state: "open", until: new Date(until), remainingMs: 3 * 3600_000 });
    expect(cancelWindow(subscription({ cancelAllowedUntil: new Date(NOW.getTime() - 1).toISOString() }), NOW).state).toBe("closed");
  });

  it("falls back to purchase + 168 hours when no date came from the API", () => {
    const purchasedAt = new Date(NOW.getTime() - 3600_000).toISOString();
    const window = cancelWindow(subscription({ purchasedAt }), NOW);
    expect(window).toMatchObject({ state: "open", remainingMs: NCE_CANCEL_WINDOW_MS - 3600_000 });
    expect(cancelWindow(subscription({ purchasedAt: new Date(NOW.getTime() - NCE_CANCEL_WINDOW_MS - 1).toISOString() }), NOW).state).toBe("closed");
  });

  it("has no window for Azure plan (no term) and waits while Microsoft has not returned the ID", () => {
    expect(cancelWindow(subscription({ isTermBased: false, termDuration: null, productType: "Azure" }), NOW)).toEqual({ state: "none" });
    expect(cancelWindow(subscription({ awaitingSubscriptionId: true, purchasedAt: NOW.toISOString() }), NOW).state).toBe("awaitingId");
  });

  it("splits the remaining time into days, hours and minutes", () => {
    expect(remainingParts(6 * 86_400_000 + 23 * 3_600_000 + 59 * 60_000 + 59_000)).toEqual({ days: 6, hours: 23, minutes: 59 });
    expect(remainingParts(-5)).toEqual({ days: 0, hours: 0, minutes: 0 });
  });

  it("is syncing only while Microsoft has not listed the purchase", () => {
    expect(isSyncing(subscription({ pendingSourceSince: NOW.toISOString() }))).toBe(true);
    expect(isSyncing(subscription())).toBe(false);
  });
});

describe("purchase conditions (CART-TERMS-01)", () => {
  const line = (overrides: Partial<Order["lines"][number]>) => ({ ...order().lines[0], ...overrides });

  it("asks for acceptance only for new term licenses and increases, as the API does", () => {
    expect(isTermCommitment(line({ kind: "NewSubscription", termDuration: "P1Y", billingCycle: "annual" }))).toBe(true);
    expect(isTermCommitment(line({ kind: "NewSubscription", termDuration: null, billingCycle: "monthly" }))).toBe(false); // Azure plan
    expect(isTermCommitment(line({ kind: "QuantityChange", quantity: 12, previousQuantity: 10 }))).toBe(true);
    expect(isTermCommitment(line({ kind: "QuantityChange", quantity: 8, previousQuantity: 10 }))).toBe(false);
    expect(isTermCommitment(line({ kind: "Cancellation", quantity: 0, previousQuantity: 10 }))).toBe(false);
    expect(termLines(order({ lines: [] }))).toEqual([]);
  });

  it("names the billing frequency: monthly, annual or paid in full upfront", () => {
    expect(billingFrequency("P1M", "monthly")).toBe("monthly");
    expect(billingFrequency("P1Y", "monthly")).toBe("monthly");
    expect(billingFrequency("P1Y", "annual")).toBe("upfront");
    expect(billingFrequency("P3Y", "annual")).toBe("annual");
    expect(billingFrequency("P3Y", "triennial")).toBe("upfront");
    expect(billingFrequency(null, null)).toBe("none");
  });

  it("sends the explicit acceptance with the submission", async () => {
    const impl = vi.fn(async () => new Response(JSON.stringify(order({ status: "PendingPartnerReview" })), { status: 200 })) as unknown as typeof fetch;
    const api = createApi("https://api.example.test", async () => "t", impl);

    await api.submit(order(), true);

    const [, init] = (impl as unknown as { mock: { calls: [string, RequestInit][] } }).mock.calls[0];
    expect(JSON.parse(init.body as string)).toEqual({ concurrencyStamp: "stamp-1", acceptPurchaseTerms: true });
  });

  it("explains the stable refusal codes in Spanish and English", () => {
    const problem = (code: string, status = 400) => new ApiError(status, { title: "x", code, errors: { cancel: ["The NCE cancellation window has closed."] } }, null);
    const es = renderHook(() => useErrorMessage()).result.current;
    const en = renderHook(() => useErrorMessage(), { language: "en" }).result.current;

    expect(orderErrorKey("subscription-cancel-window-closed")).toBe("cancelWindowClosed");
    expect(orderErrorKey("something-else")).toBeNull();
    expect(es(problem("subscription-cancel-window-closed"))).toContain("El plazo de 7 días para cancelar esta suscripción ya terminó");
    expect(en(problem("subscription-cancel-window-closed"))).toContain("The 7-day period to cancel this subscription has ended");
    expect(es(problem("order-purchase-terms-required"))).toContain("debes aceptar las condiciones de cobro");
    expect(en(problem("subscription-not-yet-synced", 400))).toContain("Microsoft hasn't confirmed this subscription yet");
  });
});

// ---- Pages --------------------------------------------------------------------------------------------------------------

const api = { submit: vi.fn(), requestCancellation: vi.fn(), myDraft: vi.fn(), refundable: vi.fn() };
let draft: Order | null = null;
let subs: Subscription[] = [];
vi.mock("./session", () => ({
  useSession: () => ({ api, organizationId: "11111111-1111-1111-1111-111111111111",
    me: { organizations: [{ id: "11111111-1111-1111-1111-111111111111", role: "CustomerAdmin" }] } }),
}));
vi.mock("./queries", () => ({
  useDraft: () => ({ data: draft, error: null, loading: false, reload: () => {} }),
  useCartCache: () => ({ set: () => {}, invalidate: async () => {} }),
  useSubscriptions: () => ({ data: subs, error: null, loading: false, reload: () => {} }),
}));
vi.mock("./api", async (original) => ({ ...(await original<typeof import("./api")>()), ensureDraft: async () => ({ id: "d1", organizationId: "o" }) }));

const { default: CartPage } = await import("../app/portal/cart/page");
const { default: SubscriptionsPage } = await import("../app/portal/subscriptions/page");

describe("cart confirmation (CART-TERMS-01)", () => {
  beforeEach(() => {
    api.submit.mockReset().mockResolvedValue(order({ status: "PendingPartnerReview" }));
    draft = order({
      lines: [
        { ...order().lines[0], id: "l1", itemName: "Microsoft 365 E5", quantity: 3, termDuration: "P1Y", billingCycle: "annual", lineTotalUsd: 1800 },
        { ...order().lines[0], id: "l2", itemName: "Enterprise Mobility + Security E5", quantity: 1, termDuration: "P1M", billingCycle: "monthly", lineTotalUsd: 16 },
      ],
    });
  });

  it("asks '¿Estás seguro de tu compra?' with each line's conditions and the 7-day notice, and requires the checkbox", async () => {
    render(<CartPage />);
    fireEvent.click(screen.getByRole("button", { name: "Revisar y enviar" }));
    const dialog = screen.getByRole("dialog", { name: "¿Estás seguro de tu compra?" });

    const table = within(dialog).getByRole("table", { name: "Condiciones de cobro por línea" });
    const e5 = within(table).getByRole("row", { name: /Microsoft 365 E5/ });
    expect(e5).toHaveTextContent("3");
    expect(e5).toHaveTextContent("Pago total por adelantado");
    expect(e5).toHaveTextContent("1 año");
    expect(within(table).getByRole("row", { name: /Enterprise Mobility/ })).toHaveTextContent(/1.*Mensual.*1 mes/);
    expect(within(dialog).getByRole("note")).toHaveTextContent("Período de gracia de 7 días para cancelar");
    expect(within(dialog).getByRole("note")).toHaveTextContent("Puedes cancelar dentro de los 7 días (168 horas) siguientes a la compra");
    expect(within(dialog).getByRole("note")).toHaveTextContent("no se puede cancelar, eliminar ni reducir");
    expect(dialog).not.toHaveTextContent(/hábiles|sin ningún cargo/);

    const send = within(dialog).getByRole("button", { name: "Enviar pedido" });
    expect(send).toBeDisabled();
    fireEvent.click(within(dialog).getByLabelText(/Confirmo la compra y acepto las condiciones de cobro y el plazo de cancelación de 7 días/));
    expect(send).toBeEnabled();
    fireEvent.click(send);

    expect(api.submit).toHaveBeenCalledWith(draft, true);
  });

  it("reads in English too", () => {
    render(<CartPage />, { language: "en" });
    fireEvent.click(screen.getByRole("button", { name: "Review and submit" }));
    const dialog = screen.getByRole("dialog", { name: "Are you sure about your purchase?" });
    expect(within(dialog).getByRole("note")).toHaveTextContent("You can cancel within 7 days (168 hours) of the purchase");
    expect(within(dialog).getByRole("row", { name: /Microsoft 365 E5/ })).toHaveTextContent("Paid in full upfront");
  });
});

describe("Mis suscripciones: new purchases and the cancel button (SUBS-NEW-01)", () => {
  const purchasedAt = new Date(Date.now() - 3600_000).toISOString();
  beforeEach(() => {
    subs = [
      subscription({
        id: "new", offerName: "Microsoft 365 E5", purchasedAt, pendingSourceSince: purchasedAt, sourceOrderId: "o1", sourceOrderNumber: "ORD-20261109-C843CC95",
        cancelAllowedUntil: new Date(Date.parse(purchasedAt) + NCE_CANCEL_WINDOW_MS).toISOString(),
      }),
      subscription({ id: "old", offerName: "Microsoft 365 Business Standard", cancelAllowedUntil: new Date(Date.now() - 86_400_000).toISOString(),
        cancellationAllowedUntilDate: new Date(Date.now() - 86_400_000).toISOString() }),
      subscription({ id: "azure", offerName: "Azure plan", isTermBased: false, termDuration: null, productType: "Azure" }),
    ];
  });

  it("shows the syncing badge, the deadline and an enabled cancel button on a new purchase", () => {
    render(<SubscriptionsPage />);
    const card = screen.getByRole("heading", { name: "Microsoft 365 E5" }).closest("article")!;

    expect(within(card).getByText("Recién comprada · sincronizando con Microsoft (puede tardar hasta 4 horas)")).toBeInTheDocument();
    expect(within(card).getByText(/^Tienes hasta el .+ para cancelar si no la necesitas\.$/)).toBeInTheDocument();
    expect(within(card).getByText(/^Quedan 6 días y 2[23] h$/)).toBeInTheDocument();
    expect(within(card).getByText(/debe aprobarla antes del/)).toBeInTheDocument();
    expect(within(card).getByRole("link", { name: "ORD-20261109-C843CC95" })).toHaveAttribute("href", "/portal/orders/o1");
    expect(within(card).getByRole("button", { name: "Cancelar suscripción" })).toBeEnabled();
  });

  it("disables the cancel button after the window, with its reason, and has none for Azure plan", () => {
    render(<SubscriptionsPage />);
    const closed = screen.getByRole("heading", { name: "Microsoft 365 Business Standard" }).closest("article")!;
    const button = within(closed).getByRole("button", { name: "Cancelar suscripción" });

    expect(button).toBeDisabled();
    expect(button).toHaveAccessibleDescription(/Ya no se puede cancelar: el plazo de 7 días de Microsoft terminó el/);
    expect(within(closed).queryByText(/Recién comprada/)).toBeNull();

    const azure = screen.getByRole("heading", { name: "Azure plan" }).closest("article")!;
    expect(within(azure).queryByRole("button", { name: "Cancelar suscripción" })).toBeNull();
  });

  it("warns in the confirmation that approval must happen before the window closes", () => {
    render(<SubscriptionsPage />);
    const card = screen.getByRole("heading", { name: "Microsoft 365 E5" }).closest("article")!;
    fireEvent.click(within(card).getByRole("button", { name: "Cancelar suscripción" }));

    const dialog = screen.getByRole("dialog", { name: "Cancelar Microsoft 365 E5" });
    expect(dialog).toHaveTextContent(/Debe aprobarse antes del .+ \(Quedan 6 días y 2[23] h\)/);
  });

  it("shows the badge in English", () => {
    render(<SubscriptionsPage />, { language: "en" });
    expect(screen.getByText("Just purchased · syncing with Microsoft (can take up to 4 hours)")).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "Cancel subscription" })[0]).toBeEnabled();
  });
});
