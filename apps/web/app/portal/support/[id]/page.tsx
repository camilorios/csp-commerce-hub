"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useTranslations } from "next-intl";
import { MessageBody } from "../../../../components/support/MessageBody";
import { useFormat } from "../../../../lib/i18n";
import { MY_CASES_PATH } from "../../../../lib/navigation";
import { useSession } from "../../../../lib/session";
import { openSupportChat } from "../../../../lib/support";
import { useLoader } from "../../../../lib/useLoader";

/**
 * One case of «Mis casos» (SUPPORT-04): state, level and the conversation without the partner's internal notes. Read
 * only: the requester keeps writing in the chat while the case is open.
 */
export default function MyCasePage() {
  const { id } = useParams<{ id: string }>();
  const { api, organizationId } = useSession();
  const t = useTranslations("myCases");
  const chat = useTranslations("supportChat");
  const severity = useTranslations("supportDesk.severity");
  const common = useTranslations("common");
  const format = useFormat();
  const detail = useLoader(organizationId && id ? () => api.customerSupportCase(organizationId, id) : null, [api, organizationId, id]);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;
  const c = detail.data?.case;

  return (
    <>
      <p className="no-print"><Link href={MY_CASES_PATH}>{t("back")}</Link></p>
      {detail.error && <p className="alert" role="alert">{detail.error}</p>}
      {detail.loading && <p className="muted" role="status">{common("loading")}</p>}
      {c && detail.data && (
        <>
          <div className="page-head">
            <div>
              <h1>{t("caseTitle", { number: c.number })}</h1>
              <p className="muted">{c.subject}</p>
            </div>
            {detail.data.canContinueInChat && (
              <div className="actions">
                <button type="button" className="primary" onClick={openSupportChat}>{t("continueInChat")}</button>
              </div>
            )}
          </div>
          <dl className="case-facts">
            <div><dt>{t("status")}</dt><dd>{chat(`caseStatus.${c.status}`)}</dd></div>
            <div><dt>{t("level")}</dt><dd>{t(`levelName.${c.level}`)}</dd></div>
            <div><dt>{t("severity")}</dt><dd>{severity(c.severity)}</dd></div>
            <div><dt>{t("product")}</dt><dd>{c.product ?? t("noProduct")}</dd></div>
            <div><dt>{t("requester")}</dt><dd>{c.isMine ? t("you") : c.requestedByName ?? t("colleague")}</dd></div>
            <div><dt>{t("opened")}</dt><dd>{format.dateTime(c.createdAt)}</dd></div>
            <div><dt>{t("lastActivity")}</dt><dd>{format.dateTime(c.lastMessageAt)}</dd></div>
          </dl>
          {!detail.data.canContinueInChat && <p className="muted small">{t(c.isMine ? "closedHint" : "colleagueHint")}</p>}
          <h2 className="section-title">{t("history")}</h2>
          <ol className="case-history">
            {detail.data.messages.map((m) => (
              <li key={m.id} className={`case-entry from-${m.role.toLowerCase()}`}>
                <div className="case-entry-head">
                  <strong>{m.role === "Agent" && m.authorName ? `${chat("author.Agent")} · ${m.authorName}` : chat(`author.${m.role}`)}</strong>
                  <span className="muted small">{format.dateTime(m.createdAt)}</span>
                </div>
                {m.role === "Customer" ? <p className="mt-0">{m.body}</p> : <MessageBody text={m.body} />}
              </li>
            ))}
          </ol>
        </>
      )}
    </>
  );
}
