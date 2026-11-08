"use client";

import { CalendarClock, CheckCircle2, HelpCircle, ListChecks, Receipt, ShoppingCart, Sparkles } from "lucide-react";
import Link from "next/link";
import { useState } from "react";
import { AccessRequestPanel } from "../../components/AccessRequestPanel";
import { usePortalConfig } from "../../components/Providers";
import { StatusBadge } from "../../components/StatusBadge";
import { EmptyState } from "../../components/ui/EmptyState";
import { awaitingMyApproval, isActive, latestStatement, monthlyEstimate, recentOrders, recommendations, upcomingRenewals } from "../../lib/dashboard";
import { formatDate, formatUsd } from "../../lib/format";
import { invoiceMonth } from "../../lib/invoice";
import { useCatalog, useSubscriptions } from "../../lib/queries";
import { useSession } from "../../lib/session";
import type { Order } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";

/** Customer home (Diagnóstico UX-10): what it costs, what renews soon, what waits on me, recent orders and suggestions. */
export default function CustomerHome() {
  const { api, me, refreshMe } = useSession();
  const config = usePortalConfig();

  if (me.organizations.length === 0) {
    return (
      <>
        <h1>Hola{me.name ? `, ${me.name}` : ""}</h1>
        {me.isPartnerStaff ? (
          <div className="card">
            <h2>Eres parte del equipo del partner</h2>
            <p>Tu cuenta no está asociada a ningún cliente, así que no tienes portal de autoservicio. Administra la plataforma desde la <Link href="/portal/admin">Consola del partner</Link>.</p>
          </div>
        ) : (
          <AccessRequestPanel me={me} api={api} supportEmail={config.brand.supportEmail} onSent={refreshMe} />
        )}
      </>
    );
  }
  return <Dashboard />;
}

function Dashboard() {
  const { api, me, organizationId } = useSession();
  const [now] = useState(() => new Date());
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const statements = useLoader(organizationId ? () => api.customerStatements(organizationId) : null, [api, organizationId]);
  const subs = useSubscriptions();
  const catalog = useCatalog();
  const current = me.organizations.find((o) => o.id === organizationId);
  const isAdmin = current?.role === "CustomerAdmin";

  const estimate = subs.data ? monthlyEstimate(subs.data) : null;
  const activeCount = subs.data?.filter(isActive).length ?? 0;
  const lastInvoice = statements.data ? latestStatement(statements.data) : null;
  const renewals = subs.data ? upcomingRenewals(subs.data, now) : null;
  const toApprove = orders.data ? awaitingMyApproval(orders.data, me) : null;
  const recent = orders.data ? recentOrders(orders.data) : null;
  const suggestions = subs.data && catalog.data ? recommendations(subs.data, catalog.data) : null;
  const errors = [orders.error, subs.error, statements.error].filter(Boolean);

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Hola{me.name ? `, ${me.name}` : ""}</h1>
          <p className="muted">Resumen de <strong>{current?.name}</strong>: costos, renovaciones y pedidos.</p>
        </div>
        <div className="actions">
          <Link className="button primary" href="/portal/catalog"><ShoppingCart size={16} aria-hidden="true" /> Comprar</Link>
          <Link className="button" href="/portal/solutions"><HelpCircle size={16} aria-hidden="true" /> ¿Qué licencia necesito?</Link>
        </div>
      </div>
      {errors.length > 0 && <p className="alert" role="alert">{errors[0]}</p>}

      <section className="dash-kpis" aria-label="Resumen">
        <div className="card kpi">
          <span className="eyebrow">Estimado mensual</span>
          {estimate ? <strong>{formatUsd(estimate.totalUsd)}</strong> : <span className="skeleton skeleton-line" aria-hidden="true" />}
          <span className="muted small">
            {estimate ? `${activeCount} ${activeCount === 1 ? "suscripción activa" : "suscripciones activas"}` : "Cargando…"}
            {estimate && estimate.unpriced > 0 && ` · ${estimate.unpriced} sin precio en el catálogo`}
          </span>
        </div>
        <Link className="card kpi" href="/portal/statements">
          <span className="eyebrow">Última factura</span>
          {statements.loading ? <span className="skeleton skeleton-line" aria-hidden="true" />
            : <strong>{lastInvoice ? formatUsd(lastInvoice.revenue) : "—"}</strong>}
          <span className="muted small">{statements.loading ? "Cargando…" : lastInvoice ? invoiceMonth(lastInvoice) : "Aún no hay facturas"}</span>
        </Link>
        <div className="card kpi">
          <span className="eyebrow">Renovaciones en 30 días</span>
          {renewals ? <strong>{renewals.length}</strong> : <span className="skeleton skeleton-line" aria-hidden="true" />}
          <span className="muted small">{renewals?.[0] ? `La próxima: ${formatDate(renewals[0].subscription.commitmentEndDate)}` : renewals ? "Ninguna próxima" : "Cargando…"}</span>
        </div>
        {isAdmin && (
          <div className="card kpi">
            <span className="eyebrow">Esperan tu aprobación</span>
            {toApprove ? <strong>{toApprove.length}</strong> : <span className="skeleton skeleton-line" aria-hidden="true" />}
            <span className="muted small">{toApprove ? (toApprove.length === 1 ? "pedido de tu equipo" : "pedidos de tu equipo") : "Cargando…"}</span>
          </div>
        )}
      </section>

      {isAdmin && (
        <section className="dash-section" aria-labelledby="dash-approvals">
          <h2 id="dash-approvals" className="section-title">Esperan tu aprobación</h2>
          {!toApprove ? <SkeletonRows /> : toApprove.length === 0 ? (
            <EmptyState icon={CheckCircle2} title="Nada pendiente">Cuando alguien de tu equipo envíe un pedido, aparecerá aquí para que lo apruebes.</EmptyState>
          ) : <OrderList orders={toApprove} action="Revisar y aprobar" />}
        </section>
      )}

      <section className="dash-section" aria-labelledby="dash-renewals">
        <h2 id="dash-renewals" className="section-title">Próximas renovaciones · 30 días</h2>
        {!renewals ? <SkeletonRows /> : renewals.length === 0 ? (
          <EmptyState icon={CalendarClock} title="Sin renovaciones próximas">Ninguna suscripción termina su compromiso en los próximos 30 días.</EmptyState>
        ) : (
          <ul className="dash-list">
            {renewals.map(({ subscription: s, daysLeft }) => (
              <li key={s.id}>
                <div>
                  <strong>{s.friendlyName ?? s.offerName}</strong>
                  <span className="muted small"> · {s.quantity} {s.quantity === 1 ? "licencia" : "licencias"}</span>
                </div>
                <div className="dash-meta">
                  <span>{formatDate(s.commitmentEndDate)}</span>
                  <span className={`badge ${daysLeft <= 7 ? "warn" : ""}`}>{daysLeft === 0 ? "Hoy" : daysLeft === 1 ? "Mañana" : `En ${daysLeft} días`}</span>
                  <span className="muted small">{s.autoRenewEnabled ? "Se renueva sola" : "No se renueva"}</span>
                </div>
              </li>
            ))}
          </ul>
        )}
        {renewals && renewals.length > 0 && <p className="small"><Link href="/portal/subscriptions">Ajustar licencias antes de renovar →</Link></p>}
      </section>

      <section className="dash-section" aria-labelledby="dash-orders">
        <h2 id="dash-orders" className="section-title">Pedidos recientes</h2>
        {!recent ? <SkeletonRows /> : recent.length === 0 ? (
          <EmptyState icon={ListChecks} title="Aún no hay pedidos">Explora el <Link href="/portal/catalog">marketplace</Link> y envía tu primer pedido.</EmptyState>
        ) : <OrderList orders={recent} />}
        {recent && recent.length > 0 && <p className="small"><Link href="/portal/orders">Ver todos los pedidos →</Link></p>}
      </section>

      {suggestions && suggestions.length > 0 && (
        <section className="dash-section" aria-labelledby="dash-recs">
          <h2 id="dash-recs" className="section-title">Recomendado para ti</h2>
          <div className="dash-recs">
            {suggestions.map((r) => (
              <article key={r.id} className="card">
                <h3><Sparkles size={18} aria-hidden="true" /> {r.title}</h3>
                <p className="muted">{r.reason}</p>
                <Link href={`/portal/catalog/${encodeURIComponent(r.item.sku)}`}>Ver {r.item.name} →</Link>
              </article>
            ))}
          </div>
        </section>
      )}

      <p className="muted small"><Receipt size={14} aria-hidden="true" /> El estimado mensual reparte los cargos anuales y trienales por mes; tu factura puede variar por prorrateos y consumo de Azure.</p>
    </>
  );
}

function OrderList({ orders, action = "Ver" }: { orders: Order[]; action?: string }) {
  return (
    <ul className="dash-list">
      {orders.map((o) => (
        <li key={o.id}>
          <div>
            <Link href={`/portal/orders/${o.id}`}><strong>{o.number}</strong></Link>
            <span className="muted small"> · {o.lines.length} {o.lines.length === 1 ? "línea" : "líneas"} · {formatDate(o.submittedAt ?? o.createdAt)}</span>
          </div>
          <div className="dash-meta">
            <StatusBadge status={o.status} />
            <span>{formatUsd(o.totalUsd)}</span>
            <Link href={`/portal/orders/${o.id}`} aria-label={`${action} el pedido ${o.number}`}>{action} →</Link>
          </div>
        </li>
      ))}
    </ul>
  );
}

function SkeletonRows() {
  return (
    <div role="status" aria-label="Cargando">
      {[0, 1].map((i) => <div key={i} className="skeleton skeleton-row" />)}
    </div>
  );
}
