"use client";

import { PackageOpen } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useEffect, useId, useState } from "react";
import { RefreshCw } from "lucide-react";
import { ensureDraft, orderErrorKey } from "../../../lib/api";
import { useErrorMessage, useFormat, useLabels } from "../../../lib/i18n";
import { useSession } from "../../../lib/session";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { EmptyState } from "../../../components/ui/EmptyState";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import type { CustomerSubscriptionChange, Order, Refundable, Subscription, SubscriptionSyncStatus } from "../../../lib/types";
import { useCartCache, useSubscriptionSyncStatus, useSubscriptions, useSubscriptionsCache } from "../../../lib/queries";
import { ApiError } from "../../../lib/api";
import {
  billingFrequency, cancelWindow, hasPendingWork, isPropagating, isSyncing, minimumQuantity, pollInterval, quantityChangeCheck, remainingParts, sinceParts,
} from "../../../lib/subscriptions";

/** The current time, refreshed every minute so the remaining cancellation time stays right while the page is open. */
function useNow(intervalMs = 60_000) {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = setInterval(() => setNow(new Date()), intervalMs);
    return () => clearInterval(id);
  }, [intervalMs]);
  return now;
}

/**
 * SYNC-ONLINE-01: light polling while something is pending (every `pollSeconds`, for at most `pollMaxMinutes` from when
 * it started or from the last action), stopping as soon as everything settled.
 */
function usePendingPoll(pending: boolean, pollSeconds: number, maxMinutes: number) {
  const [startedAt, setStartedAt] = useState<number | null>(null);
  const now = useNow(15_000);
  useEffect(() => {
    // Adjusting state to the pending flag (a new window when it starts, none when it ends).
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setStartedAt((current) => (pending ? current ?? Date.now() : null));
  }, [pending]);
  return {
    interval: pollInterval(pending, startedAt, now.getTime(), pollSeconds, maxMinutes),
    restart: () => setStartedAt(Date.now()),
  };
}

export default function SubscriptionsPage() {
  const { api, organizationId } = useSession();
  const [pollEvery, setPollEvery] = useState<number | false>(false);
  const subs = useSubscriptions(pollEvery);
  const status = useSubscriptionSyncStatus(pollEvery);
  const subsCache = useSubscriptionsCache();
  const cart = useCartCache();
  const [message, setMessage] = useState<{ ok: boolean; text: string; cart?: boolean } | null>(null);
  const [search, setSearch] = useState("");
  const [refreshing, setRefreshing] = useState(false);
  const t = useTranslations("subscriptions");
  const common = useTranslations("common");
  const errorMessage = useErrorMessage();
  const sync = status.data;
  const pending = hasPendingWork(subs.data, sync);
  const poll = usePendingPoll(pending, sync?.pollSeconds ?? 10, sync?.pollMaxMinutes ?? 5);
  useEffect(() => {
    // The queries read the interval from state so both refetch together.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setPollEvery(poll.interval);
  }, [poll.interval]);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  async function refresh() {
    setRefreshing(true);
    try {
      await api.refreshSubscriptions(organizationId!);
      setMessage({ ok: true, text: t("refreshStarted"), cart: false });
      poll.restart();
    } catch (e) {
      const seconds = e instanceof ApiError ? Number(e.problem?.retryAfterSeconds ?? 0) : 0;
      setMessage({ ok: false, text: seconds > 0 ? t("refreshTooSoon", { seconds }) : errorMessage(e), cart: false });
    } finally {
      setRefreshing(false);
      await subsCache.invalidate();
    }
  }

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
      {sync && <Freshness status={sync} busy={refreshing} polling={poll.interval !== false} onRefresh={() => void refresh()} />}
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text} {message.ok && message.cart && <Link href="/portal/cart">{t("viewCart")}</Link>}</p>}</div>
      {subs.error && <p className="alert" role="alert">{subs.error}</p>}
      {subs.loading && <p className="muted" role="status">{t("loading")}</p>}
      {subs.data?.length === 0 && <EmptyState icon={PackageOpen} title={t("emptyTitle")}><p className="mt-0">{t.rich("emptyText", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</p></EmptyState>}

      <div className="sub-grid">
        {active.map((s) => (
          <SubscriptionCard key={s.id} sub={s} sync={sync}
            onResult={(ok, text, toCart = true) => {
              setMessage({ ok, text, cart: toCart });
              if (ok && toCart) void cart.invalidate();
              // A change just sent: poll until Microsoft shows it (SYNC-ONLINE-01).
              if (ok && !toCart) poll.restart();
            }} />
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
      {(subs.data?.length ?? 0) > 0 && <History />}
    </>
  );
}

/** SYNC-ONLINE-01: "Actualizado hace X" (local time on hover) and the "Actualizar" button. */
function Freshness({ status, busy, polling, onRefresh }: { status: SubscriptionSyncStatus; busy: boolean; polling: boolean; onRefresh: () => void }) {
  const t = useTranslations("subscriptions");
  const format = useFormat();
  const now = useNow(30_000);
  const since = sinceParts(status.lastSyncedAt, now);
  const waitUntil = status.refreshAvailableAt ? new Date(status.refreshAvailableAt) : null;
  const coolingDown = waitUntil != null && waitUntil.getTime() > now.getTime();
  const working = busy || status.refreshing;
  return (
    <div className="sub-freshness">
      <p className="muted small" role="status">
        {since == null ? t("neverUpdated") : (
          <time dateTime={status.lastSyncedAt ?? undefined} title={format.dateTime(status.lastSyncedAt)}>
            {since.unit === "now" ? t("updatedNow") : t(`updated.${since.unit}`, { count: since.count })}
          </time>
        )}
        {working ? ` · ${t("refreshing")}` : polling ? ` · ${t("checkingChanges")}` : ""}
      </p>
      {status.refreshAvailable && (
        <button type="button" className="small" disabled={working || coolingDown} onClick={onRefresh}
          title={coolingDown ? t("refreshAvailableAt", { time: format.dateTime(waitUntil) }) : undefined}>
          <RefreshCw aria-hidden="true" size={14} /> {working ? t("refreshing") : t("refresh")}
        </button>
      )}
    </div>
  );
}

/** SYNC-ONLINE-01: the organization's own change history (requests, results in Microsoft, changes detected in Partner Center). */
function History() {
  const { api, organizationId } = useSession();
  const t = useTranslations("subscriptions");
  const format = useFormat();
  const [open, setOpen] = useState(false);
  const [rows, setRows] = useState<CustomerSubscriptionChange[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const errorMessage = useErrorMessage();
  useEffect(() => {
    if (!open || !organizationId) return;
    let cancelled = false;
    api.subscriptionHistory(organizationId).then(
      (page) => { if (!cancelled) setRows(page.items); },
      (e) => { if (!cancelled) setError(errorMessage(e)); },
    );
    return () => { cancelled = true; };
  }, [open, api, organizationId, errorMessage]);
  return (
    <details className="sub-history" onToggle={(e) => setOpen((e.target as HTMLDetailsElement).open)}>
      <summary>{t("historyTitle")}</summary>
      {error && <p className="alert" role="alert">{error}</p>}
      {open && !rows && !error && <p className="muted small" role="status">{t("loading")}</p>}
      {rows?.length === 0 && <p className="muted small">{t("historyEmpty")}</p>}
      {rows && rows.length > 0 && (
        <div className="table-wrap" tabIndex={0} role="region" aria-label={t("historyTitle")}>
          <table>
            <caption className="sr-only">{t("historyTitle")}</caption>
            <thead>
              <tr>
                <th scope="col">{t("historyWhen")}</th>
                <th scope="col">{t("historyWhat")}</th>
                <th scope="col">{t("historyProduct")}</th>
                <th scope="col" className="num">{t("historyLicenses")}</th>
                <th scope="col">{t("historyWho")}</th>
                <th scope="col">{t("historyResult")}</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.id}>
                  <td>{format.dateTime(r.occurredAt)}</td>
                  <td>{t(`historyAction.${r.action}`)}</td>
                  <td>{r.productName ?? "—"}{r.orderNumber && <><br /><span className="muted small">{r.orderNumber}</span></>}</td>
                  <td className="num">{r.quantityBefore ?? "—"} → {r.quantityAfter ?? "—"}</td>
                  <td>{r.actorName ?? t(`historySource.${r.source}`)}</td>
                  <td>{t(`historyResultValue.${r.result}`)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </details>
  );
}

function SubscriptionCard({ sub, sync, onResult }: { sub: Subscription; sync: SubscriptionSyncStatus | null; onResult: (ok: boolean, text: string, toCart?: boolean) => void }) {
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
  // SYNC-ONLINE-01: the customer admin's confirmation applies it in Microsoft right away (self-service direct execution).
  const direct = sync?.selfServiceDirect === true;
  const minutes = sync?.expectedPropagationMinutes ?? 5;

  /** The notice after a change or cancellation was requested, by what the API did with it. */
  function sentText(order: Order, values: { number: string; from: number; to: number }) {
    if (order.selfServiceApproved) return t("directSent", { minutes });
    if (order.selfServiceHoldCode) return t("directHeld", values);
    return order.status === "PendingCustomerApproval" ? t("qtySentForApproval", values) : t("qtySent", values);
  }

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
      onResult(true, sentText(order, { number: order.number, from: sub.quantity, to: qty }), false);
    } catch (e) {
      onResult(false, errorMessage(e), false);
    } finally {
      setBusy(false);
      await subsCache.invalidate();
    }
  }

  /** SYNC-ONLINE-01: with direct execution, a cancellation is its own request applied at once (not through the cart). */
  async function sendCancellation() {
    setConfirmCancel(false);
    setBusy(true);
    try {
      const order = await api.cancelSubscription(organizationId!, sub.id);
      onResult(true, order.selfServiceApproved ? t("directSent", { minutes }) : t("cancelSent", { number: order.number }), false);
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
          {/* QTY-REJECT-01: a rejected change never touches the subscription; say so plainly. */}
          <strong>{change.code === "subscription-quantity-rejected"
            ? t("qtyRejected", { to: change.newQuantity, current: sub.quantity })
            : t("qtyStatus", { state: change.state, to: change.newQuantity })}</strong>
          <span className="muted small">{t.rich("qtyStatusOrder", { number: change.orderNumber, link: (chunks) => <Link href={`/portal/orders/${change.orderId}`}>{chunks}</Link> })}</span>
          {changeCode && <span className="small">{errors(`codes.${changeCode}`)}</span>}
          {isPropagating(sub) && <span className="small">{t("propagating", { minutes })}</span>}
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
          title={direct ? t("directTitle") : t("qtyTitle")}
          open={confirmChange}
          wide
          confirmLabel={direct ? t("directConfirm") : increase ? t("qtyConfirmIncrease", { quantity: qty }) : t("qtyConfirmDecrease", { quantity: qty })}
          cancelLabel={direct ? t("directCancel") : undefined}
          // Same explicit acceptance as the cart (CART-TERMS-01): recorded with the user, time and terms version.
          acknowledge={increase ? cart("acceptPurchaseTerms") : t("qtyAcknowledgeReduce", { quantity: qty })}
          busy={busy}
          onClose={() => setConfirmChange(false)}
          onConfirm={() => void sendChange()}
        >
          <QuantityChangeTerms sub={sub} newQuantity={qty} until={until} windowOpen={reducible} />
          {direct && <DirectNotice />}
        </ConfirmDialog>
      )}
      <ConfirmDialog
        title={name ? t("cancelTitle", { name }) : t("cancelTitleGeneric")}
        open={confirmCancel}
        danger
        // QTY-REJECT-01: "Cancelar" must never be ambiguous next to cancelling a subscription.
        confirmLabel={direct ? t("cancelConfirmDirect") : t("addCancellation")}
        cancelLabel={t("keepSubscription")}
        acknowledge={t("cancelAcknowledge")}
        busy={busy}
        onClose={() => setConfirmCancel(false)}
        onConfirm={() => {
          if (direct) {
            void sendCancellation();
            return;
          }
          setConfirmCancel(false);
          void run((d) => api.requestCancellation(d, sub.id), t("cancellationAdded"));
        }}
      >
        <ul className="consequences">
          <li>{t("consequenceAccess", { count: sub.quantity })}</li>
          <li>{t("consequenceData")}</li>
          <li>{t("consequenceRefund", { date: until ?? "" })}</li>
          <li><strong>{t("consequenceDeadline", { date: until ?? "", remaining: remaining ?? "" })}</strong></li>
          <li>{direct ? t("consequenceApplyDirect") : t("consequenceApply")}</li>
        </ul>
        {/* QTY-REJECT-01: a cancellation is never applied by the customer's own confirmation: the partner approves it. */}
      </ConfirmDialog>
    </article>
  );
}

/** SYNC-ONLINE-01: what a direct change means: applied in Microsoft now, maybe not reversible, reductions only in the window. */
function DirectNotice() {
  const t = useTranslations("subscriptions");
  return (
    <div className="grace-notice warn" role="note">
      <strong>{t("directNoticeTitle")}</strong>
      <p>{t("directNoticeText")}</p>
    </div>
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
