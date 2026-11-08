"use client";

import Link from "next/link";
import { useState } from "react";
import { ensureDraft } from "../../../lib/api";
import { formatDate, formatUsd, termLabel } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import { ConfirmDialog } from "../../../components/ui/ConfirmDialog";
import { QuantityInput } from "../../../components/ui/QuantityInput";
import type { Refundable, Subscription } from "../../../lib/types";
import { useCartCache, useSubscriptions } from "../../../lib/queries";
import { errorMessage } from "../../../lib/useLoader";

const canReduce = (s: Subscription) => s.cancellationAllowedUntilDate !== null && new Date(s.cancellationAllowedUntilDate) > new Date();

export default function SubscriptionsPage() {
  const { organizationId } = useSession();
  const subs = useSubscriptions();
  const cart = useCartCache();
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [search, setSearch] = useState("");

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  const term = search.trim().toLowerCase();
  const visible = (subs.data ?? []).filter((s) => !term || (s.friendlyName ?? s.offerName ?? "").toLowerCase().includes(term));
  const active = visible.filter((s) => s.status === "active" && !s.missingFromSourceSince);
  const inactive = visible.filter((s) => !(s.status === "active" && !s.missingFromSourceSince));

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Mis suscripciones</h1>
          <p className="muted">Sube o baja licencias, o cancela. Cada cambio se agrega al <Link href="/portal/cart">carrito</Link> y se aplica en Microsoft cuando se aprueba.</p>
        </div>
        <label className="search">
          <span className="sr-only">Buscar suscripciones</span>
          <input type="search" placeholder="Buscar…" value={search} onChange={(e) => setSearch(e.target.value)} />
        </label>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text} {message.ok && <Link href="/portal/cart">Ver carrito →</Link>}</p>}</div>
      {subs.error && <p className="alert" role="alert">{subs.error}</p>}
      {subs.loading && <p className="muted" role="status">Cargando suscripciones…</p>}
      {subs.data?.length === 0 && <div className="empty card"><h2>Aún no tienes suscripciones</h2><p className="muted">Compra en el <Link href="/portal/catalog">marketplace</Link>.</p></div>}

      <div className="sub-grid">
        {active.map((s) => <SubscriptionCard key={s.id} sub={s} onResult={(ok, text) => { setMessage({ ok, text }); if (ok) void cart.invalidate(); }} />)}
      </div>
      {inactive.length > 0 && (
        <>
          <h2>Inactivas</h2>
          <div className="sub-grid">
            {inactive.map((s) => (
              <article key={s.id} className="sub-card inactive">
                <h3>{s.friendlyName ?? s.offerName}</h3>
                <span className="badge bad">{s.missingFromSourceSince ? "No encontrada en Microsoft" : s.status}</span>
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
        <span className="badge ok">Activa</span>
      </div>
      <p className="muted small">{termLabel(sub.termDuration, sub.billingCycle)}{sub.autoRenewEnabled ? " · renovación automática" : ""}{sub.isTrial ? " · prueba" : ""}</p>
      {sub.unitPriceUsd != null && (
        <p className="sub-cost">
          <strong>{formatUsd(sub.unitPriceUsd * sub.quantity)}</strong> <span className="muted small">{cycleText(sub.billingCycle)} · {formatUsd(sub.unitPriceUsd)} por licencia</span>
        </p>
      )}
      <div className="sub-qty">
        <div>
          <span className="big">{sub.quantity}</span>
          <span className="muted"> licencias</span>
        </div>
        <QuantityInput value={qty} min={sub.minQuantity ?? 1} max={sub.maxQuantity ?? 10_000} label="Nueva cantidad" onChange={setQty} />
      </div>
      <p className="muted small">
        Fin del compromiso: {formatDate(sub.commitmentEndDate)}
        <br />
        {reducible ? `Puedes reducir o cancelar hasta el ${formatDate(sub.cancellationAllowedUntilDate)}.` : "Ventana de reducción cerrada: solo puedes subir licencias."}
      </p>
      {!reducible && !refundable && (
        <button className="link small" disabled={checking} onClick={checkRefundable}>{checking ? "Consultando…" : "¿Agregaste licencias hace poco? Ver cuántas puedes quitar"}</button>
      )}
      {refundable && !reducible && (
        <p className="muted small">
          {refundable.reducibleQuantity > 0
            ? `Puedes quitar hasta ${refundable.reducibleQuantity} licencias agregadas recientemente (mínimo ${minimum}).`
            : "No hay licencias recientes que se puedan quitar."}
          {refundable.windows.map((w) => <span key={w.allowedUntil}><br />{w.quantity} hasta el {formatDate(w.allowedUntil)}</span>)}
        </p>
      )}
      {sub.unitPriceUsd != null && !invalid && qty !== sub.quantity && (
        <p className={`cost-preview ${qty > sub.quantity ? "up" : "down"}`} aria-live="polite">
          Nuevo cargo estimado: {qty > sub.quantity ? "+" : "−"}{formatUsd(Math.abs(qty - sub.quantity) * sub.unitPriceUsd)} {cycleText(sub.billingCycle)}
          <span className="muted small"> (prorrateado en el periodo actual)</span>
        </p>
      )}
      {blocked && <p className="alert small">{refundable ? `No puedes bajar de ${minimum} licencias.` : "Fuera de la ventana de Microsoft solo puedes subir licencias, salvo las agregadas recientemente."}</p>}
      <div className="actions">
        <button className="primary" disabled={busy || invalid || qty === sub.quantity || blocked}
          onClick={() => run((d) => api.requestQuantityChange(d, sub.id, qty), `Cambio a ${qty} licencias agregado al carrito.`)}>
          {qty > sub.quantity ? `Subir a ${qty}` : qty < sub.quantity ? `Bajar a ${qty}` : "Cambiar licencias"}
        </button>
        {reducible && (
          <button className="danger" disabled={busy} onClick={() => setConfirmCancel(true)}>Cancelar…</button>
        )}
      </div>
      <ConfirmDialog
        title={`Cancelar ${sub.friendlyName ?? sub.offerName ?? "la suscripción"}`}
        open={confirmCancel}
        danger
        confirmLabel="Agregar cancelación al carrito"
        acknowledge="Entiendo que pierdo el acceso a estas licencias"
        busy={busy}
        onClose={() => setConfirmCancel(false)}
        onConfirm={() => { setConfirmCancel(false); void run((d) => api.requestCancellation(d, sub.id), "Cancelación agregada al carrito."); }}
      >
        <ul className="consequences">
          <li>Los {sub.quantity} usuarios pierden el acceso cuando Microsoft procese la cancelación.</li>
          <li>Microsoft conserva los datos unos 30 días; después pueden borrarse definitivamente. Respáldalos antes.</li>
          <li>Recibes un reembolso prorrateado porque estás dentro de la ventana de cancelación (hasta el {formatDate(sub.cancellationAllowedUntilDate)}).</li>
          <li>La cancelación se aplica cuando envías el pedido y lo aprueban.</li>
        </ul>
      </ConfirmDialog>
    </article>
  );
}

function cycleText(cycle: string | null): string {
  return cycle === "annual" ? "al año" : cycle === "triennial" ? "cada 3 años" : "al mes";
}
