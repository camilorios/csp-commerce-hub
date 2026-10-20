"use client";

import { useState } from "react";
import { formatDate } from "../../../../lib/format";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { SyncKind, SyncStatus } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

const kinds: Array<{ kind: SyncKind; label: string; help: string }> = [
  { kind: "Customers", label: "Clientes", help: "Crea o actualiza organizaciones desde la lista de clientes." },
  { kind: "Subscriptions", label: "Suscripciones", help: "Lee las suscripciones de cada cliente (o solo de la lista de prueba configurada)." },
  { kind: "Products", label: "Catálogo de productos", help: "Lee el catálogo de Partner Center para los países y vistas configurados." },
];

const statusTone: Record<SyncStatus, string> = {
  Pending: "warn", Running: "warn", Succeeded: "ok", CompletedWithErrors: "warn", Failed: "bad",
};

export default function SyncAdminPage() {
  const { api, me } = useSession();
  const runs = useLoader(isPartnerManager(me) ? () => api.syncRuns() : null, [api]);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  if (!isPartnerManager(me)) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

  async function start(kind: SyncKind, label: string) {
    setBusy(true);
    setMessage(null);
    try {
      await api.startSync(kind);
      setMessage({ ok: true, text: `Sincronización de ${label.toLowerCase()} iniciada. Actualiza para ver el progreso.` });
      runs.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <h1>Partner Center</h1>
      <p className="muted">Sincronización de solo lectura. Ninguna acción de esta página crea, modifica ni cancela nada en Microsoft.</p>
      <div className="grid">
        {kinds.map((k) => (
          <div key={k.kind} className="card">
            <h2 style={{ marginTop: 0 }}>{k.label}</h2>
            <p className="muted">{k.help}</p>
            <button className="primary" disabled={busy} onClick={() => start(k.kind, k.label)}>Sincronizar</button>
          </div>
        ))}
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      <h2>Ejecuciones recientes <button onClick={runs.reload}>Actualizar</button></h2>
      {runs.error && <p className="alert" role="alert">{runs.error}</p>}
      {runs.data?.length === 0 && <p className="muted">Aún no hay ejecuciones.</p>}
      {runs.data && runs.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">Tipo</th>
                <th scope="col">Estado</th>
                <th scope="col">Inicio</th>
                <th scope="col" className="num">Leídos</th>
                <th scope="col" className="num">Creados</th>
                <th scope="col" className="num">Actualizados</th>
                <th scope="col" className="num">Fallidos</th>
                <th scope="col">Error</th>
              </tr>
            </thead>
            <tbody>
              {runs.data.map((r) => (
                <tr key={r.id}>
                  <td>{r.kind}</td>
                  <td><span className={`badge ${statusTone[r.status]}`}>{r.status}</span></td>
                  <td>{formatDate(r.startedAt ?? r.createdAt)}</td>
                  <td className="num">{r.itemsRead}</td>
                  <td className="num">{r.itemsCreated}</td>
                  <td className="num">{r.itemsUpdated}</td>
                  <td className="num">{r.itemsFailed}</td>
                  <td>{r.error ?? "—"}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
