"use client";

import { useTranslations } from "next-intl";
import { useFormat, useLabels } from "../../../../lib/i18n";
import { OrderActions } from "../../../../components/OrderActions";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import { useLoader } from "../../../../lib/useLoader";
import { DataTable, type Column } from "../../../../components/ui/DataTable";
import { StatusBadge } from "../../../../components/ui/StatusBadge";
import { useTableError } from "../../../../lib/tableErrors";
import type { Order } from "../../../../lib/types";

export default function ApprovalsPage() {
  const { api, me } = useSession();
  const queue = useLoader(isPartnerManager(me) ? () => api.partnerQueue() : null, [api]);
  const t = useTranslations("approvals");
  const common = useTranslations("common");
  const format = useFormat();
  const labels = useLabels();
  // CSPHUB-UI-07: the console home links failed provisioning here (same partner orders endpoint, other status).
  const failed = useLoader(isPartnerManager(me) ? () => api.ordersInStatus("ProvisioningFailed").then((p) => p.items) : null, [api]);
  const tableError = useTableError();
  const failedColumns: Column<Order>[] = [
    { key: "number", header: t("colOrder"), cell: (o) => <strong>{o.number}</strong>, sortValue: (o) => o.number },
    { key: "lines", header: t("colLines"), cell: (o) => o.lines.map((l) => l.itemName ?? l.sku).join(", ") },
    { key: "date", header: t("colSubmitted"), cell: (o) => format.date(o.submittedAt), sortValue: (o) => o.submittedAt ?? "" },
    { key: "total", header: t("colTotal"), cell: (o) => format.usd(o.totalUsd), numeric: true, sortValue: (o) => o.totalUsd },
    { key: "status", header: t("colStatus"), cell: (o) => <StatusBadge status={o.status} /> },
  ];

  if (!isPartnerManager(me)) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t("lead")}</p>
      {queue.error && <p className="alert" role="alert">{queue.error}</p>}
      {queue.loading && <p className="muted" role="status">{common("loading")}</p>}
      {queue.data?.length === 0 && <p className="muted">{t("empty")}</p>}
      {queue.data?.map((o) => (
        <article key={o.id} className="card mb-4">
          <h2 className="mt-0">{o.number}</h2>
          <p>
            {t("summary", { date: format.date(o.submittedAt), lines: o.lines.length, total: format.usd(o.totalUsd) })}{o.localCurrency && ` · ${format.local(o.totalLocal, o.localCurrency)}`}
          </p>
          {/* QTY-GUARD-01: what each line does, so a cancellation is never approved as part of an anonymous "N líneas". */}
          <ul className="plain" aria-label={t("linesLabel", { number: o.number })}>
            {o.lines.map((l) => (
              <li key={l.id}>
                <strong>{l.itemName ?? l.sku}</strong> · {labels.lineKind(l.kind)}
                {l.kind === "QuantityChange" && ` · ${t("quantityDetail", { from: l.previousQuantity ?? 0, to: l.quantity })}`}
                {l.kind === "NewSubscription" && ` · ${t("newDetail", { quantity: l.quantity })}`}
              </li>
            ))}
          </ul>
          {o.lines.some((l) => l.kind === "Cancellation") && (
            <p className="alert" role="note">{t("cancellationWarning", {
              items: o.lines.filter((l) => l.kind === "Cancellation").map((l) => l.itemName ?? l.sku).join(", "),
            })}</p>
          )}
          <OrderActions api={api} me={me} order={o} onChange={() => queue.reload()} />
        </article>
      ))}
      <section id="failed" aria-labelledby="failed-title" className="mt-6">
        <h2 id="failed-title">{t("failedTitle")}</h2>
        <p className="muted">{t("failedLead")}</p>
        <DataTable caption={t("failedTitle")} columns={failedColumns} rows={failed.data} rowKey={(o) => o.id} loading={failed.loading}
          error={tableError(failed.error, failed.reload)} empty={{ title: t("failedEmpty") }} />
      </section>
    </>
  );
}
