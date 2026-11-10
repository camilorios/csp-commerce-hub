"use client";

import { PackageOpen } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useEffect, useId, useState } from "react";
import { ensureDraft, orderErrorKey } from "../../../lib/api";
import { useErrorMessage, useFormat, useLabels } from "../../../lib/i18n";
import { useSession } from "../../../lib/session";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { EmptyState } from "../../../components/ui/EmptyState";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import type { Refundable, Subscription } from "../../../lib/types";
import { useCartCache, useSubscriptions, useSubscriptionsCache } from "../../../lib/queries";
import { billingFrequency, cancelWindow, isSyncing, minimumQuantity, quantityChangeCheck, remainingParts } from "../../../lib/subscriptions";

/** The current time, refreshed every minute so the remaining cancellation time stays right while the page is open. */
function useNow(intervalMs = 60_000) {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), intervalMs);
    return () => clearInterval(id);
  }, [intervalMs]);
  return now;
}

export default function SubscriptionsPage() {
  const { organizationId } = useSession();
  const subs = useSubscriptions();
  const cart = useCartCache();
  const [message, setMessage] = useState<{ ok: boolean; text: string; cart?: boolean } | null>(null);
  const [search, setSearch] = useState("");
  const t = useTranslations("subscriptions");
  const common = useTranslations("common");

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const term = search.trim().toLowerCase();
  const visible = (subs.data ?? []).filter((s) => !term || (s.friendlyName ?? s.offerName ?? "").toLowerCase().includes(term));
  const active = visible.filter((s) => s.status === "active" && !s.missingFromSourceSince);
  const inactive = visible.filter((s) => !(s.status === "active" && !s.missingFromSourceSince));

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t.rich("lead", { cart: (chunks) => <Link href="/portal/cart">{chunks}</Link> })}</p>
        </div>
        <label className="search">
          <span className="sr-only">{t("searchLabel")}</span>
          <input type="search" placeholder={t("searchPlaceholder")} value={search} onChange={(e) => setSearch(e.target.value)} />
        </label>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text} {message.ok && message.cart && <Link href="/portal/cart">{t("viewCart")}</Link>}</p>}</div>
      {subs.error && <p className="alert" role="alert">{subs.error}</p>}
      {subs.loading && <p className="muted" role="status">{t("loading")}</p>}
      {subs.data?.length === 0 && <EmptyState icon={PackageOpen} title={t("emptyTitle")}><p className="mt-0">{t.rich("emptyText", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</p></EmptyState>}

      <div className="sub-grid">
        {active.map((s) => (
          <SubscriptionCard key={s.id} sub={s}
            onResult={(ok, text, toCart = true) => { setMessage({ ok, text, cart: toCart }); if (ok && toCart) void cart.invalidate(); }} />
        ))}
      </div>
      {inactive.length > 0 && (
        <>
          <h2>{t("inactive")}</h2>
          <div className="sub-grid">
            {inactive.map((s) => (
              <article key={s.id} className="sub-card inactive">
                <h3>{s.friendlyName ?? s.offerName}</h3>
                <span className="badge bad">{s.missingFromSourceSince ? t("missingInMicrosoft") : s.status}</span>
              </article>
            ))}
          </div>
        </>
      )}
    </>
  );
}

function SubscriptionCard({ sub, onResult }: { sub: Subscription; onResult: (ok: boolean, text: string, toCart?: boolean) => void }) {
  const { api, organizationId } = useSession();
  const subsCache = useSubscriptionsCache();
  const [qtyInput, setQty] = useState<number | null>(sub.quantity);
  const qty = qtyInput ?? sub.quantity;
  const invalid = qtyInput === null;
  const [busy, setBusy] = useState(false);
  const [refundable, setRefundable] = useState<Refundable | null>(null);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [confirmChange, setConfirmChange] = useState(false);
  const [checking, setChecking] = useState(false);
  const now = useNow();
  // SUBS-NEW-01 / SUBS-QTY-01: the portal's 6-day window (Partner Center's date − 24 h, or purchase + 144 h).
  const window = cancelWindow(sub, now);
  const reducible = window.state === "open";
  const syncing = isSyncing(sub);
  const newPurchase = sub.purchasedAt != null;
  const reasonId = useId();
  const t = useTranslations("subscriptions");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();
  const errors = useTranslations("errors");
  const cart = useTranslations("cart");
  const cycleText = (cycle: string | null) => t("perCycle", { cycle: cycle ?? "monthly" });
  const name = sub.friendlyName ?? sub.offerName;
  // SUBS-QTY-01: licenses can be changed on synced NCE license subscriptions without another change in progress.
  const check = quantityChangeCheck(sub);
  const showQuantity = sub.supportsQuantityChange && !sub.isTrial;
  // Inside the window down to 1 (Cancelar removes it); after it, only licenses added recently can be removed.
  const minimum = minimumQuantity(sub.quantity, reducible, sub.minQuantity, refundable);
  const increase = qty > sub.quantity;
  const blocked = qty < sub.quantity && qty < minimum;
  const until = "until" in window && window.until ? format.dateTime(window.until) : null;
  const remaining = window.state === "open" ? t("remaining", remainingParts(window.remainingMs)) : null;
  const change = sub.quantityChange;
  const changeCode = change?.code ? orderErrorKey(change.code) : null;

  async function checkRefundable() {
    setChecking(true);
    try {
      setRefundable(await api.refundable(organizationId!, sub.id));
    } catch (e) {
      onResult(false, errorMessage(e));
    } finally {
      setChecking(false);
    }
  }

  async function run(fn: (draftId: { id: string; organizationId: string }) => Promise<unknown>, text: string) {
    setBusy(true);
    try {
      const draft = await ensureDraft(api, organizationId!);
      await fn(draft);
      onResult(true, text);
    } catch (e) {
      onResult(false, errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  /** SUBS-QTY-01: sends the change as its own request (not through the cart); the partner's approval applies it. */
  async function sendChange() {
    setConfirmChange(false);
    setBusy(true);
    try {
      const order = await api.changeSubscriptionQuantity(organizationId!, sub.id, qty, increase);
      const values = { number: order.number, from: sub.quantity, to: qty };
      onResult(true, order.status === "PendingCustomerApproval" ? t("qtySentForApproval", values) : t("qtySent", values), false);
    } catch (e) {
      onResult(false, errorMessage(e), false);
    } finally {
      setBusy(false);
      await subsCache.invalidate();
    }
  }

  return (
    <article className="sub-card">
      <div className="sub-head">
        <h3>{sub.friendlyName ?? sub.offerName}</h3>
        <span className="badge ok">{t("active")}</span>
      </div>
      {syncing && <p><span className="badge info sub-sync">{t("syncingBadge")}</span></p>}
      <p className="muted small">{labels.termAndCycle(sub.termDuration, sub.billingCycle)}{sub.autoRenewEnabled ? t("autoRenewSuffix") : ""}{sub.isTrial ? t("trialSuffix") : ""}</p>
      {sub.sourceOrderId && sub.sourceOrderNumber && (
        <p className="muted small">{t.rich("purchasedIn", { number: sub.sourceOrderNumber, link: (chunks) => <Link href={`/portal/orders/${sub.sourceOrderId}`}>{chunks}</Link> })}</p>
      )}
      {sub.unitPriceUsd != null && (
        <p className="sub-cost">
          <strong>{format.usd(sub.unitPriceUsd * sub.quantity)}</strong> <span className="muted small">{cycleText(sub.billingCycle)} · {t("perLicense", { price: format.usd(sub.unitPriceUsd) })}</span>
        </p>
      )}
      {newPurchase && window.state === "open" && (
        <div className="sub-window">
          <strong>{t("cancelUntil", { date: until ?? "" })}</strong>
          <span className="muted small">{remaining}</span>
        </div>
      )}
      {change && (
        <div className={`sub-change ${change.state.toLowerCase()}`} role="status">
          <strong>{t("qtyStatus", { state: change.state, to: change.newQuantity })}</strong>
          <span className="muted small">{t.rich("qtyStatusOrder", { number: change.orderNumber, link: (chunks) => <Link href={`/portal/orders/${change.orderId}`}>{chunks}</Link> })}</span>
          {changeCode && <span className="small">{errors(`codes.${changeCode}`)}</span>}
        </div>
      )}
      <div className="sub-qty">
        <div>
          <span className="big">{sub.quantity}</span>
          <span className="muted"> {t("licensesUnit", { count: sub.quantity })}</span>
        </div>
        {showQuantity && check.allowed && (
          <QuantityInput value={qty} min={1} max={sub.maxQuantity ?? 10_000} label={t("newQuantity")} onChange={setQty} />
        )}
      </div>
      {showQuantity && !check.allowed && (
        <p className="muted small">{check.reason === "notSynced" ? t("qtyNotSyncedReason") : t("qtyPendingBlocked")}</p>
      )}
      <p className="muted small">
        {t("commitmentEnd", { date: format.date(sub.commitmentEndDate) })}
        {!newPurchase && window.state !== "none" && window.state !== "awaitingId" && (
          <>
            <br />
            {reducible ? t("canReduceUntil", { date: until ?? "" }) : t("windowClosed")}
          </>
        )}
      </p>
      {showQuantity && check.allowed && !reducible && !refundable && window.state !== "none" && (
        <button className="link small" disabled={checking} onClick={checkRefundable}>{checking ? t("checking") : t("checkRecent")}</button>
      )}
      {refundable && !reducible && (
        <p className="muted small">
          {refundable.reducibleQuantity > 0
            ? t("recentReducible", { count: refundable.reducibleQuantity, minimum })
            : t("noRecent")}
          {refundable.windows.map((w) => <span key={w.allowedUntil}><br />{t("windowUntil", { quantity: w.quantity, date: format.date(w.allowedUntil) })}</span>)}
        </p>
      )}
      {showQuantity && check.allowed && sub.unitPriceUsd != null && !invalid && qty !== sub.quantity && (
        <p className={`cost-preview ${increase ? "up" : "down"}`} aria-live="polite">
          {increase ? t("newChargeIncrease") : t("newChargeDecrease")} {increase ? "+" : "−"}{format.usd(Math.abs(qty - sub.quantity) * sub.unitPriceUsd)} {cycleText(sub.billingCycle)}
          <span className="muted small"> {t("prorated")}</span>
        </p>
      )}
      {showQuantity && check.allowed && blocked && <p className="alert small">{refundable ? t("belowMinimum", { minimum }) : t("outsideWindow")}</p>}
      {showQuantity && check.allowed && qty === 1 && sub.quantity > 1 && reducible && <p className="muted small">{t("qtyMinimumOne")}</p>}
      {window.state === "open" && <p className="muted small">{t("approveBefore", { date: until ?? "" })}</p>}
      {window.state === "closed" && <p id={reasonId} className="muted small">{t("cancelClosedReason", { date: until ?? "" })}</p>}
      {window.state === "awaitingId" && <p id={reasonId} className="muted small">{t("cancelAwaitingReason")}</p>}
      <div className="actions">
        {showQuantity && check.allowed && (
          <button className="primary" disabled={busy || invalid || qty === sub.quantity || blocked} onClick={() => setConfirmChange(true)}>
            {increase ? t("increaseTo", { quantity: qty }) : qty < sub.quantity ? t("decreaseTo", { quantity: qty }) : t("changeLicenses")}
          </button>
        )}
        {window.state !== "none" && (
          <button className="danger" disabled={busy || !reducible} aria-describedby={reducible ? undefined : reasonId}
            onClick={() => setConfirmCancel(true)}>
            {t("cancelSubscription")}
          </button>
        )}
      </div>
      {confirmChange && (
        <ConfirmDialog
          title={t("qtyTitle")}
          open={confirmChange}
          wide
          confirmLabel={increase ? t("qtyConfirmIncrease", { quantity: qty }) : t("qtyConfirmDecrease", { quantity: qty })}
          // Same explicit acceptance as the cart (CART-TERMS-01): recorded with the user, time and terms version.
          acknowledge={increase ? cart("acceptPurchaseTerms") : t("qtyAcknowledgeReduce", { quantity: qty })}
          busy={busy}
          onClose={() => setConfirmChange(false)}
          onConfirm={() => void sendChange()}
        >
          <QuantityChangeTerms sub={sub} newQuantity={qty} until={until} windowOpen={reducible} />
        </ConfirmDialog>
      )}
      <ConfirmDialog
        title={name ? t("cancelTitle", { name }) : t("cancelTitleGeneric")}
        open={confirmCancel}
        danger
        confirmLabel={t("addCancellation")}
        acknowledge={t("cancelAcknowledge")}
        busy={busy}
        onClose={() => setConfirmCancel(false)}
        onConfirm={() => { setConfirmCancel(false); void run((d) => api.requestCancellation(d, sub.id), t("cancellationAdded")); }}
      >
        <ul className="consequences">
          <li>{t("consequenceAccess", { count: sub.quantity })}</li>
          <li>{t("consequenceData")}</li>
          <li>{t("consequenceRefund", { date: until ?? "" })}</li>
          <li><strong>{t("consequenceDeadline", { date: until ?? "", remaining: remaining ?? "" })}</strong></li>
          <li>{t("consequenceApply")}</li>
        </ul>
      </ConfirmDialog>
    </article>
  );
}

/**
 * SUBS-QTY-01: the confirmation of a license change, in the style of the cart's "¿Estás seguro de tu compra?":
 * current → new licenses, billing frequency, term, the prorated charge or credit and, for reductions, that they are
 * only accepted within the portal's 6-day window.
 */
function QuantityChangeTerms({ sub, newQuantity, until, windowOpen }: { sub: Subscription; newQuantity: number; until: string | null; windowOpen: boolean }) {
  const t = useTranslations("subscriptions");
  const cart = useTranslations("cart");
  const format = useFormat();
  const increase = newQuantity > sub.quantity;
  const name = sub.friendlyName ?? sub.offerName ?? cart("product");
  const delta = sub.unitPriceUsd != null ? (newQuantity - sub.quantity) * sub.unitPriceUsd : null;
  return (
    <>
      <p className="mt-0">{t("qtyLead", { name })}</p>
      <div className="table-wrap" tabIndex={0} role="region" aria-label={t("qtyCaption")}>
        <table className="terms-table">
          <caption className="sr-only">{t("qtyCaption")}</caption>
          <thead>
            <tr>
              <th scope="col">{cart("colProduct")}</th>
              <th scope="col" className="num">{cart("colLicenses")}</th>
              <th scope="col">{cart("colFrequency")}</th>
              <th scope="col">{cart("colTerm")}</th>
              <th scope="col" className="num">{cart("colCharge")}</th>
            </tr>
          </thead>
          <tbody>
            <tr>
              <th scope="row">{name}</th>
              <td className="num">{t("qtyCurrentToNew", { from: sub.quantity, to: newQuantity })}</td>
              <td>{cart("frequency", { frequency: billingFrequency(sub.termDuration, sub.billingCycle) })}</td>
              <td>{cart("termLength", { term: sub.termDuration ?? "none" })}</td>
              <td className="num">{delta == null ? "—" : `${delta > 0 ? "+" : "−"}${format.usd(Math.abs(delta))}`}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <p className="muted small">{t("qtyProrated")}</p>
      {increase ? (
        <>
          <div className="grace-notice" role="note">
            <strong>{cart("graceTitle")}</strong>
            <p>{cart("graceText")}</p>
          </div>
          <p className="muted small">{t("qtyIncreaseCommitment", { date: format.date(sub.commitmentEndDate) })}</p>
        </>
      ) : (
        <div className="grace-notice" role="note">
          <strong>{t("qtyReduceTitle")}</strong>
          <p>{windowOpen ? t("qtyReduceText", { date: until ?? "" }) : t("qtyReduceTextRecent")}</p>
        </div>
      )}
      <p className="muted small">{t("qtyApplyNote")}</p>
    </>
  );
}
