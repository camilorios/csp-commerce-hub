"use client";

import { PackageOpen } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useState } from "react";
import { ensureDraft } from "../../../lib/api";
import { useErrorMessage, useFormat, useLabels } from "../../../lib/i18n";
import { useSession } from "../../../lib/session";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { EmptyState } from "../../../components/ui/EmptyState";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import type { Refundable, Subscription } from "../../../lib/types";
import { useCartCache, useSubscriptions } from "../../../lib/queries";

const canReduce = (s: Subscription) => s.cancellationAllowedUntilDate !== null && new Date(s.cancellationAllowedUntilDate) > new Date();

export default function SubscriptionsPage() {
  const { organizationId } = useSession();
  const subs = useSubscriptions();
  const cart = useCartCache();
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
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
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text} {message.ok && <Link href="/portal/cart">{t("viewCart")}</Link>}</p>}</div>
      {subs.error && <p className="alert" role="alert">{subs.error}</p>}
      {subs.loading && <p className="muted" role="status">{t("loading")}</p>}
      {subs.data?.length === 0 && <EmptyState icon={PackageOpen} title={t("emptyTitle")}><p className="mt-0">{t.rich("emptyText", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</p></EmptyState>}

      <div className="sub-grid">
        {active.map((s) => <SubscriptionCard key={s.id} sub={s} onResult={(ok, text) => { setMessage({ ok, text }); if (ok) void cart.invalidate(); }} />)}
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

function SubscriptionCard({ sub, onResult }: { sub: Subscription; onResult: (ok: boolean, text: string) => void }) {
  const { api, organizationId } = useSession();
  const [qtyInput, setQty] = useState<number | null>(sub.quantity);
  const qty = qtyInput ?? sub.quantity;
  const invalid = qtyInput === null;
  const [busy, setBusy] = useState(false);
  const [refundable, setRefundable] = useState<Refundable | null>(null);
  const [confirmCancel, setConfirmCancel] = useState(false);
  const [checking, setChecking] = useState(false);
  const reducible = canReduce(sub);
  const t = useTranslations("subscriptions");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();
  const cycleText = (cycle: string | null) => t("perCycle", { cycle: cycle ?? "monthly" });
  const name = sub.friendlyName ?? sub.offerName;
  // After the general window, only licenses added recently (each with its own window) can be removed.
  const minimum = refundable ? refundable.currentQuantity - refundable.reducibleQuantity : sub.quantity;
  const blocked = qty < sub.quantity && !reducible && qty < minimum;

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

  return (
    <article className="sub-card">
      <div className="sub-head">
        <h3>{sub.friendlyName ?? sub.offerName}</h3>
        <span className="badge ok">{t("active")}</span>
      </div>
      <p className="muted small">{labels.termAndCycle(sub.termDuration, sub.billingCycle)}{sub.autoRenewEnabled ? t("autoRenewSuffix") : ""}{sub.isTrial ? t("trialSuffix") : ""}</p>
      {sub.unitPriceUsd != null && (
        <p className="sub-cost">
          <strong>{format.usd(sub.unitPriceUsd * sub.quantity)}</strong> <span className="muted small">{cycleText(sub.billingCycle)} · {t("perLicense", { price: format.usd(sub.unitPriceUsd) })}</span>
        </p>
      )}
      <div className="sub-qty">
        <div>
          <span className="big">{sub.quantity}</span>
          <span className="muted"> {t("licensesUnit", { count: sub.quantity })}</span>
        </div>
        <QuantityInput value={qty} min={sub.minQuantity ?? 1} max={sub.maxQuantity ?? 10_000} label={t("newQuantity")} onChange={setQty} />
      </div>
      <p className="muted small">
        {t("commitmentEnd", { date: format.date(sub.commitmentEndDate) })}
        <br />
        {reducible ? t("canReduceUntil", { date: format.date(sub.cancellationAllowedUntilDate) }) : t("windowClosed")}
      </p>
      {!reducible && !refundable && (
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
      {sub.unitPriceUsd != null && !invalid && qty !== sub.quantity && (
        <p className={`cost-preview ${qty > sub.quantity ? "up" : "down"}`} aria-live="polite">
          {t("newCharge")} {qty > sub.quantity ? "+" : "−"}{format.usd(Math.abs(qty - sub.quantity) * sub.unitPriceUsd)} {cycleText(sub.billingCycle)}
          <span className="muted small"> {t("prorated")}</span>
        </p>
      )}
      {blocked && <p className="alert small">{refundable ? t("belowMinimum", { minimum }) : t("outsideWindow")}</p>}
      <div className="actions">
        <button className="primary" disabled={busy || invalid || qty === sub.quantity || blocked}
          onClick={() => run((d) => api.requestQuantityChange(d, sub.id, qty), t("changeAdded", { quantity: qty }))}>
          {qty > sub.quantity ? t("increaseTo", { quantity: qty }) : qty < sub.quantity ? t("decreaseTo", { quantity: qty }) : t("changeLicenses")}
        </button>
        {reducible && (
          <button className="danger" disabled={busy} onClick={() => setConfirmCancel(true)}>{t("cancelEllipsis")}</button>
        )}
      </div>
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
          <li>{t("consequenceRefund", { date: format.date(sub.cancellationAllowedUntilDate) })}</li>
          <li>{t("consequenceApply")}</li>
        </ul>
      </ConfirmDialog>
    </article>
  );
}
