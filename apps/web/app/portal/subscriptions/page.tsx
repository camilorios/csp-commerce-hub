"use client";

import { useState } from "react";
import { ensureDraft } from "../../../lib/api";
import { formatDate, termLabel } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import type { Subscription } from "../../../lib/types";
import { errorMessage, useLoader } from "../../../lib/useLoader";

function canReduce(s: Subscription): boolean {
  return s.cancellationAllowedUntilDate !== null && new Date(s.cancellationAllowedUntilDate) > new Date();
}

export default function SubscriptionsPage() {
  const { api, organizationId } = useSession();
  const subs = useLoader(organizationId ? () => api.subscriptions(organizationId) : null, [api, organizationId]);
  const [requested, setRequested] = useState<Record<string, number>>({});
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  async function request(s: Subscription) {
    const newQuantity = requested[s.id] ?? s.quantity;
    setBusy(true);
    setMessage(null);
    try {
      const draft = await ensureDraft(api, organizationId!);
      await api.requestQuantityChange(draft, s.id, newQuantity);
      setMessage({ ok: true, text: `Solicitud de cambio a ${newQuantity} licencias añadida al pedido ${draft.number}. Envíalo para aprobación.` });
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  async function requestCancellation(s: Subscription) {
    setBusy(true);
    setMessage(null);
    try {
      const draft = await ensureDraft(api, organizationId!);
      await api.requestCancellation(draft, s.id);
      setMessage({ ok: true, text: `Solicitud de cancelación de ${s.offerName} añadida al pedido ${draft.number}. Envíalo para aprobación.` });
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <h1>Suscripciones</h1>
      <p className="muted">Información sincronizada desde Microsoft Partner Center. Las reducciones de licencias solo son posibles dentro de la ventana de cancelación.</p>
      <div aria-live="polite">
        {message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}
        {subs.error && <p className="alert">{subs.error}</p>}
      </div>
      {subs.loading && <p className="muted" role="status">Cargando suscripciones…</p>}
      {subs.data?.length === 0 && <p className="muted">No hay suscripciones sincronizadas.</p>}
      {subs.data && subs.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">Oferta</th>
                <th scope="col">Estado</th>
                <th scope="col">Plazo</th>
                <th scope="col" className="num">Licencias</th>
                <th scope="col">Fin de compromiso</th>
                <th scope="col">Solicitar cambio</th>
              </tr>
            </thead>
            <tbody>
              {subs.data.map((s) => {
                const active = s.status === "active" && !s.missingFromSourceSince;
                const value = requested[s.id] ?? s.quantity;
                const blockedReduction = value < s.quantity && !canReduce(s);
                return (
                  <tr key={s.id}>
                    <td><strong>{s.friendlyName ?? s.offerName}</strong>{s.isTrial && <span className="badge">Prueba</span>}</td>
                    <td>
                      <span className={`badge ${active ? "ok" : "bad"}`}>{s.missingFromSourceSince ? "No encontrada en Microsoft" : s.status}</span>
                    </td>
                    <td>{termLabel(s.termDuration, s.billingCycle)}{s.autoRenewEnabled ? " · renovación automática" : ""}</td>
                    <td className="num">{s.quantity}</td>
                    <td>{formatDate(s.commitmentEndDate)}</td>
                    <td>
                      {active ? (
                        <div className="actions">
                          <input
                            type="number" min={1} style={{ width: "6rem" }} aria-label={`Nueva cantidad para ${s.offerName}`}
                            value={value} onChange={(e) => setRequested({ ...requested, [s.id]: Number(e.target.value) })}
                          />
                          <button disabled={busy || value === s.quantity || blockedReduction} onClick={() => request(s)}>Solicitar</button>
                          {blockedReduction && <span className="muted">Fuera de la ventana de reducción</span>}
                          {canReduce(s) && <button className="danger" disabled={busy} onClick={() => requestCancellation(s)}>Solicitar cancelación</button>}
                        </div>
                      ) : "—"}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
