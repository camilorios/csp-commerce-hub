import { fireEvent, screen, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { order } from "../test/fixtures";
import { render, renderHook } from "../test/intl";
import { ApiError, createApi, orderErrorKey } from "./api";
import { useErrorMessage } from "./i18n";
import {
  billingFrequency, cancelWindow, hasPendingWork, isPropagating, isSyncing, isTermCommitment, minimumQuantity, PORTAL_CANCEL_WINDOW_MS, pollInterval,
  quantityChangeCheck, remainingParts, sinceParts, subscriptionFilter, termLines,
} from "./subscriptions";
import type { Order, Subscription, SubscriptionSyncStatus } from "./types";

const NOW = new Date("2026-11-09T16:00:00Z");

export function subscription(overrides: Partial<Subscription> = {}): Subscription {
  return {
    id: "s1", partnerCenterSubscriptionId: "pc-1", offerId: null, offerName: "Microsoft 365 E5", friendlyName: null, productType: "OnlineServicesNCE",
    quantity: 1, status: "active", billingCycle: "monthly", termDuration: "P1Y", autoRenewEnabled: true, isTrial: false, commitmentEndDate: null,
    cancellationAllowedUntilDate: null, lastSyncedAt: NOW.toISOString(), missingFromSourceSince: null, minQuantity: null, maxQuantity: null,
    unitPriceUsd: null, sourceOrderId: null, sourceOrderNumber: null, purchasedAt: null, pendingSourceSince: null, isTermBased: true,
    cancelAllowedUntil: null, awaitingSubscriptionId: false, supportsQuantityChange: true, cancellationWindowHours: 144, quantityChange: null, ...overrides,
  };
}

describe("cancellation window (SUBS-NEW-01)", () => {
  it("uses the API's effective date (Partner Center's − 24 h, capped at purchase + 144 h)", () => {
    const until = new Date(NOW.getTime() + 3 * 3600_000).toISOString();
    expect(cancelWindow(subscription({ cancelAllowedUntil: until }), NOW)).toEqual({ state: "open", until: new Date(until), remainingMs: 3 * 3600_000 });
    expect(cancelWindow(subscription({ cancelAllowedUntil: new Date(NOW.getTime() - 1).toISOString() }), NOW).state).toBe("closed");
  });

  it("falls back to purchase + 144 hours (the portal's 6 days) when no date came from the API", () => {
    const purchasedAt = new Date(NOW.getTime() - 3600_000).toISOString();
    const window = cancelWindow(subscription({ purchasedAt }), NOW);
    expect(window).toMatchObject({ state: "open", remainingMs: PORTAL_CANCEL_WINDOW_MS - 3600_000 });
    expect(cancelWindow(subscription({ purchasedAt: new Date(NOW.getTime() - PORTAL_CANCEL_WINDOW_MS - 1).toISOString() }), NOW).state).toBe("closed");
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
    expect(es(problem("subscription-cancel-window-closed"))).toContain("El plazo de 6 días para cancelar esta suscripción ya terminó");
    expect(en(problem("subscription-cancel-window-closed"))).toContain("The 6-day period to cancel this subscription has ended");
    expect(es(problem("order-purchase-terms-required"))).toContain("debes aceptar las condiciones de cobro");
    expect(en(problem("subscription-not-yet-synced", 400))).toContain("Microsoft hasn't confirmed this subscription yet");
    expect(es(problem("managed-plan-price-changed", 409))).toContain("vuelve a enviar el pedido para confirmarlo");
    expect(en(problem("managed-plan-price-changed", 409))).toContain("submit the order again to confirm it");
  });
});

// ---- Pages --------------------------------------------------------------------------------------------------------------

const api = {
  submit: vi.fn(), requestCancellation: vi.fn(), myDraft: vi.fn(), refundable: vi.fn(), changeSubscriptionQuantity: vi.fn(),
  cancelSubscription: vi.fn(), refreshSubscriptions: vi.fn(), subscriptionHistory: vi.fn(),
};
let syncStatus: SubscriptionSyncStatus | null = null;
const invalidateSubscriptions = vi.fn(async () => {});
const invalidateCart = vi.fn(async () => {});
let draft: Order | null = null;
let subs: Subscription[] = [];
vi.mock("./session", () => ({
  useSession: () => ({ api, organizationId: "11111111-1111-1111-1111-111111111111",
    me: { organizations: [{ id: "11111111-1111-1111-1111-111111111111", role: "CustomerAdmin" }] } }),
}));
vi.mock("./queries", () => ({
  useDraft: () => ({ data: draft, error: null, loading: false, reload: () => {} }),
  useCartCache: () => ({ set: () => {}, invalidate: invalidateCart }),
  useSubscriptions: () => ({ data: subs, error: null, loading: false, reload: () => {} }),
  useSubscriptionsCache: () => ({ invalidate: invalidateSubscriptions }),
  useSubscriptionSyncStatus: () => ({ data: syncStatus, error: null, loading: false, reload: () => {} }),
}));
vi.mock("./api", async (original) => ({ ...(await original<typeof import("./api")>()), ensureDraft: async () => ({ id: "d1", organizationId: "o" }) }));

const { default: CartPage } = await import("../app/portal/cart/page");
const { default: SubscriptionsPage } = await import("../app/portal/subscriptions/page");

/** CSPHUB-UI-08: the subscription's detail now opens in a side panel from its row; returns that panel. */
function openCard(name: string): HTMLElement {
  const open = screen.queryByRole("dialog", { name });
  if (open) return open;
  const other = document.querySelector<HTMLElement>("[role='dialog'][aria-modal='true']");
  if (other) fireEvent.keyDown(other, { key: "Escape" });
  fireEvent.click(screen.getByRole("button", { name }));
  return screen.getByRole("dialog", { name });
}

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

  it("asks '¿Estás seguro de tu compra?' with each line's conditions and the 6-day notice, and requires the checkbox", async () => {
    render(<CartPage />);
    fireEvent.click(screen.getByRole("button", { name: "Revisar y enviar" }));
    const dialog = screen.getByRole("dialog", { name: "¿Estás seguro de tu compra?" });

    const table = within(dialog).getByRole("table", { name: "Condiciones de cobro por línea" });
    const e5 = within(table).getByRole("row", { name: /Microsoft 365 E5/ });
    expect(e5).toHaveTextContent("3");
    expect(e5).toHaveTextContent("Pago total por adelantado");
    expect(e5).toHaveTextContent("1 año");
    expect(within(table).getByRole("row", { name: /Enterprise Mobility/ })).toHaveTextContent(/1.*Mensual.*1 mes/);
    expect(within(dialog).getByRole("note")).toHaveTextContent("Período de gracia de 6 días para cancelar");
    expect(within(dialog).getByRole("note")).toHaveTextContent("Puedes cancelar o reducir dentro de los 6 días (144 horas) siguientes a la compra");
    expect(within(dialog).getByRole("note")).toHaveTextContent("no se puede cancelar, eliminar ni reducir");
    expect(dialog).not.toHaveTextContent(/hábiles|sin ningún cargo/);

    const send = within(dialog).getByRole("button", { name: "Enviar pedido" });
    expect(send).toBeDisabled();
    fireEvent.click(within(dialog).getByLabelText(/Confirmo la compra y acepto las condiciones de cobro y el plazo de cancelación de 6 días/));
    expect(send).toBeEnabled();
    fireEvent.click(send);

    expect(api.submit).toHaveBeenCalledWith(draft, true);
  });

  it("MANAGED-02: when a plan's percentage changed since it was added, reloads the cart and asks to submit again", async () => {
    draft = order({ lines: [{ ...order().lines[0], id: "l3", itemName: "Enterprise", termDuration: null, percentOfStatement: 15, serviceLine: "Azure", percentBase: "Azure", lineTotalUsd: 0 }] });
    api.submit.mockReset().mockRejectedValue(new ApiError(409, { title: "changed", code: "managed-plan-price-changed" }, null));
    invalidateCart.mockClear();
    render(<CartPage />);
    fireEvent.click(screen.getByRole("button", { name: "Revisar y enviar" }));
    const dialog = screen.getByRole("dialog");
    fireEvent.click(within(dialog).getByRole("checkbox"));
    fireEvent.click(within(dialog).getByRole("button", { name: "Enviar pedido" }));

    expect(await screen.findByText(/cambió desde que lo agregaste.*vuelve a enviar el pedido para confirmarlo/)).toBeInTheDocument();
    expect(invalidateCart).toHaveBeenCalled();
  });

  it("reads in English too", () => {
    render(<CartPage />, { language: "en" });
    fireEvent.click(screen.getByRole("button", { name: "Review and submit" }));
    const dialog = screen.getByRole("dialog", { name: "Are you sure about your purchase?" });
    expect(within(dialog).getByRole("note")).toHaveTextContent("You can cancel or reduce within 6 days (144 hours) of the purchase");
    expect(within(dialog).getByRole("row", { name: /Microsoft 365 E5/ })).toHaveTextContent("Paid in full upfront");
  });
});

describe("Mis suscripciones: new purchases and the cancel button (SUBS-NEW-01)", () => {
  const purchasedAt = new Date(Date.now() - 3600_000).toISOString();
  beforeEach(() => {
    subs = [
      subscription({
        id: "new", offerName: "Microsoft 365 E5", purchasedAt, pendingSourceSince: purchasedAt, sourceOrderId: "o1", sourceOrderNumber: "ORD-20261109-C843CC95",
        cancelAllowedUntil: new Date(Date.parse(purchasedAt) + PORTAL_CANCEL_WINDOW_MS).toISOString(),
      }),
      subscription({ id: "old", offerName: "Microsoft 365 Business Standard", cancelAllowedUntil: new Date(Date.now() - 86_400_000).toISOString(),
        cancellationAllowedUntilDate: new Date(Date.now() - 86_400_000).toISOString() }),
      subscription({ id: "azure", offerName: "Azure plan", isTermBased: false, termDuration: null, productType: "Azure" }),
    ];
  });

  it("shows the syncing badge, the deadline and an enabled cancel button on a new purchase", () => {
    render(<SubscriptionsPage />);
    const card = openCard("Microsoft 365 E5");

    expect(within(card).getByText("Recién comprada · sincronizando con Microsoft (puede tardar hasta 4 horas)")).toBeInTheDocument();
    expect(within(card).getByText(/^Tienes hasta el .+ para cancelar si no la necesitas\.$/)).toBeInTheDocument();
    expect(within(card).getByText(/^Quedan 5 días y 2[23] h$/)).toBeInTheDocument();
    expect(within(card).getByText(/debe aprobarla antes del/)).toBeInTheDocument();
    expect(within(card).getByRole("link", { name: "ORD-20261109-C843CC95" })).toHaveAttribute("href", "/portal/orders/o1");
    expect(within(card).getByRole("button", { name: "Cancelar suscripción" })).toBeEnabled();
  });

  it("disables the cancel button after the window, with its reason, and has none for Azure plan", () => {
    render(<SubscriptionsPage />);
    const closed = openCard("Microsoft 365 Business Standard");
    const button = within(closed).getByRole("button", { name: "Cancelar suscripción" });

    expect(button).toBeDisabled();
    expect(button).toHaveAccessibleDescription(/Ya no se puede cancelar: el plazo de 6 días terminó el/);
    expect(within(closed).queryByText(/Recién comprada/)).toBeNull();

    const azure = openCard("Azure plan");
    expect(within(azure).queryByRole("button", { name: "Cancelar suscripción" })).toBeNull();
  });

  it("warns in the confirmation that approval must happen before the window closes", () => {
    render(<SubscriptionsPage />);
    const card = openCard("Microsoft 365 E5");
    fireEvent.click(within(card).getByRole("button", { name: "Cancelar suscripción" }));

    const dialog = screen.getByRole("dialog", { name: "Cancelar Microsoft 365 E5" });
    expect(dialog).toHaveTextContent(/Debe aprobarse antes del .+ \(Quedan 5 días y 2[23] h\)/);
  });

  it("shows the badge in English", () => {
    render(<SubscriptionsPage />, { language: "en" });
    const card = openCard("Microsoft 365 E5");
    expect(within(card).getByText("Just purchased · syncing with Microsoft (can take up to 4 hours)")).toBeInTheDocument();
    expect(within(card).getByRole("button", { name: "Cancel subscription" })).toBeEnabled();
  });
});

describe("license changes from Mis suscripciones (SUBS-QTY-01)", () => {
  const change = (state: "PendingApproval" | "Applying" | "Applied" | "Failed", code: string | null = null) => ({
    orderId: "o9", orderNumber: "ORD-20261109-QTY00001", orderStatus: "PendingPartnerReview" as const, previousQuantity: 10, newQuantity: 12,
    state, code, requestedAt: NOW.toISOString(),
  });

  it("allows a change only on synced license subscriptions without another one in progress", () => {
    expect(quantityChangeCheck(subscription())).toEqual({ allowed: true });
    expect(quantityChangeCheck(subscription({ supportsQuantityChange: false }))).toEqual({ allowed: false, reason: "notSupported" });
    expect(quantityChangeCheck(subscription({ isTrial: true }))).toEqual({ allowed: false, reason: "notSupported" });
    expect(quantityChangeCheck(subscription({ awaitingSubscriptionId: true }))).toEqual({ allowed: false, reason: "notSynced" });
    expect(quantityChangeCheck(subscription({ quantityChange: change("PendingApproval") }))).toEqual({ allowed: false, reason: "pending" });
    expect(quantityChangeCheck(subscription({ quantityChange: change("Applying") }))).toEqual({ allowed: false, reason: "pending" });
    expect(quantityChangeCheck(subscription({ quantityChange: change("Failed", "subscription-quantity-needs-reconciliation") })).allowed).toBe(false);
    expect(quantityChangeCheck(subscription({ quantityChange: change("Failed", "subscription-quantity-apply-failed") })).allowed).toBe(true);
    expect(quantityChangeCheck(subscription({ quantityChange: change("Applied") })).allowed).toBe(true);
  });

  it("goes down to 1 inside the window and only by recent licenses after it", () => {
    expect(minimumQuantity(10, true, null)).toBe(1);
    expect(minimumQuantity(10, true, 3)).toBe(3);
    expect(minimumQuantity(10, false, null)).toBe(10);
    expect(minimumQuantity(10, false, null, { currentQuantity: 10, reducibleQuantity: 4 })).toBe(6);
  });

  it("explains the quantity codes in Spanish and English", () => {
    const problem = (code: string) => new ApiError(400, { title: "x", code, errors: { newQuantity: ["x"] } }, null);
    const es = renderHook(() => useErrorMessage()).result.current;
    const en = renderHook(() => useErrorMessage(), { language: "en" }).result.current;

    expect(es(problem("subscription-quantity-window-closed"))).toContain("El plazo de 6 días para reducir licencias");
    expect(en(problem("subscription-quantity-window-closed"))).toContain("The 6-day period to reduce licenses");
    expect(es(problem("subscription-quantity-below-minimum"))).toContain("«Cancelar suscripción»");
    expect(es(problem("subscription-quantity-change-pending"))).toContain("ya tiene un cambio pendiente");
    expect(en(problem("subscription-quantity-not-supported"))).toContain("can't be changed from the portal");
    for (const code of ["above-maximum", "unchanged", "not-active", "verification-failed", "apply-failed", "needs-reconciliation", "rejected"]) {
      expect(orderErrorKey(`subscription-quantity-${code}`)).not.toBeNull();
    }
  });

  describe("card and confirmation", () => {
    const purchasedAt = new Date(Date.now() - 3600_000).toISOString();
    const openUntil = new Date(Date.parse(purchasedAt) + PORTAL_CANCEL_WINDOW_MS).toISOString();
    beforeEach(() => {
      api.changeSubscriptionQuantity.mockReset().mockResolvedValue(order({ number: "ORD-20261109-QTY00001", status: "PendingPartnerReview" }));
      invalidateSubscriptions.mockClear();
      subs = [
        subscription({ id: "e5", offerName: "Microsoft 365 E5", quantity: 10, unitPriceUsd: 57, billingCycle: "monthly", termDuration: "P1Y",
          purchasedAt, cancelAllowedUntil: openUntil, commitmentEndDate: "2027-11-09T16:00:00Z" }),
        subscription({ id: "bs", offerName: "Microsoft 365 Business Standard", quantity: 5, unitPriceUsd: 12.5,
          cancelAllowedUntil: new Date(Date.now() - 86_400_000).toISOString() }),
        subscription({ id: "pending", offerName: "Microsoft 365 Business Basic", quantity: 10, quantityChange: change("PendingApproval") }),
        subscription({ id: "failed", offerName: "Exchange Online", quantity: 10, quantityChange: change("Failed", "subscription-quantity-apply-failed") }),
        subscription({ id: "azure", offerName: "Azure plan", isTermBased: false, termDuration: null, productType: "Azure", supportsQuantityChange: false }),
      ];
    });
    const card = openCard;
    const setQuantity = (article: HTMLElement, value: string) =>
      fireEvent.change(within(article).getByRole("textbox", { name: "Nueva cantidad" }), { target: { value } });

    it("confirms an increase with current → new, billing, proration and the purchase terms checkbox", async () => {
      render(<SubscriptionsPage />);
      const e5 = card("Microsoft 365 E5");
      setQuantity(e5, "12");
      expect(within(e5).getByText(/Cargo adicional estimado:/)).toHaveTextContent(/\+\s?US?D?\$?\s?114\.00/);
      fireEvent.click(within(e5).getByRole("button", { name: "Subir a 12" }));

      const dialog = screen.getByRole("dialog", { name: "¿Confirmas el cambio de licencias?" });
      const row = within(within(dialog).getByRole("table", { name: "Cambio de licencias" })).getByRole("row", { name: /Microsoft 365 E5/ });
      expect(row).toHaveTextContent("10 → 12");
      expect(row).toHaveTextContent("Mensual");
      expect(row).toHaveTextContent("1 año");
      expect(row).toHaveTextContent(/\+\s?US?D?\$?\s?114\.00/);
      expect(dialog).toHaveTextContent("prorrateado");
      expect(within(dialog).getByRole("note")).toHaveTextContent("Período de gracia de 6 días para cancelar");
      const send = within(dialog).getByRole("button", { name: "Enviar aumento a 12" });
      expect(send).toBeDisabled();
      fireEvent.click(within(dialog).getByLabelText(/acepto las condiciones de cobro y el plazo de cancelación de 6 días/));
      fireEvent.click(send);

      expect(api.changeSubscriptionQuantity).toHaveBeenCalledWith("11111111-1111-1111-1111-111111111111", "e5", 12, true);
      expect(await screen.findByText(/Solicitud ORD-20261109-QTY00001 enviada: 10 → 12 licencias/)).toBeInTheDocument();
      expect(screen.queryByRole("link", { name: "Ver carrito →" })).toBeNull();
      expect(invalidateSubscriptions).toHaveBeenCalled();
    });

    it("confirms a reduction with the 6-day notice and its own acknowledgement, without purchase terms", async () => {
      render(<SubscriptionsPage />);
      const e5 = card("Microsoft 365 E5");
      setQuantity(e5, "7");
      fireEvent.click(within(e5).getByRole("button", { name: "Bajar a 7" }));

      const dialog = screen.getByRole("dialog", { name: "¿Confirmas el cambio de licencias?" });
      expect(within(dialog).getByRole("row", { name: /Microsoft 365 E5/ })).toHaveTextContent("10 → 7");
      expect(within(dialog).getByRole("note")).toHaveTextContent("Reducción solo dentro del plazo de 6 días");
      expect(within(dialog).getByRole("note")).toHaveTextContent(/debe aprobar esta antes del/);
      fireEvent.click(within(dialog).getByLabelText("Entiendo que quedarán 7 licencias y que los usuarios sin licencia pierden el acceso"));
      fireEvent.click(within(dialog).getByRole("button", { name: "Enviar reducción a 7" }));

      expect(api.changeSubscriptionQuantity).toHaveBeenCalledWith("11111111-1111-1111-1111-111111111111", "e5", 7, false);
      await screen.findByText(/Solicitud ORD-20261109-QTY00001 enviada/);
    });

    it("never goes below 1, and blocks reductions once the 6 days are over", () => {
      render(<SubscriptionsPage />);
      const e5 = card("Microsoft 365 E5");
      setQuantity(e5, "0");
      expect(within(e5).getByRole("alert")).toBeInTheDocument(); // below the stepper's minimum of 1
      expect(within(e5).getByRole("button", { name: "Cambiar licencias" })).toBeDisabled();
      setQuantity(e5, "1");
      expect(within(e5).getByText(/Para quitar todas las licencias usa «Cancelar suscripción»/)).toBeInTheDocument();

      const bs = card("Microsoft 365 Business Standard");
      setQuantity(bs, "4");
      expect(within(bs).getByText(/Pasados los 6 días solo puedes subir licencias/)).toBeInTheDocument();
      expect(within(bs).getByRole("button", { name: "Bajar a 4" })).toBeDisabled();
      setQuantity(bs, "6");
      expect(within(bs).getByRole("button", { name: "Subir a 6" })).toBeEnabled();
    });

    it("shows the state of a pending or failed change and hides the control while one is in progress", () => {
      render(<SubscriptionsPage />);
      const pending = card("Microsoft 365 Business Basic");
      expect(within(pending).getByRole("status")).toHaveTextContent("Cambio a 12 licencias pendiente de aprobación");
      expect(within(pending).getByRole("link", { name: "ORD-20261109-QTY00001" })).toHaveAttribute("href", "/portal/orders/o9");
      expect(within(pending).queryByRole("textbox")).toBeNull();
      expect(within(pending).getByText("Hay un cambio en curso; podrás hacer otro cuando termine.")).toBeInTheDocument();

      const failed = card("Exchange Online");
      expect(within(failed).getByRole("status")).toHaveTextContent("No se aplicó el cambio a 12 licencias");
      expect(within(failed).getByRole("status")).toHaveTextContent("Microsoft rechazó el cambio de licencias");
      expect(within(failed).getByRole("textbox", { name: "Nueva cantidad" })).toBeInTheDocument();

      expect(within(card("Azure plan")).queryByRole("textbox")).toBeNull();
    });

    it("says a rejected change left the subscription as it was (QTY-REJECT-01)", () => {
      subs = [subscription({ id: "e5", offerName: "Microsoft 365 E5 (no Teams) without Audio Conferencing", quantity: 1,
        quantityChange: { ...change("Failed", "subscription-quantity-rejected"), previousQuantity: 1, newQuantity: 2 } })];
      render(<SubscriptionsPage />);
      const article = card("Microsoft 365 E5 (no Teams) without Audio Conferencing");
      expect(within(article).getByRole("status")).toHaveTextContent("Cambio a 2 licencias rechazado: tu suscripción sigue con 1 licencia, sin cambios.");
      expect(within(article).getByRole("status")).toHaveTextContent("tu suscripción no cambió y conserva sus licencias y su estado");
      // Still an active subscription with its license, and a new change can be requested.
      expect(within(article).getByText("Activa")).toBeInTheDocument();
      expect(within(article).getByRole("textbox", { name: "Nueva cantidad" })).toBeInTheDocument();
      expect(screen.queryByText("Inactivas")).toBeNull();
    });

    it("reads in English", () => {
      render(<SubscriptionsPage />, { language: "en" });
      const e5 = openCard("Microsoft 365 E5");
      fireEvent.change(within(e5).getByRole("textbox", { name: "New quantity" }), { target: { value: "8" } });
      fireEvent.click(within(e5).getByRole("button", { name: "Reduce to 8" }));
      const dialog = screen.getByRole("dialog", { name: "Confirm the license change?" });
      expect(within(dialog).getByRole("note")).toHaveTextContent("Reductions only within the 6-day period");
      expect(within(openCard("Microsoft 365 Business Basic")).getByRole("status"))
        .toHaveTextContent("Change to 12 licenses pending approval");
    });
  });
});

// ---- SYNC-ONLINE-01 -----------------------------------------------------------------------------------------------------

function status(overrides: Partial<SubscriptionSyncStatus> = {}): SubscriptionSyncStatus {
  return {
    lastSyncedAt: new Date(Date.now() - 3 * 60_000).toISOString(), refreshing: false, hasPendingChanges: false, refreshAvailable: true,
    refreshAvailableAt: null, expectedPropagationMinutes: 5, pollSeconds: 10, pollMaxMinutes: 5, selfServiceDirect: false, selfServiceCancelMaxQuantity: 0, ...overrides,
  };
}

describe("online sync of Mis suscripciones (SYNC-ONLINE-01)", () => {
  const applying = (orderStatus: "Approved" | "Provisioning" | "Provisioned") => ({
    orderId: "o9", orderNumber: "ORD-20261110-DIRECT01", orderStatus, previousQuantity: 10, newQuantity: 12,
    state: "Applying" as const, code: null, requestedAt: NOW.toISOString(),
  });

  it("polls every 10 s while something is pending, for at most the configured minutes", () => {
    expect(pollInterval(true, 0, 60_000)).toBe(10_000);
    expect(pollInterval(true, 0, 5 * 60_000)).toBe(false);
    expect(pollInterval(false, 0, 1)).toBe(false);
    expect(pollInterval(true, null, 1)).toBe(false);
    expect(pollInterval(true, 0, 1, 1, 5)).toBe(2_000);
  });

  it("is pending while a change waits or is being applied, a purchase is not listed or a refresh runs", () => {
    expect(hasPendingWork([subscription()], status())).toBe(false);
    expect(hasPendingWork([subscription({ quantityChange: applying("Provisioning") })], null)).toBe(true);
    expect(hasPendingWork([subscription({ pendingSourceSince: NOW.toISOString() })], null)).toBe(true);
    expect(hasPendingWork([], status({ refreshing: true }))).toBe(true);
    expect(hasPendingWork([], status({ hasPendingChanges: true }))).toBe(true);
    expect(isPropagating(subscription({ quantityChange: applying("Provisioning") }))).toBe(true);
    expect(isPropagating(subscription({ quantityChange: applying("Approved") }))).toBe(false);
  });

  it("says how long ago it was read from Microsoft", () => {
    const now = new Date("2026-11-10T12:00:00Z");
    expect(sinceParts(null, now)).toBeNull();
    expect(sinceParts("2026-11-10T11:59:40Z", now)).toEqual({ unit: "now", count: 0 });
    expect(sinceParts("2026-11-10T11:57:00Z", now)).toEqual({ unit: "minutes", count: 3 });
    expect(sinceParts("2026-11-10T09:00:00Z", now)).toEqual({ unit: "hours", count: 3 });
    expect(sinceParts("2026-11-07T12:00:00Z", now)).toEqual({ unit: "days", count: 3 });
  });

  describe("page", () => {
    beforeEach(() => {
      subs = [subscription({ id: "e5", offerName: "Microsoft 365 E5", quantity: 10, unitPriceUsd: 57,
        cancelAllowedUntil: new Date(Date.now() + 3 * 86_400_000).toISOString() })];
      syncStatus = status();
      api.refreshSubscriptions.mockReset().mockResolvedValue({});
      api.subscriptionHistory.mockReset().mockResolvedValue({ items: [], page: 1, pageSize: 10, totalCount: 0 });
      api.changeSubscriptionQuantity.mockReset().mockResolvedValue(order({ number: "ORD-20261110-DIRECT01", status: "Provisioning", selfServiceApproved: true }));
      api.cancelSubscription.mockReset().mockResolvedValue(order({ number: "ORD-20261110-DIRECT02", status: "PendingPartnerReview", selfServiceApproved: false,
        selfServiceHoldCode: "provisioning-cancellation-needs-partner-approval" }));
      api.requestCancellation.mockReset();
    });
    afterEach(() => { syncStatus = null; });
    const card = openCard;

    it("shows 'Actualizado hace X' and refreshes on demand, explaining the 2-minute limit", async () => {
      render(<SubscriptionsPage />);
      expect(screen.getByText("Actualizado hace 3 minutos")).toBeInTheDocument();
      fireEvent.click(screen.getByRole("button", { name: "Actualizar" }));
      expect(api.refreshSubscriptions).toHaveBeenCalledWith("11111111-1111-1111-1111-111111111111");
      expect(await screen.findByText(/Consultando tus suscripciones en Microsoft/)).toBeInTheDocument();

      api.refreshSubscriptions.mockRejectedValueOnce(new ApiError(429, { code: "subscription-refresh-too-soon", retryAfterSeconds: 75 }, null));
      fireEvent.click(screen.getByRole("button", { name: "Actualizar" }));
      expect(await screen.findByText(/Podrás volver a actualizar en 75 segundos/)).toBeInTheDocument();
    });

    it("disables Actualizar while it cools down and hides it when Microsoft cannot be read", () => {
      syncStatus = status({ refreshAvailableAt: new Date(Date.now() + 60_000).toISOString() });
      const { unmount } = render(<SubscriptionsPage />);
      expect(screen.getByRole("button", { name: "Actualizar" })).toBeDisabled();
      unmount();
      syncStatus = status({ refreshAvailable: false });
      render(<SubscriptionsPage />);
      expect(screen.queryByRole("button", { name: "Actualizar" })).toBeNull();
    });

    it("with direct execution, confirms with 'Sí, aplicar cambio' / 'Cancelar', warns it applies now, and says how long it can take", async () => {
      syncStatus = status({ selfServiceDirect: true });
      render(<SubscriptionsPage />);
      const e5 = card("Microsoft 365 E5");
      fireEvent.change(within(e5).getByRole("textbox", { name: "Nueva cantidad" }), { target: { value: "12" } });
      fireEvent.click(within(e5).getByRole("button", { name: "Subir a 12" }));

      const dialog = screen.getByRole("dialog", { name: "¿Aplicar este cambio en Microsoft?" });
      expect(within(dialog).getByRole("row", { name: /Microsoft 365 E5/ })).toHaveTextContent("10 → 12");
      expect(dialog).toHaveTextContent("Se aplica en Microsoft de inmediato");
      expect(dialog).toHaveTextContent("puede no ser reversible");
      expect(dialog).toHaveTextContent("dentro del plazo de 6 días");
      expect(within(dialog).getByRole("button", { name: "Cancelar" })).toBeEnabled();
      const apply = within(dialog).getByRole("button", { name: "Sí, aplicar cambio" });
      fireEvent.click(within(dialog).getByLabelText(/acepto las condiciones de cobro/));
      fireEvent.click(apply);

      expect(await screen.findByText("Tu cambio fue enviado a Microsoft. Puede tardar hasta 5 minutos en verse reflejado en tus suscripciones.")).toBeInTheDocument();
    });

    it("with direct execution, cancels as its own request instead of adding it to the cart", async () => {
      syncStatus = status({ selfServiceDirect: true });
      render(<SubscriptionsPage />);
      fireEvent.click(within(card("Microsoft 365 E5")).getByRole("button", { name: "Cancelar suscripción" }));
      const dialog = screen.getByRole("dialog", { name: /Cancelar Microsoft 365 E5|¿Cancelar/ });
      // QTY-REJECT-01: the buttons say what they do; "Cancelar" alone is never next to cancelling a subscription.
      expect(within(dialog).queryByRole("button", { name: "Cancelar" })).toBeNull();
      expect(within(dialog).getByRole("button", { name: "No, mantener la suscripción" })).toBeEnabled();
      expect(dialog).not.toHaveTextContent("Se aplica en Microsoft de inmediato");
      expect(dialog).toHaveTextContent("solo se aplica en Microsoft cuando él la aprueba");
      fireEvent.click(within(dialog).getByRole("checkbox"));
      fireEvent.click(within(dialog).getByRole("button", { name: "Sí, cancelar la suscripción" }));
      expect(api.cancelSubscription).toHaveBeenCalledWith("11111111-1111-1111-1111-111111111111", "e5");
      expect(api.requestCancellation).not.toHaveBeenCalled();
      // Direct cancellations off (threshold 0): the cancellation waits for the partner's explicit approval, and the notice says so.
      expect(await screen.findByText("Solicitud de cancelación ORD-20261110-DIRECT02 enviada. Requiere aprobación de tu proveedor: se aplicará en Microsoft cuando la apruebe.")).toBeInTheDocument();
    });

    // PROV-AUTO-03: direct cancellation up to the threshold of licenses, per subscription.
    it("cancels at once a subscription within the threshold (10 ≤ 100)", async () => {
      syncStatus = status({ selfServiceDirect: true, selfServiceCancelMaxQuantity: 100 });
      api.cancelSubscription.mockResolvedValueOnce(order({ number: "ORD-20261110-DIRECT03", status: "Provisioning", selfServiceApproved: true }));
      render(<SubscriptionsPage />);
      fireEvent.click(within(card("Microsoft 365 E5")).getByRole("button", { name: "Cancelar suscripción" }));
      const dialog = screen.getByRole("dialog", { name: /Cancelar Microsoft 365 E5|¿Cancelar/ });
      expect(dialog).toHaveTextContent("Se aplica en Microsoft de inmediato al confirmar (suscripciones de hasta 100 licencias)");
      expect(dialog).not.toHaveTextContent("Requiere aprobación de tu proveedor");
      fireEvent.click(within(dialog).getByRole("checkbox"));
      fireEvent.click(within(dialog).getByRole("button", { name: "Sí, cancelar la suscripción" }));
      expect(await screen.findByText("Tu cambio fue enviado a Microsoft. Puede tardar hasta 5 minutos en verse reflejado en tus suscripciones.")).toBeInTheDocument();
    });

    it("says «Requiere aprobación de tu proveedor» before cancelling a subscription above the threshold (101 > 100)", async () => {
      subs = [subscription({ id: "e5", offerName: "Microsoft 365 E5", quantity: 101, unitPriceUsd: 57,
        cancelAllowedUntil: new Date(Date.now() + 3 * 86_400_000).toISOString() })];
      syncStatus = status({ selfServiceDirect: true, selfServiceCancelMaxQuantity: 100 });
      render(<SubscriptionsPage />);
      fireEvent.click(within(card("Microsoft 365 E5")).getByRole("button", { name: "Cancelar suscripción" }));
      const dialog = screen.getByRole("dialog", { name: /Cancelar Microsoft 365 E5|¿Cancelar/ });
      expect(dialog).toHaveTextContent("Requiere aprobación de tu proveedor: con más de 100 licencias, la solicitud va a tu proveedor y solo se aplica en Microsoft cuando él la aprueba.");
      expect(dialog).not.toHaveTextContent("Se aplica en Microsoft de inmediato al confirmar");
      fireEvent.click(within(dialog).getByRole("checkbox"));
      fireEvent.click(within(dialog).getByRole("button", { name: "Sí, cancelar la suscripción" }));
      expect(await screen.findByText(/ORD-20261110-DIRECT02 enviada. Requiere aprobación de tu proveedor/)).toBeInTheDocument();
    });

    it("shows on the card that a change sent to Microsoft can take a few minutes", () => {
      subs = [subscription({ id: "e5", offerName: "Microsoft 365 E5", quantity: 10, quantityChange: applying("Provisioning") })];
      render(<SubscriptionsPage />);
      expect(within(card("Microsoft 365 E5")).getByRole("status")).toHaveTextContent("Puede tardar hasta 5 minutos en verse reflejado");
    });
  });
});

describe("subscriptionFilter (CSPHUB-UI-08)", () => {
  it("puts every subscription in exactly one chip besides «Todas»", () => {
    const soon = new Date(NOW.getTime() + 10 * 86_400_000).toISOString();
    const later = new Date(NOW.getTime() + 200 * 86_400_000).toISOString();
    const cases = [
      subscription({ commitmentEndDate: later }),
      subscription({ commitmentEndDate: later, pendingSourceSince: NOW.toISOString() }),
      subscription({ commitmentEndDate: soon }),
      subscription({ status: "suspended" }),
      subscription({ status: "expired" }),
      subscription({ missingFromSourceSince: NOW.toISOString() }),
    ];
    const chips = ["active", "renewing", "suspended", "other"] as const;
    for (const sub of cases) expect(chips.filter((f) => subscriptionFilter(sub, f, NOW))).toHaveLength(1);
    expect(cases.filter((s) => subscriptionFilter(s, "active", NOW))).toHaveLength(2);
    expect(cases.filter((s) => subscriptionFilter(s, "other", NOW))).toHaveLength(2);
  });
});

describe("Mis suscripciones as a table with a detail panel (CSPHUB-UI-08)", () => {
  const soon = new Date(Date.now() + 10 * 86_400_000).toISOString();
  const later = new Date(Date.now() + 200 * 86_400_000).toISOString();
  beforeEach(() => {
    syncStatus = null;
    subs = [
      subscription({ id: "a", offerName: "Microsoft 365 Business Premium", quantity: 25, unitPriceUsd: 22, commitmentEndDate: soon, offerId: "CFQ7TTC0LCHC" }),
      subscription({ id: "b", offerName: "Microsoft 365 E3", quantity: 12, unitPriceUsd: 432, billingCycle: "annual", commitmentEndDate: later }),
      subscription({ id: "c", offerName: "Teams Essentials", quantity: 3, status: "suspended", commitmentEndDate: later }),
    ];
  });

  it("lists product, quantity, renewal, status and the charge per cycle, with chips whose counts add up", () => {
    render(<SubscriptionsPage />);
    const table = screen.getByRole("table", { name: "Suscripciones de tu empresa" });
    const premium = within(table).getByRole("row", { name: /Microsoft 365 Business Premium/ });
    expect(premium).toHaveTextContent("CFQ7TTC0LCHC");
    expect(premium).toHaveTextContent("Por renovar");
    expect(premium).toHaveTextContent(/550\.00\s?\/mes/);
    expect(within(table).getByRole("row", { name: /Microsoft 365 E3/ })).toHaveTextContent(/5,184\.00\s?\/año/);
    const chips = screen.getByRole("group", { name: "Filtrar suscripciones" });
    expect(within(chips).getByRole("button", { name: "Todas 3" })).toHaveAttribute("aria-pressed", "true");
    fireEvent.click(within(chips).getByRole("button", { name: "Suspendidas 1" }));
    expect(within(table).getAllByRole("row")).toHaveLength(2);
    expect(within(table).getByRole("row", { name: /Teams Essentials/ })).toHaveTextContent("Suspendida");
    fireEvent.click(within(chips).getByRole("button", { name: "Por renovar 1" }));
    expect(within(table).getByRole("row", { name: /Business Premium/ })).toBeInTheDocument();
    // «Activas» completes the states: Activas + Por renovar + Suspendidas = Todas; «Otras» only shows when there is one.
    const active = screen.getByTestId("subscriptions-chip-active");
    expect(active).toHaveAccessibleName("Activas 1");
    fireEvent.click(active);
    expect(active).toHaveAttribute("aria-pressed", "true");
    expect(within(table).getAllByRole("row")).toHaveLength(2);
    expect(within(table).getByRole("row", { name: /Microsoft 365 E3/ })).toHaveTextContent("Activa");
    expect(screen.queryByTestId("subscriptions-chip-other")).not.toBeInTheDocument();
  });

  it("adds «Otras» for inactive or missing subscriptions so the chips still add up to the total", () => {
    subs = [...subs, subscription({ id: "d", offerName: "Visio Plan 2", status: "expired", commitmentEndDate: later })];
    render(<SubscriptionsPage />);
    const chips = screen.getByRole("group", { name: "Filtrar suscripciones" });
    const counts = within(chips).getAllByRole("button").map((b) => b.textContent ?? "");
    expect(counts).toEqual(["Todas 4", "Activas 1", "Por renovar 1", "Suspendidas 1", "Otras 1"]);
    fireEvent.click(screen.getByTestId("subscriptions-chip-other"));
    const table = screen.getByRole("table", { name: "Suscripciones de tu empresa" });
    expect(within(table).getByRole("row", { name: /Visio Plan 2/ })).toBeInTheDocument();
  });

  it("opens the detail panel with the quantity change and «Qué pasará»", () => {
    render(<SubscriptionsPage />);
    const panel = openCard("Microsoft 365 Business Premium");
    expect(panel).toHaveAttribute("aria-modal", "true");
    const what = within(panel).getByRole("region", { name: "Qué pasará" });
    expect(what).toHaveTextContent("Precio unitario:");
    expect(what).toHaveTextContent("Sin cargo nuevo mientras no cambies la cantidad.");
    expect(what).toHaveTextContent(/6 días \(144 horas\) posteriores a la compra en Microsoft.*\(America\/Guatemala\)/);
    expect(what).not.toHaveTextContent(/7 días/);
    expect(what).toHaveTextContent("solo se pueden reducir en la renovación");
    expect(what).toHaveTextContent("Requiere la aprobación de tu proveedor");
    fireEvent.change(within(panel).getByRole("textbox", { name: "Nueva cantidad" }), { target: { value: "27" } });
    expect(what).toHaveTextContent(/Cargo estimado: \+\s?US?D?\$?\s?44\.00 al mes, prorrateado/);
    fireEvent.keyDown(panel, { key: "Escape" });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });
});
