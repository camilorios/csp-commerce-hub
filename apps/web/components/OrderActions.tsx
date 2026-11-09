"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { useState } from "react";
import type { Api } from "../lib/api";
import { availableActions } from "../lib/permissions";
import type { Me, Order } from "../lib/types";
import { useErrorMessage } from "../lib/i18n";
import { termLines } from "../lib/subscriptions";

interface Props {
  api: Api;
  me: Me;
  order: Order;
  onChange: (order: Order) => void;
}

/** Workflow buttons for one order; only actions the caller may perform are shown. */
export function OrderActions({ api, me, order, onChange }: Props) {
  const [reason, setReason] = useState("");
  const [rejecting, setRejecting] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const actions = availableActions(order, me);
  const t = useTranslations("orderActions");
  const common = useTranslations("common");
  const errorMessage = useErrorMessage();

  async function run(fn: () => Promise<Order>) {
    setBusy(true);
    setError(null);
    try {
      onChange(await fn());
      setRejecting(false);
      setReason("");
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  if (actions.filter((a) => a !== "edit").length === 0) return null;

  return (
    <section aria-label={t("label")}>
      <div className="actions">
        {/* Term licenses are submitted from the cart, where the purchase conditions are shown and accepted (CART-TERMS-01). */}
        {actions.includes("submit") && termLines(order).length > 0 && (
          <Link className="button primary" href="/portal/cart">{t("reviewInCart")}</Link>
        )}
        {actions.includes("submit") && termLines(order).length === 0 && (
          <button className="primary" disabled={busy} onClick={() => run(() => api.submit(order))}>{t("submit")}</button>
        )}
        {actions.includes("approveAsCustomer") && (
          <button className="primary" disabled={busy} onClick={() => run(() => api.approveAsCustomer(order))}>{t("approve")}</button>
        )}
        {actions.includes("approveAsPartner") && (
          <button className="primary" disabled={busy} onClick={() => run(() => api.approveAsPartner(order))}>{t("approvePartner")}</button>
        )}
        {actions.includes("reject") && !rejecting && (
          <button className="danger" disabled={busy} onClick={() => setRejecting(true)}>{t("reject")}</button>
        )}
        {actions.includes("cancel") && (
          <button disabled={busy} onClick={() => run(() => api.cancel(order))}>{t("cancel")}</button>
        )}
      </div>
      {rejecting && (
        <form
          className="actions mt-3"
          onSubmit={(e) => { e.preventDefault(); void run(() => api.reject(order, reason)); }}
        >
          <label className="grow-wide">
            {t("reason")}
            <textarea required minLength={10} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} aria-describedby="reject-hint" />
          </label>
          <span id="reject-hint" className="muted small">{t("reasonHint")}</span>
          <button type="submit" className="danger" disabled={busy || reason.trim().length < 10}>{t("confirmReject")}</button>
          <button type="button" onClick={() => setRejecting(false)}>{common("back")}</button>
        </form>
      )}
      {error && <p className="alert" role="alert">{error}</p>}
    </section>
  );
}
