"use client";

import Link from "next/link";
import { isPartnerManager } from "../../lib/permissions";
import { useSession } from "../../lib/session";
import { useLoader } from "../../lib/useLoader";

export default function Dashboard() {
  const { api, me, organizationId } = useSession();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const queue = useLoader(isPartnerManager(me) ? () => api.partnerQueue() : null, [api]);

  const pendingMine = orders.data?.filter((o) => o.status === "PendingCustomerApproval").length ?? 0;
  const drafts = orders.data?.filter((o) => o.status === "Draft").length ?? 0;

  return (
    <>
      <h1>Hola{me.name ? `, ${me.name}` : ""}</h1>
      {me.organizations.length === 0 && !me.isPartnerStaff && (
        <p className="alert" role="alert">Tu cuenta aún no está asociada a ninguna organización. Contacta a tu administrador.</p>
      )}
      <div className="grid">
        {organizationId && (
          <>
            <div className="card kpi"><strong>{drafts}</strong> pedidos en borrador <Link href="/portal/orders">Ver</Link></div>
            <div className="card kpi"><strong>{pendingMine}</strong> pendientes de aprobación del cliente <Link href="/portal/orders">Ver</Link></div>
            <div className="card kpi"><strong>Catálogo</strong> <Link href="/portal/catalog">Explorar productos</Link></div>
          </>
        )}
        {isPartnerManager(me) && (
          <div className="card kpi"><strong>{queue.data?.length ?? "…"}</strong> pedidos en revisión del partner <Link href="/portal/approvals">Revisar</Link></div>
        )}
      </div>
      {(orders.error || queue.error) && <p className="alert" role="alert">{orders.error ?? queue.error}</p>}
      <p className="muted">
        Las compras aprobadas quedan registradas como solicitudes. El aprovisionamiento en Microsoft todavía no está habilitado.
      </p>
    </>
  );
}
