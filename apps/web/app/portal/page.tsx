"use client";

import { CalendarClock, CheckCircle2, HelpCircle, ListChecks, Receipt, ShoppingCart, Sparkles } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { AccessDeniedPanel } from "../../components/AccessDeniedPanel";
import { GdapCard } from "../../components/gdap/GdapCard";
import { HomeServicePanel } from "../../components/home/HomeServicePanel";
import { usePortalConfig } from "../../components/Providers";
import { StatusBadge } from "../../components/StatusBadge";
import { EmptyState } from "../../components/ui/EmptyState";
import { accessViewFromMe } from "../../lib/accessErrors";
import { awaitingMyApproval, isActive, latestStatement, monthlyEstimate, recentOrders, recommendations, upcomingRenewals } from "../../lib/dashboard";
import { useFormat } from "../../lib/i18n";
import { invoiceMonth } from "../../lib/invoice";
import { MARKETPLACE_PATH } from "../../lib/navigation";
import { useCatalog, useSubscriptions } from "../../lib/queries";
import { useSession } from "../../lib/session";
import type { Order } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";

/** Customer home (Diagnóstico UX-10): what it costs, what renews soon, what waits on me, recent orders and suggestions. */
export default function CustomerHome() {
  const { me, signOut, refreshMe } = useSession();
  const config = usePortalConfig();
  const t = useTranslations("dashboard");
  const router = useRouter();
  // ACCESS-AUTO-02: partner staff land on the console after signing in; the self-service portal is only for those who
  // belong to a customer organization (staff with a customer membership keep both, with the area switch).
  const toConsole = me.isPartnerStaff && me.organizations.length === 0;
  useEffect(() => {
    if (toConsole) router.replace("/portal/admin");
  }, [toConsole, router]);

  if (me.organizations.length === 0) {
    return (
      <>
        <h1>{me.name ? t("helloName", { name: me.name }) : t("hello")}</h1>
        {me.isPartnerStaff ? (
          <div className="card">
            <h2>{t("partnerTitle")}</h2>
            <p>{t.rich("partnerText", { console: (chunks) => <Link href="/portal/admin">{chunks}</Link> })}</p>
          </div>
        ) : (
          // ACCESS-AUTO-01: nothing to request; the screen explains why the automatic rule did not let the user in.
          <AccessDeniedPanel view={accessViewFromMe(me)} brand={config.brand.name} supportEmail={config.brand.supportEmail} onSignOut={signOut} onRetry={refreshMe} />
        )}
      </>
    );
  }
  return <Dashboard />;
}

function Dashboard() {
  const { api, me, organizationId } = useSession();
  const [now] = useState(() => new Date());
  const t = useTranslations("dashboard");
  const common = useTranslations("common");
  const format = useFormat();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const statements = useLoader(organizationId ? () => api.customerStatements(organizationId) : null, [api, organizationId]);
  // GDAP-01: hidden while the partner keeps the read off; its failure never blocks the rest of the home.
  const gdap = useLoader(organizationId ? () => api.gdapStatus(organizationId) : null, [api, organizationId]);
  const config = usePortalConfig();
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
          <h1>{me.name ? t("helloName", { name: me.name }) : t("hello")}</h1>
          <p className="muted">{t.rich("summary", { org: current?.name ?? "", strong: (chunks) => <strong>{chunks}</strong> })}</p>
        </div>
        <div className="actions">
          <Link className="button primary" href={MARKETPLACE_PATH}><ShoppingCart size={16} aria-hidden="true" /> {t("buy")}</Link>
          <Link className="button" href={MARKETPLACE_PATH}><HelpCircle size={16} aria-hidden="true" /> {t("whichLicense")}</Link>
        </div>
      </div>
      {errors.length > 0 && <p className="alert" role="alert">{errors[0]}</p>}

      <section className="dash-kpis" aria-label={t("kpisLabel")}>
        <div className="card kpi">
          <span className="eyebrow">{t("monthlyEstimate")}</span>
          {estimate ? <strong>{format.usd(estimate.totalUsd)}</strong> : <span className="skeleton skeleton-line" aria-hidden="true" />}
          <span className="muted small">
            {estimate ? t("activeSubscriptions", { count: activeCount }) : common("loading")}
            {estimate && estimate.unpriced > 0 && t("unpriced", { count: estimate.unpriced })}
          </span>
        </div>
        <Link className="card kpi" href="/portal/statements">
          <span className="eyebrow">{t("lastInvoice")}</span>
          {statements.loading ? <span className="skeleton skeleton-line" aria-hidden="true" />
            : <strong>{lastInvoice ? format.usd(lastInvoice.revenue) : "—"}</strong>}
          <span className="muted small">{statements.loading ? common("loading") : lastInvoice ? invoiceMonth(lastInvoice, format.month) : t("noInvoices")}</span>
        </Link>
        <div className="card kpi">
          <span className="eyebrow">{t("renewalsKpi")}</span>
          {renewals ? <strong>{renewals.length}</strong> : <span className="skeleton skeleton-line" aria-hidden="true" />}
          <span className="muted small">{renewals?.[0] ? t("nextRenewal", { date: format.date(renewals[0].subscription.commitmentEndDate) }) : renewals ? t("noneSoon") : common("loading")}</span>
        </div>
        {isAdmin && (
          <div className="card kpi">
            <span className="eyebrow">{t("awaitingApproval")}</span>
            {toApprove ? <strong>{toApprove.length}</strong> : <span className="skeleton skeleton-line" aria-hidden="true" />}
            <span className="muted small">{toApprove ? t("teamOrders", { count: toApprove.length }) : common("loading")}</span>
          </div>
        )}
      </section>

      {organizationId && (
        <HomeServicePanel api={api} organizationId={organizationId}>
          {/* GDAP-01: the managed-support access lives with the rest of «Tu servicio con nosotros» (HOME-01). */}
          <GdapCard status={gdap.data} brand={config.brand.name} variant="tile" />
        </HomeServicePanel>
      )}

      {isAdmin && (
        <section className="dash-section" aria-labelledby="dash-approvals">
          <h2 id="dash-approvals" className="section-title">{t("awaitingApproval")}</h2>
          {!toApprove ? <SkeletonRows /> : toApprove.length === 0 ? (
            <EmptyState icon={CheckCircle2} title={t("nothingPendingTitle")}>{t("nothingPendingText")}</EmptyState>
          ) : <OrderList orders={toApprove} action="review" />}
        </section>
      )}

      <section className="dash-section" aria-labelledby="dash-renewals">
        <h2 id="dash-renewals" className="section-title">{t("renewalsTitle")}</h2>
        {!renewals ? <SkeletonRows /> : renewals.length === 0 ? (
          <EmptyState icon={CalendarClock} title={t("noRenewalsTitle")}>{t("noRenewalsText")}</EmptyState>
        ) : (
          <ul className="dash-list">
            {renewals.map(({ subscription: s, daysLeft }) => (
              <li key={s.id}>
                <div>
                  <strong>{s.friendlyName ?? s.offerName}</strong>
                  <span className="muted small"> · {t("licenses", { count: s.quantity })}</span>
                </div>
                <div className="dash-meta">
                  <span>{format.date(s.commitmentEndDate)}</span>
                  <span className={`badge ${daysLeft <= 7 ? "warn" : ""}`}>{t("inDays", { days: daysLeft })}</span>
                  <span className="muted small">{s.autoRenewEnabled ? t("autoRenew") : t("noAutoRenew")}</span>
                </div>
              </li>
            ))}
          </ul>
        )}
        {renewals && renewals.length > 0 && <p className="small"><Link href="/portal/subscriptions">{t("adjustBeforeRenewal")}</Link></p>}
      </section>

      <section className="dash-section" aria-labelledby="dash-orders">
        <h2 id="dash-orders" className="section-title">{t("recentOrders")}</h2>
        {!recent ? <SkeletonRows /> : recent.length === 0 ? (
          <EmptyState icon={ListChecks} title={t("noOrdersTitle")}>{t.rich("noOrdersText", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</EmptyState>
        ) : <OrderList orders={recent} />}
        {recent && recent.length > 0 && <p className="small"><Link href="/portal/orders">{t("allOrders")}</Link></p>}
      </section>

      {suggestions && suggestions.length > 0 && (
        <section className="dash-section" aria-labelledby="dash-recs">
          <h2 id="dash-recs" className="section-title">{t("recommended")}</h2>
          <div className="dash-recs">
            {suggestions.map((r) => (
              <article key={r.id} className="card">
                <h3><Sparkles size={18} aria-hidden="true" /> {r.title}</h3>
                <p className="muted">{t(`reason.${r.id}`, { n: r.licenses, plan: r.plan })}</p>
                <Link href={`/portal/catalog/${encodeURIComponent(r.item.sku)}`}>{t("seeItem", { name: r.item.name })}</Link>
              </article>
            ))}
          </div>
        </section>
      )}

      <p className="muted small"><Receipt size={14} aria-hidden="true" /> {t("estimateNote")}</p>
    </>
  );
}

function OrderList({ orders, action = "view" }: { orders: Order[]; action?: "view" | "review" }) {
  const t = useTranslations("dashboard");
  const format = useFormat();
  return (
    <ul className="dash-list">
      {orders.map((o) => (
        <li key={o.id}>
          <div>
            <Link href={`/portal/orders/${o.id}`}><strong>{o.number}</strong></Link>
            <span className="muted small"> · {t("lines", { count: o.lines.length })} · {format.date(o.submittedAt ?? o.createdAt)}</span>
          </div>
          <div className="dash-meta">
            <StatusBadge status={o.status} />
            <span>{format.usd(o.totalUsd)}</span>
            <Link href={`/portal/orders/${o.id}`} aria-label={t(`${action}OrderLabel`, { number: o.number })}>{t(`${action}Order`)}</Link>
          </div>
        </li>
      ))}
    </ul>
  );
}

function SkeletonRows() {
  const common = useTranslations("common");
  return (
    <div role="status" aria-label={common("loadingShort")}>
      {[0, 1].map((i) => <div key={i} className="skeleton skeleton-row" />)}
    </div>
  );
}
