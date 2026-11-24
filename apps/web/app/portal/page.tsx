"use client";

import { CheckCircle2, HelpCircle, ListChecks, Receipt, RotateCw, ShoppingCart, Sparkles } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState, type ReactNode } from "react";
import { AccessDeniedPanel } from "../../components/AccessDeniedPanel";
import { GdapCard } from "../../components/gdap/GdapCard";
import { HomeServicePanel } from "../../components/home/HomeServicePanel";
import { usePortalConfig } from "../../components/Providers";
import { StatusBadge } from "../../components/StatusBadge";
import { EmptyState } from "../../components/ui/EmptyState";
import { KpiCard, KpiGrid } from "../../components/ui/KpiCard";
import { PageHeader } from "../../components/ui/PageHeader";
import { Badge, type Tone } from "../../components/ui/StatusBadge";
import { accessViewFromMe } from "../../lib/accessErrors";
import { activeLicenses, isActive, latestStatement, monthlyEstimate, recentOrders, recommendations, reviewItems, upcomingRenewals, type ReviewItem } from "../../lib/dashboard";
import { useFormat } from "../../lib/i18n";
import { invoiceMonth } from "../../lib/invoice";
import { MARKETPLACE_PATH, MY_CASES_PATH } from "../../lib/navigation";
import { canRetryProvisioning } from "../../lib/permissions";
import { useCatalog, useSubscriptions } from "../../lib/queries";
import { useSession } from "../../lib/session";
import type { Order } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";
import styles from "./home.module.css";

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
  const format = useFormat();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const statements = useLoader(organizationId ? () => api.customerStatements(organizationId) : null, [api, organizationId]);
  // CSPHUB-UI-12: open cases come from the same summary «Tu servicio con nosotros» reads (HOME-01).
  const home = useLoader(organizationId ? () => api.customerHome(organizationId) : null, [api, organizationId]);
  // GDAP-01: hidden while the partner keeps the read off; its failure never blocks the rest of the home.
  const gdap = useLoader(organizationId ? () => api.gdapStatus(organizationId) : null, [api, organizationId]);
  const config = usePortalConfig();
  const subs = useSubscriptions();
  const catalog = useCatalog();
  const current = me.organizations.find((o) => o.id === organizationId);

  const estimate = subs.data ? monthlyEstimate(subs.data) : null;
  const activeCount = subs.data?.filter(isActive).length ?? 0;
  const licenses = subs.data ? activeLicenses(subs.data) : null;
  const lastInvoice = statements.data ? latestStatement(statements.data) : null;
  const renewals = subs.data ? upcomingRenewals(subs.data, now) : null;
  const review = reviewItems({ orders: orders.data, renewals, statements: statements.data, me, now });
  const reviewLoading = !orders.data || !subs.data || statements.loading;
  const recent = orders.data ? recentOrders(orders.data) : null;
  const suggestions = subs.data && catalog.data ? recommendations(subs.data, catalog.data) : null;
  const errors = [orders.error, subs.error, statements.error].filter(Boolean);
  const period = format.month(new Date(Date.UTC(now.getFullYear(), now.getMonth(), 1)).toISOString());

  return (
    <>
      <PageHeader
        title={me.name ? t("helloName", { name: me.name }) : t("hello")}
        context={<p>{t.rich("context", { org: current?.name ?? "", period, strong: (chunks) => <strong>{chunks}</strong> })}</p>}
        actions={<>
          <Link className="button primary" href={MARKETPLACE_PATH}><ShoppingCart size={16} aria-hidden="true" /> {t("buy")}</Link>
          <Link className="button" href={MARKETPLACE_PATH}><HelpCircle size={16} aria-hidden="true" /> {t("whichLicense")}</Link>
        </>}
      />
      {errors.length > 0 && <p className="alert" role="alert">{errors[0]}</p>}

      <KpiGrid label={t("kpisLabel")}>
        <KpiCard label={t("licensesKpi")} period={t("today")} value={licenses ?? "…"} href="/portal/subscriptions" definition={t("licensesDefinition")}
          delta={estimate ? t("licensesDelta", { count: activeCount, estimate: format.usd(estimate.totalUsd) }) : undefined}
          footnote={estimate && estimate.unpriced > 0 ? t("unpricedShort", { count: estimate.unpriced }) : undefined} />
        <KpiCard label={t("renewalsKpi")} period={t("next30")} value={renewals ? renewals.length : "…"} href="/portal/subscriptions" definition={t("renewalsDefinition")}
          tone={renewals?.some((r) => r.daysLeft <= 7) ? "warn" : "default"}
          delta={renewals?.[0] ? t("nextRenewal", { date: format.date(renewals[0].subscription.commitmentEndDate) }) : renewals ? t("noneSoon") : undefined} />
        <KpiCard label={t("lastInvoice")} period={lastInvoice ? invoiceMonth(lastInvoice, format.month) : undefined} href="/portal/statements"
          definition={t("lastInvoiceDefinition")} value={statements.loading ? "…" : lastInvoice ? format.usd(lastInvoice.revenue) : "—"}
          delta={statements.loading ? undefined : lastInvoice ? t(`statementStatus.${lastInvoice.status}`) : t("noInvoices")} />
        {home.data && (
          <KpiCard label={t("casesKpi")} period={t("today")} value={home.data.cases.open} href={MY_CASES_PATH} definition={t("casesDefinition")}
            delta={home.data.cases.open === 0 ? t("noOpenCases") : t("openCasesDelta")} />
        )}
      </KpiGrid>

      <section className={styles.section} aria-labelledby="dash-review">
        <h2 id="dash-review" className="section-title">{t("reviewTitle")}</h2>
        {reviewLoading ? <SkeletonRows /> : review.length === 0 ? (
          <EmptyState icon={CheckCircle2} title={t("nothingToReviewTitle")}>{t("nothingToReviewText")}</EmptyState>
        ) : (
          <ul className={styles.review} data-testid="home-review">
            {review.map((item) => <ReviewRow key={item.key} item={item} />)}
          </ul>
        )}
        {renewals && renewals.length > 0 && <p className="small"><Link href="/portal/subscriptions">{t("adjustBeforeRenewal")}</Link></p>}
      </section>

      {organizationId && (
        <HomeServicePanel api={api} organizationId={organizationId}>
          {/* GDAP-01: the managed-support access lives with the rest of «Tu servicio con nosotros» (HOME-01). */}
          <GdapCard status={gdap.data} brand={config.brand.name} variant="tile" />
        </HomeServicePanel>
      )}

      <section className={styles.section} aria-labelledby="dash-orders">
        <h2 id="dash-orders" className="section-title">{t("recentOrders")}</h2>
        {!recent ? <SkeletonRows /> : recent.length === 0 ? (
          <EmptyState icon={ListChecks} title={t("noOrdersTitle")}>{t.rich("noOrdersText", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</EmptyState>
        ) : <OrderList orders={recent} />}
        {recent && recent.length > 0 && <p className="small"><Link href="/portal/orders">{t("allOrders")}</Link></p>}
      </section>

      {suggestions && suggestions.length > 0 && (
        <section className={styles.section} aria-labelledby="dash-recs">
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

const reviewTone: Record<ReviewItem["kind"], Tone> = { failed: "err", approval: "warn", renewal: "info", statement: "info" };

/** CSPHUB-UI-12: one thing to review, with its state in words (never only a color) and the action that resolves it. */
function ReviewRow({ item }: { item: ReviewItem }) {
  const t = useTranslations("dashboard");
  const format = useFormat();
  const { me } = useSession();
  let title: ReactNode;
  let meta: ReactNode;
  let action: ReactNode;
  switch (item.kind) {
    case "failed":
      title = <Link href={`/portal/orders/${item.order.id}`}>{item.order.number}</Link>;
      meta = t("failedMeta", { lines: item.order.lines.length, total: format.usd(item.order.totalUsd) });
      // PROV-RETRY-01 (#122): the retry asks for the typed order number on the order page, so the button leads there.
      action = canRetryProvisioning(item.order, me)
        ? <Link className="button small" href={`/portal/orders/${item.order.id}#provisioning`} aria-label={t("retryLabel", { number: item.order.number })}><RotateCw size={14} aria-hidden="true" /> {t("retry")}</Link>
        : <span className="muted small">{t("retryPartner")}</span>;
      break;
    case "approval":
      title = <Link href={`/portal/orders/${item.order.id}`}>{item.order.number}</Link>;
      meta = t("approvalMeta", { lines: item.order.lines.length, total: format.usd(item.order.totalUsd), date: format.date(item.date) });
      action = <Link className="button small" href={`/portal/orders/${item.order.id}`} aria-label={t("reviewOrderLabel", { number: item.order.number })}>{t("reviewOrder")}</Link>;
      break;
    case "renewal": {
      const s = item.renewal.subscription;
      title = <span>{s.friendlyName ?? s.offerName}</span>;
      meta = `${t("licenses", { count: s.quantity })} · ${format.date(s.commitmentEndDate)} · ${s.autoRenewEnabled ? t("autoRenew") : t("noAutoRenew")}`;
      action = <Link className="button small" href="/portal/subscriptions">{t("adjust")}</Link>;
      break;
    }
    case "statement":
      title = <span>{invoiceMonth(item.statement, format.month)}</span>;
      meta = t("statementMeta", { total: format.usd(item.statement.revenue), date: format.date(item.date) });
      action = <Link className="button small" href="/portal/statements">{t("viewStatement")}</Link>;
      break;
  }
  const label = item.kind === "renewal" ? t("inDays", { days: item.renewal.daysLeft }) : t(`reviewKind.${item.kind}`);
  return (
    <li className={styles.row} data-kind={item.kind}>
      <Badge tone={item.kind === "renewal" && item.renewal.daysLeft <= 7 ? "warn" : reviewTone[item.kind]}>{label}</Badge>
      <div className={styles.text}>
        <strong>{title}</strong>
        <span className={styles.meta}>{meta}</span>
      </div>
      <div className={styles.action}>{action}</div>
    </li>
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
