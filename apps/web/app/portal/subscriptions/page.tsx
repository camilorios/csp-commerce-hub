"use client";

import Link from "next/link";
import { useState } from "react";
import { notifyCartChanged } from "../../../components/AppShell";
import { ensureDraft } from "../../../lib/api";
import { formatDate, termLabel } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import type { Refundable, Subscription } from "../../../lib/types";
import { errorMessage, useLoader } from "../../../lib/useLoader";

const canReduce = (s: Subscription) => s.cancellationAllowedUntilDate !== null && new Date(s.cancellationAllowedUntilDate) > new Date();

export default function SubscriptionsPage() {
  const { api, organizationId } = useSession();
  const subs = useLoader(organizationId ? () => api.subscriptions(organizationId) : null, [api, organizationId]);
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
        {active.map((s) => <SubscriptionCard key={s.id} sub={s} onResult={(ok, text) => { setMessage({ ok, text }); if (ok) notifyCartChanged(); }} />)}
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
  const [qty, setQty] = useState(sub.quantity);
  const [busy, setBusy] = useState(false);
  const [refundable, setRefundable] = useState<Refundable | null>(null);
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
      <div className="sub-qty">
        <div>
          <span className="big">{sub.quantity}</span>
          <span className="muted"> licencias</span>
        </div>
        <div className="stepper" role="group" aria-label="Nueva cantidad">
          <button type="button" aria-label="Menos" onClick={() => setQty(Math.max(1, qty - 1))}>−</button>
          <input inputMode="numeric" value={qty} aria-label="Nueva cantidad" onChange={(e) => setQty(Math.max(1, Number(e.target.value) || 1))} />
          <button type="button" aria-label="Más" onClick={() => setQty(qty + 1)}>+</button>
        </div>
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
      {blocked && <p className="alert small">{refundable ? `No puedes bajar de ${minimum} licencias.` : "Fuera de la ventana de Microsoft solo puedes subir licencias, salvo las agregadas recientemente."}</p>}
      <div className="actions">
        <button className="primary" disabled={busy || qty === sub.quantity || blocked}
          onClick={() => run((d) => api.requestQuantityChange(d, sub.id, qty), `Cambio a ${qty} licencias agregado al carrito.`)}>
          {qty > sub.quantity ? `Subir a ${qty}` : qty < sub.quantity ? `Bajar a ${qty}` : "Cambiar licencias"}
        </button>
        {reducible && (
          <button className="danger" disabled={busy} onClick={() => run((d) => api.requestCancellation(d, sub.id), "Cancelación agregada al carrito.")}>Cancelar</button>
        )}
      </div>
    </article>
  );
}
