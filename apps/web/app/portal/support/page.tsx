"use client";

import { LifeBuoy } from "lucide-react";
import Link from "next/link";
import { useTranslations } from "next-intl";
import { useState } from "react";
import { EmptyState } from "../../../components/ui/EmptyState";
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
  const cases = useLoader(organizationId ? () => api.customerSupportCases(organizationId) : null, [api, organizationId]);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const rows = (cases.data ?? []).filter((c) => view === "all" || !finished(c));

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
        </div>
        <div className="actions">
          <button type="button" className="primary" onClick={openSupportChat}>{t("newRequest")}</button>
        </div>
      </div>

      <div className="segmented" role="group" aria-label={t("view")}>
        {customerCaseViews.map((v) => (
          <button key={v} type="button" aria-pressed={v === view} onClick={() => setView(v)}>
            {t(`views.${v}`)}
          </button>
        ))}
      </div>

      {cases.error && <p className="alert" role="alert">{cases.error}</p>}
      {cases.loading && <p className="muted" role="status">{common("loading")}</p>}
      {cases.data && rows.length === 0 && (
        <EmptyState icon={LifeBuoy} title={t(view === "open" ? "emptyOpenTitle" : "emptyTitle")}><p className="mt-0">{t("emptyText")}</p></EmptyState>
      )}

      {rows.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("number")}</th>
                <th scope="col">{t("subject")}</th>
                <th scope="col">{t("status")}</th>
                <th scope="col">{t("level")}</th>
                <th scope="col">{t("severity")}</th>
                <th scope="col">{t("requester")}</th>
                <th scope="col">{t("lastActivity")}</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((c) => (
                <tr key={c.id}>
                  <td><Link href={`/portal/support/${c.id}`}>{c.number}</Link></td>
                  <td>{c.subject}</td>
                  <td><span className={`badge ${finished(c) ? "" : c.status === "WaitingCustomer" ? "warn" : "info"}`}>{chat(`caseStatus.${c.status}`)}</span></td>
                  <td>{c.level}</td>
                  <td>{severity(c.severity)}</td>
                  <td>{c.isMine ? t("you") : c.requestedByName ?? t("colleague")}</td>
                  <td>{format.dateTime(c.lastMessageAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
