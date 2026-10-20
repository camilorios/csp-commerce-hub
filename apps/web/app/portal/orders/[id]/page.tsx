"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useState } from "react";
import { OrderActions } from "../../../../components/OrderActions";
import { StatusBadge } from "../../../../components/StatusBadge";
import { formatDate, formatLocal, formatUsd } from "../../../../lib/format";
import { availableActions } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { Order } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

export default function OrderDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { api, me, organizationId } = useSession();
  const loaded = useLoader(organizationId ? () => api.order(organizationId, id) : null, [api, organizationId, id]);
  const catalog = useLoader(organizationId ? () => api.catalog(organizationId) : null, [api, organizationId]);
  // Local copy after an action; otherwise the loaded order.
  const [updated, setOrder] = useState<Order | null>(null);
  const [error, setError] = useState<string | null>(null);
  const order = updated?.id === id ? updated : loaded.data;

  if (loaded.error) return <p className="alert" role="alert">{loaded.error}</p>;
  if (!order) return <p className="muted" role="status">Cargando pedido…</p>;

  const names = new Map(catalog.data?.items.map((i) => [i.id, i.name]) ?? []);
  const editable = availableActions(order, me).includes("edit");

  async function remove(lineId: string) {
    setError(null);
    try {
      setOrder(await api.removeLine(order!, lineId));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <>
      <p><Link href="/portal/orders">← Pedidos</Link></p>
      <h1>Pedido {order.number} <StatusBadge status={order.status} /></h1>
      <dl className="grid">
        <div className="card"><dt className="muted">Creado</dt><dd>{formatDate(order.createdAt)}</dd></div>
        <div className="card"><dt className="muted">Enviado</dt><dd>{formatDate(order.submittedAt)}</dd></div>
        <div className="card"><dt className="muted">Total USD</dt><dd>{formatUsd(order.totalUsd)}</dd></div>
        {order.localCurrency && (
          <div className="card">
            <dt className="muted">Total {order.localCurrency}</dt>
            <dd>{formatLocal(order.totalLocal, order.localCurrency)}<div className="muted">Tipo de cambio {order.exchangeRateUsed} ({order.exchangeRateDate})</div></dd>
          </div>
        )}
      </dl>
      {order.rejectionReason && <p className="alert">Motivo del rechazo: {order.rejectionReason}</p>}

      <h2>Líneas</h2>
      {order.lines.length === 0 ? (
        <p className="muted">El pedido está vacío. Añade productos desde el <Link href="/portal/catalog">catálogo</Link>.</p>
      ) : (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">Producto</th>
                <th scope="col">Tipo</th>
                <th scope="col" className="num">Cantidad</th>
                <th scope="col" className="num">Precio unitario</th>
                <th scope="col" className="num">Total</th>
                {editable && <th scope="col"><span className="sr-only">Acción</span></th>}
              </tr>
            </thead>
            <tbody>
              {order.lines.map((l) => (
                <tr key={l.id}>
                  <td>{names.get(l.catalogItemId) ?? l.catalogItemId}</td>
                  <td>{l.kind === "NewSubscription" ? "Nueva suscripción" : "Cambio de cantidad"}</td>
                  <td className="num">{l.previousQuantity != null ? `${l.previousQuantity} → ${l.quantity}` : l.quantity}</td>
                  <td className="num">{formatUsd(l.unitPriceUsd)}</td>
                  <td className="num">{formatUsd(l.lineTotalUsd)}</td>
                  {editable && <td><button onClick={() => remove(l.id)} aria-label={`Quitar línea ${names.get(l.catalogItemId) ?? ""}`}>Quitar</button></td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {error && <p className="alert" role="alert">{error}</p>}
      <h2>Acciones</h2>
      <OrderActions api={api} me={me} order={order} onChange={setOrder} />
      {order.status === "Approved" && (
        <p className="notice">Pedido aprobado. El aprovisionamiento en Microsoft se habilitará en una fase posterior.</p>
      )}
    </>
  );
}
