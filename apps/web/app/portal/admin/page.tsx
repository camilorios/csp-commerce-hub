"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { DataTable, type Column } from "../../../components/ui/DataTable";
import { KpiCard, KpiGrid } from "../../../components/ui/KpiCard";
import { PageHeader } from "../../../components/ui/PageHeader";
import { Badge, StatusBadge, type Tone } from "../../../components/ui/StatusBadge";
import { useFormat } from "../../../lib/i18n";
import { isFinance, isPartnerManager } from "../../../lib/permissions";
import { useSession } from "../../../lib/session";
import { useTableError } from "../../../lib/tableErrors";
import type { PartnerInvoice, ProfitabilityRow, ReconciliationSummary } from "../../../lib/types";
import { useLoader } from "../../../lib/useLoader";
import { consoleActions, latestIngested, unresolvedDifference, type ActionRow } from "../../../lib/consoleHome";

// Title and text of each step are messages `console.steps.<key>`.
const steps = [
  { href: "/portal/admin/sync", key: "sync" },
  { href: "/portal/admin/catalog", key: "catalog" },
  { href: "/portal/admin/organizations", key: "access" },
  { href: "/portal", key: "buy" },
  { href: "/portal/admin/approvals", key: "approve" },
  { href: "/portal/admin/billing", key: "bill" },
] as const;

const kindTone: Record<ActionRow["kind"], Tone> = { approval: "warn", provisioningFailed: "err", difference: "err", toIssue: "info" };

/**
 * CSPHUB-UI-07: console home. KPIs only from data the API already returns (review queue, failed provisioning, the
 * latest billing reconciliation, RENEWALS-30D-01: renewals in the next 30 days of every customer) and the «Requiere tu
 * acción» table; each row leads to its screen.
 */
export default function ConsoleHome() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const finance = isFinance(me);
  const queue = useLoader(manager ? () => api.partnerQueue() : null, [api]);
  const failed = useLoader(manager ? () => api.ordersInStatus("ProvisioningFailed").then((p) => p.items) : null, [api]);
  const invoices = useLoader(finance ? () => api.billingInvoices() : null, [api]);
  // RENEWALS-30D-01: every partner role reads the renewals list (GET /api/v1/subscriptions/renewals).
  const renewals = useLoader(me.isPartnerStaff ? () => api.renewals(30) : null, [api]);
  const latest = latestIngested(invoices.data ?? []);
  const billing = useLoader(latest ? () => Promise.all([api.reconciliation(latest.id), api.profitability(latest.id)]) : null, [api, latest?.id]);
  const t = useTranslations("console");
  const h = useTranslations("consoleHome");
  const format = useFormat();
  const tableError = useTableError();

  if (!me.isPartnerStaff) return <p className="alert" role="alert">{t("partnerOnly")}</p>;

  const [summary, rows]: [ReconciliationSummary | null, ProfitabilityRow[] | null] = billing.data ? billing.data : [null, null];
  const difference = summary ? unresolvedDifference(summary) : null;
  const actions = consoleActions({ queue: queue.data, failed: failed.data, invoice: latest, summary, rows });
  const loading = (manager && (queue.loading || failed.loading)) || (finance && (invoices.loading || (!!latest && billing.loading)));
  const error = queue.error ?? failed.error ?? invoices.error ?? billing.error;
  const period = (i: PartnerInvoice) => (i.billingPeriodStart ? format.month(i.billingPeriodStart) : i.invoiceNumber);

  const columns: Column<ActionRow>[] = [
    { key: "kind", header: h("colType"), cell: (r) => <Badge tone={kindTone[r.kind]}>{h(`kind.${r.kind}`)}</Badge>, sortValue: (r) => h(`kind.${r.kind}`) },
    { key: "subject", header: h("colSubject"), cell: (r) => <Link href={r.href}>{r.subject}</Link>, sortValue: (r) => r.subject },
    { key: "detail", header: h("colDetail"), cell: (r) => detail(r) },
    { key: "date", header: h("colDate"), cell: (r) => format.date(r.date), sortValue: (r) => r.date ?? "" },
    { key: "status", header: h("colStatus"), cell: (r) => r.order ? <StatusBadge status={r.order.status} /> : r.statusText ? h(`status.${r.statusText}`) : "—" },
  ];

  function detail(r: ActionRow) {
    if (r.order) return h("orderDetail", { lines: r.order.lines.length, total: format.usd(r.order.totalUsd) });
    if (r.kind === "difference" && r.amount != null) return h("differenceDetail", { amount: format.usd(r.amount) });
    if (r.kind === "toIssue" && r.amount != null) return h("toIssueDetail", { amount: format.usd(r.amount) });
    return "—";
  }

  return (
    <>
      <PageHeader title={t("title")} context={<p>{t.rich("lead", { portal: (chunks) => <Link href="/portal">{chunks}</Link> })}</p>} />
      <KpiGrid label={h("kpis")}>
        {manager && (
          <KpiCard label={h("kpiApprovals")} period={h("now")} value={queue.data ? queue.data.length : "…"} href="/portal/admin/approvals"
            definition={h("kpiApprovalsDefinition")} tone={queue.data?.length ? "warn" : "default"} delta={queue.data ? t("awaitingReview") : undefined} />
        )}
        {manager && (
          <KpiCard label={h("kpiFailed")} period={h("now")} value={failed.data ? failed.data.length : "…"} href="/portal/admin/approvals#failed"
            definition={h("kpiFailedDefinition")} tone={failed.data?.length ? "err" : "default"} />
        )}
        <KpiCard label={h("kpiRenewals")} period={h("next30")} href="/portal/admin/renewals" definition={h("kpiRenewalsDefinition")}
          value={renewals.data ? renewals.data.items.length : renewals.error ? "—" : "…"}
          tone={renewals.data?.ending ? "warn" : "default"}
          delta={renewals.data ? h("renewalsDelta", { renewing: renewals.data.renewing, ending: renewals.data.ending }) : renewals.error ? h("renewalsError") : undefined} />
        {finance && (
          <KpiCard label={h("kpiReconciliation")} period={latest ? period(latest) : h("noInvoice")} href="/portal/admin/billing" definition={h("kpiReconciliationDefinition")}
            value={latest ? latest.invoiceNumber : "—"} delta={latest ? h(`ingest.${latest.ingestStatus}`) : h("noInvoiceHint")} />
        )}
        {finance && latest && (
          <KpiCard label={h("kpiDifference")} period={period(latest)} href="/portal/admin/billing" definition={h("kpiDifferenceDefinition")}
            value={difference == null ? "…" : format.usd(difference)} tone={difference ? "err" : "ok"}
            delta={difference == null ? undefined : difference ? h("differenceBlocks") : h("differenceNone")} />
        )}
      </KpiGrid>
      <h2>{h("actionsTitle")}</h2>
      <DataTable caption={h("actionsTitle")} columns={columns} rows={actions} rowKey={(r) => r.key} loading={loading}
        error={tableError(error, () => { queue.reload(); failed.reload(); invoices.reload(); billing.reload(); })}
        empty={{ title: h("emptyTitle"), text: h("emptyText") }} exportName={h("exportFile")} />
      <details className="mt-6">
        <summary>{t("guide")}</summary>
        <ol className="steps">
          {steps.map((s) => (
            <li key={s.href}><Link href={s.href}><strong>{t(`steps.${s.key}.title`)}</strong></Link><span className="muted">{t(`steps.${s.key}.text`)}</span></li>
          ))}
        </ol>
      </details>
    </>
  );
}
