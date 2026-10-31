"use client";

import { HelpCircle, Layers, ListChecks, Receipt, ShoppingCart } from "lucide-react";
import Link from "next/link";
import { useSession } from "../../lib/session";
import { useLoader } from "../../lib/useLoader";

export default function CustomerHome() {
  const { api, me, organizationId } = useSession();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const subs = useLoader(organizationId ? () => api.subscriptions(organizationId) : null, [api, organizationId]);
  const current = me.organizations.find((o) => o.id === organizationId);

  const inCart = orders.data?.find((o) => o.status === "Draft")?.lines.length ?? 0;
  const pending = orders.data?.filter((o) => o.status === "PendingCustomerApproval" || o.status === "PendingPartnerReview").length ?? 0;
  const active = subs.data?.filter((s) => s.status === "active").length ?? 0;

  if (me.organizations.length === 0) {
    return (
      <>
        <h1>Hola{me.name ? `, ${me.name}` : ""}</h1>
        {me.isPartnerStaff ? (
          <div className="card">
            <h2>Eres parte del equipo del partner</h2>
            <p>Tu cuenta no está asociada a ningún cliente, así que no tienes portal de autoservicio. Administra la plataforma desde la <Link href="/portal/admin">Consola del partner</Link>.</p>
          </div>
        ) : me.accessRequest?.status === "Pending" ? (
          <p className="notice" role="status">Solicitaste acceso a <strong>{me.accessRequest.organizationName}</strong>. Tu proveedor debe aprobarla; vuelve a iniciar sesión cuando te avisen.</p>
        ) : me.accessRequest?.status === "Rejected" ? (
          <p className="alert" role="alert">Tu solicitud de acceso a {me.accessRequest.organizationName} fue rechazada. Contacta a tu proveedor.</p>
        ) : (
          <p className="alert" role="alert">Tu cuenta no está asociada a ningún cliente de este portal. Pide acceso a tu proveedor (tu ID de usuario: <code>{me.objectId}</code>).</p>
        )}
      </>
    );
  }

  return (
    <>
      <h1>Hola{me.name ? `, ${me.name}` : ""}</h1>
      <p className="muted">Este es el portal de autoservicio de <strong>{current?.name}</strong>. Desde aquí compras licencias, ajustas las que tienes y consultas tu facturación.</p>
      <div className="tiles">
        <Link className="tile" href="/portal/catalog"><span className="tile-icon kind-m365" aria-hidden="true"><ShoppingCart size={20} /></span><strong>Comprar</strong><span>Explora el marketplace de Microsoft 365, Azure y software.</span></Link>
        <Link className="tile" href="/portal/solutions"><span className="tile-icon kind-azure" aria-hidden="true"><HelpCircle size={20} /></span><strong>¿Qué licencia necesito?</strong><span>Elige un caso de uso y te recomendamos las licencias y el servicio de implementación.</span></Link>
        <Link className="tile" href="/portal/subscriptions"><span className="tile-icon kind-azure" aria-hidden="true"><Layers size={20} /></span><strong>Mis suscripciones <span className="count-pill">{subs.data ? active : "…"}</span></strong><span>Sube o baja licencias, o cancela dentro de la ventana permitida.</span></Link>
        <Link className="tile" href="/portal/cart"><span className="tile-icon kind-software" aria-hidden="true"><ShoppingCart size={20} /></span><strong>Carrito <span className="count-pill">{orders.data ? inCart : "…"}</span></strong><span>Revisa los productos y cambios antes de enviarlos.</span></Link>
        <Link className="tile" href="/portal/orders"><span className="tile-icon" aria-hidden="true"><ListChecks size={20} /></span><strong>Pedidos en curso <span className="count-pill">{orders.data ? pending : "…"}</span></strong><span>Sigue el estado de tus compras y aprueba las de tu equipo.</span></Link>
        <Link className="tile" href="/portal/statements"><span className="tile-icon" aria-hidden="true"><Receipt size={20} /></span><strong>Facturación</strong><span>Consulta tus estados de cuenta mensuales en USD.</span></Link>
      </div>
      {(orders.error || subs.error) && <p className="alert" role="alert">{orders.error ?? subs.error}</p>}
      <h2>¿Cómo funciona?</h2>
      <ol className="flow">
        <li>Agregas productos o cambios de licencias al carrito</li>
        <li>Envías el pedido{current?.role !== "CustomerAdmin" && " y un administrador de tu empresa lo aprueba"}</li>
        <li>Tu proveedor lo revisa</li>
        <li>Se aplica en tu tenant de Microsoft</li>
      </ol>
    </>
  );
}
