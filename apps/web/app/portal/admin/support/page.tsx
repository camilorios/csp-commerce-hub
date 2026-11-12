"use client";

import { ExternalLink, RefreshCw } from "lucide-react";
import { useTranslations } from "next-intl";
import { useState } from "react";
import { linkify } from "../../../../components/support/SupportChat";
import { Dialog } from "../../../../components/ui/Dialog";
import { useToast } from "../../../../components/ui/Toast";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { isPartnerManager } from "../../../../lib/permissions";
import { finished, inView, supportViews as views, type SupportView as View } from "../../../../lib/support";
import { useSession } from "../../../../lib/session";
import type { SupportCaseDetail, SupportCaseStatus, SupportLevel, SupportSeverity } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";
import { useUrlParam } from "../../../../lib/useUrlState";


const statusTone: Record<SupportCaseStatus, string> = { New: "warn", InProgress: "", WaitingCustomer: "", Resolved: "ok", Closed: "ok" };
const severityTone: Record<SupportSeverity, string> = { Low: "", Medium: "", High: "warn", Critical: "bad" };

/** Support desk of the partner console (SUPPORT-01): the cases the chat assistant could not solve. */
export default function SupportDeskPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const t = useTranslations("supportDesk");
  const common = useTranslations("common");
  const format = useFormat();
  const [view, setView] = useState<View>("open");
  const [selected, setSelected] = useUrlParam("case");
  const [refresh, setRefresh] = useState(0);
  const settings = useLoader(manager ? () => api.supportSettings() : null, [api]);
  const cases = useLoader(manager ? () => api.supportCases({ open: view !== "done" && view !== "all" }) : null, [api, view, refresh]);
  const detail = useLoader(manager && selected ? () => api.supportCase(selected) : null, [api, selected, refresh]);

  if (!manager) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  const rows = cases.data?.filter((c) => inView(c, view)) ?? null;

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t("lead")}</p>
      {settings.data && (
        <p className="support-integrations">
          <span className={`badge ${settings.data.assistantEnabled ? "ok" : "warn"}`}>
            {settings.data.assistantEnabled ? t("assistantOn", { model: settings.data.assistantModel ?? "" }) : t("assistantOff")}
          </span>
          <span className={`badge ${settings.data.itsmEnabled ? "ok" : "warn"}`}>
            {settings.data.itsmEnabled ? t("itsmOn", { name: settings.data.itsmName ?? "" }) : t("itsmOff")}
          </span>
        </p>
      )}
      <div className="support-toolbar">
        <div className="segmented" role="group" aria-label={t("filter")}>
          {views.map((v) => <button key={v} aria-pressed={view === v} onClick={() => setView(v)}>{t(`filters.${v}`)}</button>)}
        </div>
        <button onClick={() => setRefresh((n) => n + 1)}><RefreshCw size={16} aria-hidden="true" /> {t("refresh")}</button>
      </div>
      {cases.error && <p className="alert" role="alert">{cases.error}</p>}
      {cases.loading && !rows && <p className="muted" role="status">{common("loading")}</p>}

      <div className="support-desk">
        <ul className="support-cases plain" aria-label={t("filter")}>
          {rows?.length === 0 && <li className="empty card"><p className="muted">{t("empty")}</p></li>}
          {rows?.map((c) => (
            <li key={c.id}>
              <button className="card support-case" aria-current={selected === c.id ? "true" : undefined} onClick={() => setSelected(c.id)}>
                <span className="support-case-top">
                  <strong>{c.number}</strong>
                  <span className="badge">{t(`level.${c.level}`)}</span>
                  <span className={`badge ${statusTone[c.status]}`}>{t(`status.${c.status}`)}</span>
                  {severityTone[c.severity] && <span className={`badge ${severityTone[c.severity]}`}>{t(`severity.${c.severity}`)}</span>}
                </span>
                <span className="support-case-subject">{c.subject}</span>
                <span className="muted small">{c.organizationName} · {c.product ?? t("unclassified")} · {format.dateTime(c.lastMessageAt)}</span>
              </button>
            </li>
          ))}
        </ul>

        <section className="support-detail card" aria-live="polite">
          {!selected && <p className="muted">{t("select")}</p>}
          {selected && detail.error && <p className="alert" role="alert">{detail.error}</p>}
          {selected && detail.loading && !detail.data && <p className="muted" role="status">{common("loading")}</p>}
          {selected && detail.data && (
            <CaseDetail key={detail.data.case.id} detail={detail.data} itsmEnabled={settings.data?.itsmEnabled ?? false}
              onChanged={() => setRefresh((n) => n + 1)} />
          )}
        </section>
      </div>
    </>
  );
}

function CaseDetail({ detail, itsmEnabled, onChanged }: { detail: SupportCaseDetail; itsmEnabled: boolean; onChanged: () => void }) {
  const { api } = useSession();
  const t = useTranslations("supportDesk");
  const common = useTranslations("common");
  const format = useFormat();
  const toast = useToast();
  const errorMessage = useErrorMessage();
  const c = detail.case;
  const [text, setText] = useState("");
  const [internal, setInternal] = useState(false);
  const [busy, setBusy] = useState(false);
  const [escalating, setEscalating] = useState(false);
  const [level, setLevel] = useState<SupportLevel>(c.level === "L2" ? "L3" : "L2");
  const [note, setNote] = useState("");
  const done = finished(c);

  async function run(action: () => Promise<unknown>, message: string) {
    setBusy(true);
    try {
      await action();
      toast({ ok: true, text: message });
      onChanged();
      return true;
    } catch (e) {
      toast({ ok: false, text: errorMessage(e) });
      return false;
    } finally {
      setBusy(false);
    }
  }

  async function reply() {
    if (await run(() => api.replyToSupportCase(c.id, text.trim(), internal), internal ? t("noted") : t("replied"))) setText("");
  }

  async function escalate() {
    if (await run(() => api.escalateSupportCase(c.id, level, note.trim()), t("escalated", { level: t(`level.${level}`) }))) {
      setEscalating(false);
      setNote("");
    }
  }

  return (
    <>
      <header className="support-detail-head">
        <div>
          <h2>{c.number} · {c.subject}</h2>
          <p className="muted small">{c.organizationName}</p>
        </div>
        <div className="support-detail-badges">
          <span className="badge">{t(`level.${c.level}`)}</span>
          <span className={`badge ${statusTone[c.status]}`}>{t(`status.${c.status}`)}</span>
          <span className={`badge ${severityTone[c.severity]}`}>{t(`severity.${c.severity}`)}</span>
        </div>
      </header>
      <dl className="support-facts">
        <div><dt>{t("requester")}</dt><dd>{c.requestedByName ?? "—"}{c.requestedByEmail && <span className="muted small"> · {c.requestedByEmail}</span>}</dd></div>
        <div><dt>{t("product")}</dt><dd>{c.product ?? t("unclassified")}</dd></div>
        <div><dt>{t("assignedTo")}</dt><dd>{c.assignedToName ?? t("unassigned")}</dd></div>
        <div><dt>{t("opened")}</dt><dd>{format.dateTime(c.createdAt)}</dd></div>
        {(c.externalTicketId || c.externalSystem) && (
          <div>
            <dt>{t("ticket")}</dt>
            <dd>
              {c.externalTicketUrl
                ? <a href={c.externalTicketUrl} target="_blank" rel="noopener noreferrer">{c.externalTicketId ?? c.externalSystem} <ExternalLink size={14} aria-hidden="true" /></a>
                : c.externalTicketId ?? "—"}
              {c.externalSystem && <span className="muted small"> · {c.externalSystem}</span>}
            </dd>
          </div>
        )}
      </dl>
      {c.summary && (
        <>
          <h3>{t("summary")}</h3>
          <p className="support-summary">{c.summary}</p>
        </>
      )}

      <h3>{t("conversation")}</h3>
      <ol className="support-transcript plain">
        {detail.messages.map((m) => (
          <li key={m.id} className={m.isInternal ? "is-internal" : `is-${m.role.toLowerCase()}`}>
            <span className="support-transcript-meta">
              <strong>{m.isInternal ? t("internalNote") : t(`author.${m.role}`)}</strong>
              {m.authorName && m.role !== "Assistant" && <span> · {m.authorName}</span>}
              <span className="muted small"> · {format.dateTime(m.createdAt)}</span>
            </span>
            <span className="support-text">{linkify(m.body)}</span>
          </li>
        ))}
      </ol>

      {c.status !== "Closed" && (
        <div className="support-reply">
          <label>
            {t("replyLabel")}
            <textarea rows={4} value={text} maxLength={4000} disabled={busy} onChange={(e) => setText(e.target.value)}
              placeholder={internal ? t("notePlaceholder") : t("replyPlaceholder")} />
          </label>
          <label className="check">
            <input type="checkbox" checked={internal} onChange={(e) => setInternal(e.target.checked)} /> {t("asNote")}
          </label>
        </div>
      )}
      <div className="actions">
        {c.status !== "Closed" && <button className="primary" disabled={busy || !text.trim()} onClick={reply}>{internal ? t("saveNote") : t("sendReply")}</button>}
        {!done && !c.assignedTo && <button disabled={busy} onClick={() => run(() => api.assignSupportCase(c.id), t("updated"))}>{t("take")}</button>}
        {!done && c.level !== "L3" && <button disabled={busy} onClick={() => setEscalating(true)}>{t("escalate")}</button>}
        {!done && <button disabled={busy} onClick={() => run(() => api.setSupportCaseStatus(c.id, "Resolved"), t("updated"))}>{t("resolve")}</button>}
        {c.status === "Resolved" && <button disabled={busy} onClick={() => run(() => api.setSupportCaseStatus(c.id, "Closed"), t("updated"))}>{t("close")}</button>}
        {done && <button disabled={busy} onClick={() => run(() => api.setSupportCaseStatus(c.id, "InProgress"), t("updated"))}>{t("reopen")}</button>}
      </div>

      <Dialog title={t("escalateTitle", { number: c.number })} open={escalating} onClose={() => setEscalating(false)} variant="center" dirty={note.trim().length > 0}>
        <div className="confirm-body">
          <p>{t("escalateLead")}</p>
          {!itsmEnabled && <p className="notice small" role="status">{t("escalateNoItsm")}</p>}
          <label>
            {t("escalateLevel")}
            <select value={level} onChange={(e) => setLevel(e.target.value as SupportLevel)}>
              {c.level === "L1" && <option value="L2">{t("escalateLevelL2")}</option>}
              <option value="L3">{t("escalateLevelL3")}</option>
            </select>
          </label>
          <label>
            {t("escalateNote")}
            <textarea rows={4} value={note} maxLength={4000} onChange={(e) => setNote(e.target.value)} aria-describedby="escalate-note-hint" />
          </label>
          <p className="muted small" id="escalate-note-hint">{t("escalateNoteHint")}</p>
          <div className="actions">
            <button className="primary" disabled={busy || note.trim().length < 10} onClick={escalate}>{t("escalateConfirm")}</button>
            <button type="button" onClick={() => setEscalating(false)}>{common("back")}</button>
          </div>
        </div>
      </Dialog>
    </>
  );
}
