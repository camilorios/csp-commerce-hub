"use client";

import { useTranslations } from "next-intl";
import { Suspense } from "react";
import { DataTable, type Column } from "../../../../components/ui/DataTable";
import { FilterChips } from "../../../../components/ui/FilterChips";
import { PageHeader } from "../../../../components/ui/PageHeader";
import { Badge } from "../../../../components/ui/StatusBadge";
import { useFormat, useLabels } from "../../../../lib/i18n";
import { renewalFilter, renewalFilters, type RenewalFilter } from "../../../../lib/renewals";
import { useSession } from "../../../../lib/session";
import { chargeSuffix } from "../../../../lib/subscriptions";
import { useTableError } from "../../../../lib/tableErrors";
import type { Renewal } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";
import { useUrlParam } from "../../../../lib/useUrlState";
import styles from "./renewals.module.css";

/**
 * RENEWALS-30D-01: the partner's subscriptions of every customer that renew (or end, without auto-renewal) in the next 30
 * days, from GET /api/v1/subscriptions/renewals. The console home's KPI links here; the chip is kept in the URL.
 */
export default function RenewalsPage() {
  return <Suspense><Renewals /></Suspense>;
}

function Renewals() {
  const { api } = useSession();
  const t = useTranslations("renewals");
  const nav = useTranslations("nav");
  const format = useFormat();
  const labels = useLabels();
  const tableError = useTableError();
  const [filterParam, setFilter] = useUrlParam("filter", "all");
  const filter: RenewalFilter = (renewalFilters as readonly string[]).includes(filterParam) ? filterParam as RenewalFilter : "all";
  const data = useLoader(() => api.renewals(30), [api]);

  const all = data.data?.items ?? [];
  const rows = all.filter((r) => renewalFilter(r, filter));
  const nameOf = (r: Renewal) => r.friendlyName ?? r.offerName ?? r.offerId ?? "—";

  const columns: Column<Renewal>[] = [
    {
      key: "customer", header: t("colCustomer"), sortValue: (r) => r.organizationName,
      cell: (r) => <span className={styles.customer}>{r.organizationName}</span>,
    },
    {
      key: "product", header: t("colProduct"), sortValue: nameOf,
      cell: (r) => (
        <span className={styles.product}>
          <span>{nameOf(r)}</span>
          <span className="muted small">{[labels.term(r.termDuration), r.offerId].filter(Boolean).join(" · ")}</span>
        </span>
      ),
    },
    { key: "quantity", header: t("colQuantity"), numeric: true, cell: (r) => r.quantity, sortValue: (r) => r.quantity },
    { key: "date", header: t("colDate"), cell: (r) => format.date(r.endDate), sortValue: (r) => r.endDate },
    { key: "cycle", header: t("colCycle"), cell: (r) => labels.cycle(r.billingCycle) || "—", sortValue: (r) => labels.cycle(r.billingCycle) },
    {
      key: "autoRenew", header: t("colAutoRenew"), sortValue: (r) => (r.autoRenewEnabled ? 1 : 0), csv: (r) => (r.autoRenewEnabled ? t("renews") : t("ends")),
      cell: (r) => <Badge tone={r.autoRenewEnabled ? "ok" : "warn"}>{r.autoRenewEnabled ? t("renews") : t("ends")}</Badge>,
    },
    {
      key: "amount", header: t("colAmount"), numeric: true, sortValue: (r) => r.estimatedAmountUsd, csv: (r) => r.estimatedAmountUsd?.toFixed(2) ?? "",
      cell: (r) => (r.estimatedAmountUsd == null
        ? <span className="muted" title={t("noEstimate")}>—</span>
        : <span className={styles.amount}>{format.usd(r.estimatedAmountUsd)} <span className="muted small">{t("perCycle", { cycle: chargeSuffix(r.billingCycle) })}</span></span>),
    },
  ];

  return (
    <>
      <PageHeader title={t("title")} crumbs={[{ label: nav("summary"), href: "/portal/admin" }, { label: t("title") }]}
        context={<p>{data.data ? t("context", { from: format.date(data.data.from), to: format.date(data.data.to) }) : t("lead")}</p>} />
      <DataTable caption={t("caption")} columns={columns} rows={data.data ? rows : null} rowKey={(r) => r.subscriptionId}
        loading={data.loading} error={tableError(data.error, data.reload)} exportName={t("exportFile")}
        search={{ text: (r) => `${r.organizationName} ${nameOf(r)}`, label: t("searchLabel"), placeholder: t("searchPlaceholder") }}
        toolbar={<FilterChips label={t("filterLabel")} value={filter} onChange={setFilter} chips={renewalFilters.map((key) => ({
          key, label: t(`filter.${key}`), count: all.filter((r) => renewalFilter(r, key)).length, testId: `renewals-chip-${key}`,
        }))} />}
        empty={{ title: all.length === 0 ? t("emptyTitle") : t("filterEmpty"), text: all.length === 0 ? t("emptyText") : undefined }} />
    </>
  );
}
