"use client";

import Link from "next/link";
import { isPartnerManager } from "../../../lib/permissions";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

const steps = [
  { href: "/portal/admin/sync", title: "Sincroniza Partner Center", text: "Trae clientes, suscripciones y productos desde Microsoft. Es solo lectura." },
  { href: "/portal/admin/catalog", title: "Construye el catálogo y precios", text: "Sube la lista de precios NCE de Partner Center, elige las licencias más vendidas y publícalas." },
  { href: "/portal/admin/organizations", title: "Da acceso a los clientes", text: "Vincula usuarios de cada tenant como Administrador o Usuario, o aprueba sus solicitudes." },
  { href: "/portal", title: "Compra como cliente", text: "Entra al portal de autoservicio, agrega productos al carrito y envía el pedido." },
  { href: "/portal/admin/approvals", title: "Aprueba y aprovisiona", text: "Revisa el pedido, simúlalo (DryRun) y aprovisiónalo en Microsoft." },
  { href: "/portal/admin/billing", title: "Factura", text: "Importa la conciliación de Microsoft, genera estados de cuenta y apruébalos." },
];

export default function ConsoleHome() {
  const { api, me } = useSession();
  const queue = useLoader(isPartnerManager(me) ? () => api.partnerQueue() : null, [api]);

  if (!me.isPartnerStaff) return <p className="alert" role="alert">Esta consola es solo para el equipo del partner.</p>;

  return (
    <>
      <h1>Consola del partner</h1>
      <p className="muted">
        Aquí administras la plataforma: catálogo, precios, clientes, aprobaciones y facturación. Tus clientes no ven esta área; ellos usan el
        {" "}<Link href="/portal">portal de autoservicio</Link>.
      </p>
      {isPartnerManager(me) && (
        <div className="grid">
          <Link className="card kpi" href="/portal/admin/approvals"><strong>{queue.data?.length ?? "…"}</strong> pedidos esperan tu revisión</Link>
        </div>
      )}
      {queue.error && <p className="alert" role="alert">{queue.error}</p>}
      <h2>Guía de prueba de punta a punta</h2>
      <ol className="steps">
        {steps.map((s) => (
          <li key={s.href}><Link href={s.href}><strong>{s.title}</strong></Link><span className="muted">{s.text}</span></li>
        ))}
      </ol>
    </>
  );
}
