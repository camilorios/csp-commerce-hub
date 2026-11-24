"use client";

import Link from "next/link";
import { useTranslations } from "next-intl";
import { useState } from "react";
import { DataTable, type Column } from "../../../components/ui/DataTable";
import { FilterChips } from "../../../components/ui/FilterChips";
import { PageHeader } from "../../../components/ui/PageHeader";
import { Badge, type Tone } from "../../../components/ui/StatusBadge";
import { useTableError } from "../../../lib/tableErrors";
import type { CustomerSupportCase } from "../../../lib/types";
import { useFormat } from "../../../lib/i18n";
import { useSession } from "../../../lib/session";
import { customerCaseViews, finished, openSupportChat, type CustomerCaseView } from "../../../lib/support";
import { useLoader } from "../../../lib/useLoader";

/**
 * «Mis casos» (SUPPORT-04): read-only list of the customer's support cases with their state and level. A customer user
 * sees the cases they opened; the organization's admins see all of them. New requests start in the chat.
 */
export default function MyCasesPage() {
  const { api, organizationId } = useSession();
  const t = useTranslations("myCases");
  const chat = useTranslations("supportChat");
  const severity = useTranslations("supportDesk.severity");
  const common = useTranslations("common");
  const format = useFormat();
  const [view, setView] = useState<CustomerCaseView>("open");
  const tableError = useTableError();
  const cases = useLoader(organizationId ? () => api.customerSupportCases(organizationId) : null, [api, organizationId]);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const all = cases.data ?? [];
  const rows = all.filter((c) => view === "all" || !finished(c));
  const chips = customerCaseViews.map((v) => ({ key: v, label: t(`views.${v}`), count: v === "all" ? all.length : all.filter((c) => !finished(c)).length }));
  const caseTone = (c: CustomerSupportCase): Tone => (finished(c) ? "neutral" : c.status === "WaitingCustomer" ? "warn" : "info");
  const columns: Column<CustomerSupportCase>[] = [
    { key: "number", header: t("number"), cell: (c) => <Link href={`/portal/support/${c.id}`}>{c.number}</Link>, sortValue: (c) => c.number },
    { key: "subject", header: t("subject"), cell: (c) => c.subject, sortValue: (c) => c.subject },
    { key: "status", header: t("status"), cell: (c) => <Badge tone={caseTone(c)}>{chat(`caseStatus.${c.status}`)}</Badge>, sortValue: (c) => c.status },
    { key: "level", header: t("level"), cell: (c) => c.level, sortValue: (c) => c.level },
    { key: "severity", header: t("severity"), cell: (c) => severity(c.severity), sortValue: (c) => c.severity },
    { key: "requester", header: t("requester"), cell: (c) => (c.isMine ? t("you") : c.requestedByName ?? t("colleague")) },
    { key: "last", header: t("lastActivity"), cell: (c) => format.dateTime(c.lastMessageAt), sortValue: (c) => c.lastMessageAt },
  ];

  return (
    <>
      <PageHeader title={t("title")} context={<p>{t("lead")}</p>}
        actions={<button type="button" className="primary" onClick={openSupportChat}>{t("newRequest")}</button>} />
      {/* CSPHUB-UI-14: cases in a DataTable with their state in words; the empty state offers to open one. */}
      <DataTable caption={t("title")} columns={columns} rows={cases.data ? rows : null} rowKey={(c) => c.id} loading={cases.loading}
        error={tableError(cases.error, cases.reload)} initialSort={{ key: "last", dir: "descending" }}
        toolbar={<FilterChips label={t("view")} chips={chips} value={view} onChange={setView} />}
        empty={{
          title: t(view === "open" ? "emptyOpenTitle" : "emptyTitle"), text: t("emptyText"),
          action: <button type="button" className="primary" onClick={openSupportChat}>{t("emptyAction")}</button>,
        }} />
    </>
  );
}
