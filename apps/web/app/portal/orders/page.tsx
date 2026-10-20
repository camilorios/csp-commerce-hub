"use client";

import Link from "next/link";
import { StatusBadge } from "../../../components/StatusBadge";
import { formatDate, formatLocal, formatUsd } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

export default function OrdersPage() {
  const { api, organizationId } = useSession();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;
  const showLocal = orders.data?.some((o) => o.localCurrency) ?? false;

  return (
    <>
      <h1>Pedidos</h1>
      {orders.error && <p className="alert" role="alert">{orders.error}</p>}
      {orders.loading && <p className="muted" role="status">Cargando pedidos…</p>}
      {orders.data?.length === 0 && <p className="muted">Aún no hay pedidos. Empieza desde el <Link href="/portal/catalog">catálogo</Link>.</p>}
      {orders.data && orders.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">Pedido</th>
                <th scope="col">Estado</th>
                <th scope="col">Creado</th>
                <th scope="col" className="num">Líneas</th>
                <th scope="col" className="num">Total USD</th>
                {showLocal && <th scope="col" className="num">Total local</th>}
              </tr>
            </thead>
            <tbody>
              {orders.data.map((o) => (
                <tr key={o.id}>
                  <td><Link href={`/portal/orders/${o.id}`}>{o.number}</Link></td>
                  <td><StatusBadge status={o.status} /></td>
                  <td>{formatDate(o.createdAt)}</td>
                  <td className="num">{o.lines.length}</td>
                  <td className="num">{formatUsd(o.totalUsd)}</td>
                  {showLocal && <td className="num">{formatLocal(o.totalLocal, o.localCurrency)}</td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
