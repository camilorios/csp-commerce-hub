"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { useState } from "react";
import { DataTable, type Column } from "../../../components/ui/DataTable";
import { FilterChips } from "../../../components/ui/FilterChips";
import { PageHeader } from "../../../components/ui/PageHeader";
import { StatusBadge } from "../../../components/ui/StatusBadge";
import { useFormat, useLabels } from "../../../lib/i18n";
import { MARKETPLACE_PATH } from "../../../lib/navigation";
import { orderStage, type OrderStage } from "../../../lib/orders";
import { useSession } from "../../../lib/session";
import { useTableError } from "../../../lib/tableErrors";
import type { Order } from "../../../lib/types";
import { useLoader } from "../../../lib/useLoader";

const stages: ("all" | OrderStage)[] = ["all", "draft", "inReview", "inProgress", "done", "closed"];

/** CSPHUB-UI-13: the customer's orders in a DataTable with StatusBadge and chips by stage (they add up to the total). */
export default function OrdersPage() {
  const { api, organizationId } = useSession();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const [stage, setStage] = useState<"all" | OrderStage>("all");
  const t = useTranslations("orders");
  const common = useTranslations("common");
  const format = useFormat();
  const labels = useLabels();
  const tableError = useTableError();

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;
  const all = orders.data ?? [];
  const showLocal = all.some((o) => o.localCurrency);
  const rows = stage === "all" ? all : all.filter((o) => orderStage(o.status) === stage);
  const chips = stages.filter((k) => k !== "draft" || all.some((o) => o.status === "Draft")).map((k) => ({ key: k, label: t(`stage.${k}`), count: k === "all" ? all.length : all.filter((o) => orderStage(o.status) === k).length }));

  const columns: Column<Order>[] = [
    { key: "number", header: t("order"), cell: (o) => <Link href={`/portal/orders/${o.id}`}>{o.number}</Link>, sortValue: (o) => o.number },
    { key: "status", header: t("status"), cell: (o) => <StatusBadge status={o.status} />, sortValue: (o) => labels.orderStatus(o.status) },
    { key: "created", header: t("created"), cell: (o) => format.date(o.submittedAt ?? o.createdAt), sortValue: (o) => o.submittedAt ?? o.createdAt },
    { key: "lines", header: t("lines"), numeric: true, cell: (o) => o.lines.length, sortValue: (o) => o.lines.length },
    { key: "total", header: t("totalUsd"), numeric: true, cell: (o) => format.usd(o.totalUsd), sortValue: (o) => o.totalUsd },
    ...(showLocal ? [{ key: "local", header: t("totalLocal"), numeric: true, cell: (o: Order) => format.local(o.totalLocal, o.localCurrency), csv: (o: Order) => o.totalLocal } satisfies Column<Order>] : []),
  ];

  return (
    <>
      <PageHeader title={t("title")} context={<p>{t("lead")}</p>}
        actions={<Link className="button primary" href={MARKETPLACE_PATH}>{t("buyMore")}</Link>} />
      <DataTable caption={t("title")} columns={columns} rows={orders.data ? rows : null} rowKey={(o) => o.id} loading={orders.loading}
        error={tableError(orders.error, orders.reload)} initialSort={{ key: "created", dir: "descending" }} exportName={t("exportFile")}
        search={{ text: (o) => `${o.number} ${o.lines.map((l) => l.itemName ?? "").join(" ")}`, label: t("searchLabel") }}
        toolbar={<FilterChips label={t("stageFilter")} chips={chips} value={stage} onChange={setStage} />}
        empty={all.length === 0
          ? { title: t("emptyTitle"), text: t("emptyText"), action: <Link className="button primary" href={MARKETPLACE_PATH}>{t("emptyAction")}</Link> }
          : { title: t("noMatchTitle"), text: t("noMatchText") }} />
    </>
  );
}
