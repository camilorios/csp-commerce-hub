"use client";

import { useState } from "react";
import type { Api } from "../lib/api";
import { availableActions } from "../lib/permissions";
import type { Me, Order } from "../lib/types";
import { errorMessage } from "../lib/useLoader";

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
    <section aria-label="Acciones del pedido">
      <div className="actions">
        {actions.includes("submit") && (
          <button className="primary" disabled={busy} onClick={() => run(() => api.submit(order))}>Enviar para aprobación</button>
        )}
        {actions.includes("approveAsCustomer") && (
          <button className="primary" disabled={busy} onClick={() => run(() => api.approveAsCustomer(order))}>Aprobar</button>
        )}
        {actions.includes("approveAsPartner") && (
          <button className="primary" disabled={busy} onClick={() => run(() => api.approveAsPartner(order))}>Aprobar (partner)</button>
        )}
        {actions.includes("reject") && !rejecting && (
          <button className="danger" disabled={busy} onClick={() => setRejecting(true)}>Rechazar…</button>
        )}
        {actions.includes("cancel") && (
          <button disabled={busy} onClick={() => run(() => api.cancel(order))}>Cancelar pedido</button>
        )}
      </div>
      {rejecting && (
        <form
          className="actions" style={{ marginTop: "0.75rem" }}
          onSubmit={(e) => { e.preventDefault(); void run(() => api.reject(order, reason)); }}
        >
          <label style={{ flex: "1 1 20rem" }}>
            Motivo del rechazo
            <textarea required minLength={10} rows={2} value={reason} onChange={(e) => setReason(e.target.value)} aria-describedby="reject-hint" />
          </label>
          <span id="reject-hint" className="muted small">El cliente verá este motivo (mínimo 10 caracteres).</span>
          <button type="submit" className="danger" disabled={busy || reason.trim().length < 10}>Confirmar rechazo</button>
          <button type="button" onClick={() => setRejecting(false)}>Volver</button>
        </form>
      )}
      {error && <p className="alert" role="alert">{error}</p>}
    </section>
  );
}
