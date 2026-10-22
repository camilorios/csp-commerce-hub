"use client";

import { OrderActions } from "../../../../components/OrderActions";
import { formatDate, formatLocal, formatUsd } from "../../../../lib/format";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import { useLoader } from "../../../../lib/useLoader";

export default function ApprovalsPage() {
  const { api, me } = useSession();
  const queue = useLoader(isPartnerManager(me) ? () => api.partnerQueue() : null, [api]);

  if (!isPartnerManager(me)) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

  return (
    <>
      <h1>Aprobaciones del partner</h1>
      <p className="muted">Pedidos aprobados por el cliente y pendientes de revisión. Aprobar no aprovisiona en Microsoft.</p>
      {queue.error && <p className="alert" role="alert">{queue.error}</p>}
      {queue.loading && <p className="muted" role="status">Cargando…</p>}
      {queue.data?.length === 0 && <p className="muted">No hay pedidos pendientes.</p>}
      {queue.data?.map((o) => (
        <article key={o.id} className="card" style={{ marginBottom: "1rem" }}>
          <h2 style={{ marginTop: 0 }}>{o.number}</h2>
          <p>
            Enviado {formatDate(o.submittedAt)} · {o.lines.length} líneas · {formatUsd(o.totalUsd)}{o.localCurrency && ` · ${formatLocal(o.totalLocal, o.localCurrency)}`}
          </p>
          <OrderActions api={api} me={me} order={o} onChange={() => queue.reload()} />
        </article>
      ))}
    </>
  );
}
