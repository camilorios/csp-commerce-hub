"use client";

import { ShoppingCart } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useState } from "react";
import { CartSummary } from "../../../components/CartSummary";
import { CartWhatHappens } from "../../../components/purchase/CartWhatHappens";
import { PageHeader } from "../../../components/ui/PageHeader";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { EmptyState } from "../../../components/ui/EmptyState";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import { ApiError } from "../../../lib/api";
import { useErrorMessage, useFormat, useLabels } from "../../../lib/i18n";
import { roleIn } from "../../../lib/permissions";
import { useSession } from "../../../lib/session";
import { isPercentLine, percentText } from "../../../lib/managedServices";
import { billingFrequency, termLines } from "../../../lib/subscriptions";
import type { Order } from "../../../lib/types";
import { useCartCache, useDraft, useSubscriptionSyncStatus } from "../../../lib/queries";

export default function CartPage() {
  const { api, me, organizationId } = useSession();
  const draft = useDraft();
  const sync = useSubscriptionSyncStatus();
  const cart = useCartCache();
  // Local result of the last action, tagged with its organization so switching organization never shows it.
  const [updated, setUpdated] = useState<{ organizationId: string; order: Order } | null>(null);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmSubmit, setConfirmSubmit] = useState(false);
  const t = useTranslations("cart");
  const common = useTranslations("common");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const order = (updated?.organizationId === organizationId ? updated.order : null) ?? draft.data;
  const isAdmin = roleIn(me, organizationId) === "CustomerAdmin";
  // SYNC-ONLINE-01: a customer admin's confirmation applies the order in Microsoft right away (self-service direct execution).
  const direct = isAdmin && sync.data?.selfServiceDirect === true;
  const sentText = (result: Order) => result.selfServiceApproved
    ? t("directSent", { minutes: sync.data?.expectedPropagationMinutes ?? 5 })
    : result.selfServiceHoldCode ? t("directHeld") : isAdmin ? t("sentToProvider") : t("sentForApproval");

  async function run(fn: () => Promise<Order>, ok: string | ((result: Order) => string)) {
    setBusy(true);
    setMessage(null);
    try {
      const result = await fn();
      setUpdated({ organizationId: result.organizationId, order: result });
      setMessage({ ok: true, text: typeof ok === "string" ? ok : ok(result) });
      cart.set(result);
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
      // MANAGED-02: a plan's percentage changed in the catalog: the API saved the new one on the cart, which is reloaded so the
      // customer reviews it and confirms by submitting again.
      if (e instanceof ApiError && e.problem?.code === "managed-plan-price-changed") {
        setUpdated(null);
        void cart.invalidate();
      }
    } finally {
      setBusy(false);
    }
  }

  const submitted = order && order.status !== "Draft";

  return (
    <>
      <PageHeader title={t("title")} context={<p>{t("lead")}</p>} />
      <ol className="flow" aria-label={t("flowLabel")}>
        <li className="done">{t("flowAdd")}</li>
        <li className={submitted ? "done" : "now"}>{t("flowSubmit")}</li>
        {!isAdmin && <li>{t("flowApprove")}</li>}
        <li>{t("flowReview")}</li>
        <li>{t("flowApply")}</li>
      </ol>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      {draft.loading && <p className="muted" role="status">{common("loading")}</p>}
      {draft.data === null && !draft.loading && !order && (
        <EmptyState icon={ShoppingCart} title={t("emptyTitle")}>
          <p className="mt-0">{t.rich("emptyText", {
            catalog: (chunks) => <Link href="/portal/catalog">{chunks}</Link>,
            subscriptions: (chunks) => <Link href="/portal/subscriptions">{chunks}</Link>,
          })}</p>
        </EmptyState>
      )}

      {order && order.status === "Draft" && (
        <div className="cart">
          <div className="card">
            {order.lines.length === 0 && <p className="muted">{t("noLines")}</p>}
            {order.lines.map((l) => (
              <div key={l.id} className="cart-line">
                {isPercentLine(l) ? (
                  <div>
                    <strong>{t("managedName", { line: lineNames(l.serviceLine ?? "Microsoft365"), name: l.itemName ?? t("product") })}</strong>
                    <div className="muted small">{t("managedDetail", { percent: percentText(l.percentOfStatement!), line: lineNames(l.percentBase ?? l.serviceLine ?? "Microsoft365") })}</div>
                  </div>
                ) : (
                <div>
                  <strong>{l.itemName ?? t("product")}</strong>
                  <div className="muted small">{labels.lineKind(l.kind)}{l.kind === "QuantityChange" && t("changeDetail", { from: l.previousQuantity ?? 0, to: l.quantity })}{l.kind === "NewSubscription" && t("newDetail", { quantity: l.quantity })}{l.kind === "Cancellation" && t("cancelDetail")}</div>
                </div>
                )}
                <div className="cart-line-end">
                  {l.kind === "NewSubscription" && !isPercentLine(l) && (
                    <LineQuantity quantity={l.quantity} disabled={busy}
                      onSave={(q) => run(() => api.updateLineQuantity(order, l.id, q), t("quantityUpdated"))} />
                  )}
                  {isPercentLine(l)
                    ? <strong>{t("managedAmount", { percent: percentText(l.percentOfStatement!) })}</strong>
                    : <strong>{format.usd(l.lineTotalUsd)}</strong>}
                  <button className="link" disabled={busy} onClick={() => run(() => api.removeLine(order, l.id), t("removed"))}>{t("remove")}</button>
                </div>
              </div>
            ))}
          </div>
          <aside className="card summary">
            <h2>{t("summary")}</h2>
            <CartSummary order={order} />
            <p className="muted small">{t("pricesNote")}</p>
            {order.lines.length > 0 && <CartWhatHappens order={order} direct={direct} isAdmin={isAdmin} />}
            <button className="primary block" disabled={busy || order.lines.length === 0} onClick={() => setConfirmSubmit(true)}>
              {t("reviewAndSubmit")}
            </button>
            {order.lines.length === 0 && <p className="muted small">{t("submitDisabledEmpty")}</p>}
            <p className="muted small">{t("orderNumber", { number: order.number })}</p>
          </aside>
        </div>
      )}

      {order && order.status === "Draft" && (
        <ConfirmDialog
          title={direct ? t("directTitle") : t("reviewTitle")}
          open={confirmSubmit}
          confirmLabel={direct ? t("directConfirm") : t("submitOrder")}
          cancelLabel={direct ? t("directCancel") : undefined}
          acknowledge={termLines(order).length > 0 ? t("acceptPurchaseTerms") : t("acceptTerms")}
          busy={busy}
          wide={termLines(order).length > 0}
          onClose={() => setConfirmSubmit(false)}
          onConfirm={() => {
            setConfirmSubmit(false);
            // The ticked box is the explicit acceptance the API records with the user and time (CART-TERMS-01).
            void run(() => api.submit(order, termLines(order).length > 0), sentText);
          }}
        >
          {termLines(order).length > 0 ? <PurchaseTerms order={order} /> : (
            <ul className="plain review-lines">
              {order.lines.map((l) => (
                isPercentLine(l)
                  ? <li key={l.id}><span>{t("managedName", { line: lineNames(l.serviceLine ?? "Microsoft365"), name: l.itemName ?? t("product") })}</span><strong>{t("managedAmount", { percent: percentText(l.percentOfStatement!) })}</strong></li>
                  : <li key={l.id}><span>{l.itemName ?? t("product")} · {labels.lineKind(l.kind)}{l.kind !== "Cancellation" ? ` · ${l.quantity}` : ""}</span><strong>{format.usd(l.lineTotalUsd)}</strong></li>
              ))}
            </ul>
          )}
          <CartSummary order={order} />
          {termLines(order).length === 0 && <p className="muted small">{t("commitmentNote")}</p>}
          {direct && <div className="grace-notice warn" role="note"><p className="mt-0">{t("directNotice")}</p></div>}
        </ConfirmDialog>
      )}

      {submitted && (
        <div className="card">
          <h2>{t("submittedTitle", { number: order.number })}</h2>
          <p>{t.rich("followStatus", { link: (chunks) => <Link href={`/portal/orders/${order.id}`}>{chunks}</Link> })}</p>
        </div>
      )}
    </>
  );
}

/**
 * "¿Estás seguro de tu compra?" (CART-TERMS-01): the billing conditions of each term line (licenses, billing frequency
 * and term length) and the NCE 7-day cancellation period, which the customer accepts with the dialog's checkbox.
 */
function PurchaseTerms({ order }: { order: Order }) {
  const t = useTranslations("cart");
  const format = useFormat();
  const labels = useLabels();
  const lines = termLines(order);
  return (
    <>
      <p className="mt-0">{t("termsLead")}</p>
      {/* Focusable so the table can be scrolled with the keyboard on narrow screens. */}
      <div className="table-wrap" tabIndex={0} role="region" aria-label={t("termsCaption")}>
        <table className="terms-table">
          <caption className="sr-only">{t("termsCaption")}</caption>
          <thead>
            <tr>
              <th scope="col">{t("colProduct")}</th>
              <th scope="col" className="num">{t("colLicenses")}</th>
              <th scope="col">{t("colFrequency")}</th>
              <th scope="col">{t("colTerm")}</th>
              <th scope="col" className="num">{t("colCharge")}</th>
            </tr>
          </thead>
          <tbody>
            {lines.map((l) => (
              <tr key={l.id}>
                <th scope="row">{l.itemName ?? t("product")}{l.kind !== "NewSubscription" && <div className="muted small">{labels.lineKind(l.kind)}</div>}</th>
                <td className="num">{l.kind === "QuantityChange" ? t("licensesChange", { from: l.previousQuantity ?? 0, to: l.quantity }) : l.quantity}</td>
                <td>{t("frequency", { frequency: billingFrequency(l.termDuration, l.billingCycle) })}</td>
                <td>{t("termLength", { term: l.termDuration ?? "none" })}</td>
                <td className="num">{format.usd(l.lineTotalUsd)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {lines.length < order.lines.length && <p className="muted small">{t("otherLines")}</p>}
      <div className="grace-notice" role="note">
        <strong>{t("graceTitle")}</strong>
        <p>{t("graceText")}</p>
      </div>
    </>
  );
}

/** Quantity of a cart line, saved when the user confirms a valid new value. */
function LineQuantity({ quantity, disabled, onSave }: { quantity: number; disabled: boolean; onSave: (quantity: number) => void }) {
  const [value, setValue] = useState<number | null>(quantity);
  const t = useTranslations("cart");
  return (
    <div className="line-quantity">
      <QuantityInput value={value ?? quantity} min={1} max={10_000} label={t("quantity")} onChange={setValue} disabled={disabled} />
      {value !== null && value !== quantity && <button className="link" disabled={disabled} onClick={() => onSave(value)}>{t("save")}</button>}
    </div>
  );
}
