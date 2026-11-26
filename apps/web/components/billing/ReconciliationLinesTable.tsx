"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { useFormat } from "../../lib/i18n";
import { lineCounts, lineRows, quantityDelta, type LineRow } from "../../lib/reconciliation";
import type { ReconciliationSummary } from "../../lib/types";
import { Callout } from "../ui/Callout";
import { DataTable, type Column } from "../ui/DataTable";
import { FilterChips } from "../ui/FilterChips";
import { StatusBadge, type ReconciliationState } from "../ui/StatusBadge";
import type { TableError } from "../ui/DataTable";
import styles from "./ReconciliationLinesTable.module.css";

const STATES: ReconciliationState[] = ["match", "quantityDiff", "noSubscription", "noPrice", "adjustment"];

/** "+12,00 US$" / "−3,00 US$" / "0,00 US$": the sign is text, never only a color. */
export const signedUsd = (n: number, usd: (v: number) => string) => (n > 0 ? `+${usd(n)}` : n < 0 ? `−${usd(-n)}` : usd(0));
const signedNumber = (n: number) => (n > 0 ? `+${n}` : n < 0 ? `−${-n}` : "0");

/**
 * DIFF-LINE-01: «Diferencia por línea» of the reconciliation. One row per line of Microsoft's invoice: Microsoft's
 * quantity against the customer's portal subscription, Microsoft's cost, what the draft statement bills and the signed
 * difference (Microsoft cost − billed to the customer, at Microsoft's cost; positive = the partner loses margin). Chips
 * count every line of the invoice, so they add up to the total even when the API returns only the first rows.
 */
export function ReconciliationLinesTable({ summary, invoiceNumber, loading = false, error }: {
  summary: ReconciliationSummary | null | undefined; invoiceNumber: string; loading?: boolean; error?: TableError | null;
}) {
  const t = useTranslations("billing.lines");
  const states = useTranslations("ui.status.reconciliation");
  const format = useFormat();
  const [filter, setFilter] = useState<ReconciliationState | "all">("all");
  const rows = summary ? lineRows(summary) : null;
  const counts = summary ? lineCounts(summary) : null;
  const visible = rows?.filter((r) => filter === "all" || r.state === filter) ?? null;
  const quantity = (n: number | null) => (n == null ? "—" : format.number(n));

  const columns: Column<LineRow>[] = [
    { key: "customer", header: t("colCustomer"), cell: (r) => <span className={styles.customer}>{r.customer}</span>, sortValue: (r) => r.customer },
    {
      key: "product", header: t("colProduct"), sortValue: (r) => r.product, csv: (r) => [r.product, r.subscriptionId, r.chargeType].filter(Boolean).join(" · "),
      cell: (r) => {
        const detail = [r.subscriptionId, r.chargeType].filter(Boolean).join(" · ");
        return (
          <span className={styles.product}>
            <span>{r.product}</span>
            <span className={`muted small ${styles.detail}`} title={detail}>{detail}</span>
          </span>
        );
      },
    },
    { key: "result", header: t("colResult"), cell: (r) => <StatusBadge kind="reconciliation" status={r.state} />, sortValue: (r) => STATES.indexOf(r.state), csv: (r) => states(r.state) },
    {
      // Microsoft's quantity / the customer's portal subscription, and their difference (Microsoft − portal) when they differ.
      key: "quantity", header: t("colQuantity"), numeric: true, sortValue: (r) => r.microsoftQuantity,
      csv: (r) => `${r.microsoftQuantity} / ${r.customerQuantity ?? "—"}`,
      cell: (r) => {
        const d = quantityDelta(r);
        return (
          <span className={styles.amount}>
            {quantity(r.microsoftQuantity)} / {quantity(r.customerQuantity)}
            {d && r.state === "quantityDiff" ? <span className="muted small" title={t("quantityDeltaTitle")}> ({signedNumber(d)})</span> : null}
          </span>
        );
      },
    },
    { key: "cost", header: t("colMicrosoftCost"), numeric: true, cell: (r) => <span className={styles.amount}>{format.usd(r.cost)}</span>, sortValue: (r) => r.cost, csv: (r) => r.cost.toFixed(2) },
    {
      key: "billed", header: t("colBilled"), numeric: true, sortValue: (r) => r.billed,
      cell: (r) => (r.billed == null ? <span title={t("notBilledYet")}>—<span className="sr-only"> {t("notBilledYet")}</span></span> : <span className={styles.amount}>{format.usd(r.billed)}</span>),
      csv: (r) => (r.billed == null ? "" : r.billed.toFixed(2)),
    },
    {
      key: "difference", header: t("colDifference"), numeric: true, sortValue: (r) => r.difference, csv: (r) => r.difference.toFixed(2),
      cell: (r) => <strong className={styles.amount} data-testid="line-difference">{signedUsd(r.difference, format.usd)}</strong>,
    },
  ];

  return (
    <section aria-labelledby="lines-title" className="mt-6">
      <h3 id="lines-title">{t("title")}</h3>
      {summary && (
        <p className="muted small" data-testid="lines-unresolved">
          {t("unresolved", { count: summary.unresolvedLines ?? 0, amount: signedUsd(summary.unresolvedDifferenceUsd ?? 0, format.usd) })}
        </p>
      )}
      {summary?.lineResultsTruncated && <Callout tone="info" title={t("truncatedTitle", { shown: rows?.length ?? 0 })}>{t("truncatedText", { shown: rows?.length ?? 0, total: summary.lines })}</Callout>}
      <DataTable caption={t("title")} columns={columns} rows={visible} rowKey={(r) => r.key} loading={loading} error={error}
        exportName={t("exportFile", { number: invoiceNumber })} empty={{ title: t("empty") }}
        search={{ label: t("searchLabel"), placeholder: t("searchPlaceholder"), text: (r) => `${r.customer} ${r.product} ${r.subscriptionId ?? ""}` }}
        toolbar={counts && summary && (
          <FilterChips label={t("filterLabel")} value={filter} onChange={setFilter} chips={[
            { key: "all", label: t("filterAll"), count: summary.lines, testId: "lines-chip-all" },
            ...STATES.map((k) => ({ key: k, label: states(k), count: counts[k], testId: `lines-chip-${k}` })),
          ]} />
        )} />
      <p className="muted small">{t("legend")}</p>
    </section>
  );
}
