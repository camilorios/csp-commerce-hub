"use client";

import { ShoppingCart } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useState } from "react";
import { CartSummary } from "../../../components/CartSummary";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { EmptyState } from "../../../components/ui/EmptyState";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import { useErrorMessage, useFormat, useLabels } from "../../../lib/i18n";
import { roleIn } from "../../../lib/permissions";
import { useSession } from "../../../lib/session";
import type { Order } from "../../../lib/types";
import { useCartCache, useDraft } from "../../../lib/queries";

export default function CartPage() {
  const { api, me, organizationId } = useSession();
  const draft = useDraft();
  const cart = useCartCache();
  // Local result of the last action, tagged with its organization so switching organization never shows it.
  const [updated, setUpdated] = useState<{ organizationId: string; order: Order } | null>(null);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const [confirmSubmit, setConfirmSubmit] = useState(false);
  const t = useTranslations("cart");
  const common = useTranslations("common");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const order = (updated?.organizationId === organizationId ? updated.order : null) ?? draft.data;
  const isAdmin = roleIn(me, organizationId) === "CustomerAdmin";

  async function run(fn: () => Promise<Order>, ok: string) {
    setBusy(true);
    setMessage(null);
    try {
      const result = await fn();
      setUpdated({ organizationId: result.organizationId, order: result });
      setMessage({ ok: true, text: ok });
      cart.set(result);
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  const submitted = order && order.status !== "Draft";

  return (
    <>
      <h1>{t("title")}</h1>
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
                <div>
                  <strong>{l.itemName ?? t("product")}</strong>
                  <div className="muted small">{labels.lineKind(l.kind)}{l.kind === "QuantityChange" && t("changeDetail", { from: l.previousQuantity ?? 0, to: l.quantity })}{l.kind === "NewSubscription" && t("newDetail", { quantity: l.quantity })}{l.kind === "Cancellation" && t("cancelDetail")}</div>
                </div>
                <div className="cart-line-end">
                  {l.kind === "NewSubscription" && (
                    <LineQuantity quantity={l.quantity} disabled={busy}
                      onSave={(q) => run(() => api.updateLineQuantity(order, l.id, q), t("quantityUpdated"))} />
                  )}
                  <strong>{format.usd(l.lineTotalUsd)}</strong>
                  <button className="link" disabled={busy} onClick={() => run(() => api.removeLine(order, l.id), t("removed"))}>{t("remove")}</button>
                </div>
              </div>
            ))}
          </div>
          <aside className="card summary">
            <h2>{t("summary")}</h2>
            <CartSummary order={order} />
            <p className="muted small">{t("pricesNote")}</p>
            <button className="primary block" disabled={busy || order.lines.length === 0} onClick={() => setConfirmSubmit(true)}>
              {t("reviewAndSubmit")}
            </button>
            <p className="muted small">{t("orderNumber", { number: order.number })}</p>
          </aside>
        </div>
      )}

      {order && order.status === "Draft" && (
        <ConfirmDialog
          title={t("reviewTitle")}
          open={confirmSubmit}
          confirmLabel={t("submitOrder")}
          acknowledge={t("acceptTerms")}
          busy={busy}
          onClose={() => setConfirmSubmit(false)}
          onConfirm={() => { setConfirmSubmit(false); void run(() => api.submit(order), isAdmin ? t("sentToProvider") : t("sentForApproval")); }}
        >
          <ul className="plain review-lines">
            {order.lines.map((l) => (
              <li key={l.id}><span>{l.itemName ?? t("product")} · {labels.lineKind(l.kind)}{l.kind !== "Cancellation" ? ` · ${l.quantity}` : ""}</span><strong>{format.usd(l.lineTotalUsd)}</strong></li>
            ))}
          </ul>
          <CartSummary order={order} />
          <p className="muted small">{t("commitmentNote")}</p>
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
