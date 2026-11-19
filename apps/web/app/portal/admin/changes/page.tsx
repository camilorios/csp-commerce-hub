"use client";

import { useLocale, useTranslations } from "next-intl";
import { Fragment, useState, type FormEvent } from "react";
import { languageOf } from "../../../../i18n/config";
import type { ChangeLogFilters } from "../../../../lib/api";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import { changeResults as results, groupByOrder, resultTone } from "../../../../lib/changeLog";
import type { ChangeAction, ChangeSource, OrganizationSummary, SubscriptionChange } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

const actions: ChangeAction[] = ["Purchase", "Increase", "Decrease", "Cancellation", "StatusChange", "PlanTagAdded", "PlanTagRemoved"];
const sources: ChangeSource[] = [
  "SelfServicePortal", "AdminConsole", "AutoProvisioning", "PartnerCenterSync", "ProvisioningReadBack", "PendingReconciler", "CustomerRefresh",
];
const PAGE_SIZE = 50;

/**
 * SYNC-ONLINE-01: the subscription change log for platform admins and operators (support). Read-only, newest first, with
 * filters, pages and a CSV export of the same filters. Times are shown in the portal's local time (stored in UTC).
 */
export default function ChangeLogPage() {
  const { api, me } = useSession();
  const t = useTranslations("changeLog");
  const common = useTranslations("common");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const allowed = isPartnerManager(me);
  const [draft, setDraft] = useState<ChangeLogFilters>({});
  const [filters, setFilters] = useState<ChangeLogFilters>({});
  const [page, setPage] = useState(1);
  const [exporting, setExporting] = useState(false);
  const [exportError, setExportError] = useState<string | null>(null);
  const [grouped, setGrouped] = useState(false);
  const lang = languageOf(useLocale()) === "en" ? "en" : "es";
  const rows = useLoader(allowed ? () => api.subscriptionChanges(filters, page, PAGE_SIZE) : null, [api, JSON.stringify(filters), page]);
  const orgs = useLoader(allowed ? async () => {
    const all: OrganizationSummary[] = [];
    for (let p = 1; p <= 8; p++) {
      const result = await api.organizations("", p);
      all.push(...result.items);
      if (all.length >= result.totalCount) break;
    }
    return all.sort((a, b) => a.name.localeCompare(b.name));
  } : null, [api]);

  if (!allowed) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  const pages = rows.data ? Math.max(1, Math.ceil(rows.data.totalCount / PAGE_SIZE)) : 1;
  const set = (key: keyof ChangeLogFilters) => (e: { target: { value: string } }) => setDraft((d) => ({ ...d, [key]: e.target.value || undefined }));

  function apply(e: FormEvent) {
    e.preventDefault();
    setPage(1);
    setFilters(draft);
  }

  /** Every step of one order, grouped (CHANGELOG-APPLIED-01). */
  function showOrder(orderNumber: string) {
    const next = { organizationId: draft.organizationId, order: orderNumber };
    setDraft(next);
    setFilters(next);
    setPage(1);
    setGrouped(true);
  }

  const row = (r: SubscriptionChange) => (
    <tr key={r.id}>
      <td><time dateTime={r.occurredAt}>{format.dateTime(r.occurredAt)}</time></td>
      <td>{r.organizationName ?? "—"}{r.customerTenantId && <><br /><span className="muted small">{r.customerTenantId}</span></>}</td>
      <td>
        {r.actorName ?? t(`roleValue.${r.actorRole}`)}
        {r.actorUpn && <><br /><span className="muted small">{r.actorUpn}</span></>}
        {r.actorObjectId && <><br /><span className="muted small">{r.actorObjectId}</span></>}
        <br /><span className="badge">{t(`roleValue.${r.actorRole}`)}</span>
      </td>
      <td>{t(`sourceValue.${r.source}`)}</td>
      <td>{t(`actionValue.${r.action}`)}</td>
      <td>{r.productName ?? "—"}{r.partnerCenterSubscriptionId && <><br /><span className="muted small">{r.partnerCenterSubscriptionId}</span></>}</td>
      <td className="num">{r.quantityBefore ?? "—"} → {r.quantityAfter ?? "—"}{r.statusAfter && r.statusAfter !== r.statusBefore && <><br /><span className="muted small">{r.statusBefore ?? "—"} → {r.statusAfter}</span></>}</td>
      <td>
        <span className={`badge ${resultTone[r.result]}`}>{t(`resultValue.${r.result}`)}</span>
        {r.detail && <><br /><span className="small">{r.detail}</span></>}
        {r.resultCode && <><br /><span className="muted small">{r.resultCode}</span></>}
      </td>
      <td className="small">
        {r.orderNumber
          ? <button type="button" className="link" onClick={() => showOrder(r.orderNumber!)} title={t("showOrder", { order: r.orderNumber })}>{r.orderNumber}</button>
          : "—"}
        {r.partnerCenterRequestId && <><br /><span className="muted">{t("requestId", { id: r.partnerCenterRequestId })}</span></>}
        {r.correlationId && <><br /><span className="muted">{t("correlationId", { id: r.correlationId })}</span></>}
        {r.ipAddress && <><br /><span className="muted" title={r.userAgent ?? undefined}>{t("client", { ip: r.ipAddress })}</span></>}
      </td>
    </tr>
  );

  async function exportCsv() {
    setExporting(true);
    setExportError(null);
    try {
      const blob = await api.subscriptionChangesCsv(filters, lang);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = `cambios-suscripciones-${new Date().toISOString().slice(0, 10)}.csv`;
      link.click();
      URL.revokeObjectURL(url);
    } catch (err) {
      setExportError(errorMessage(err));
    } finally {
      setExporting(false);
    }
  }

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t("lead")}</p>
      <form className="card filters" onSubmit={apply} aria-label={t("filters")}>
        <label>{t("organization")}
          <select value={draft.organizationId ?? ""} onChange={set("organizationId")}>
            <option value="">{t("allOrganizations")}</option>
            {orgs.data?.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
          </select>
        </label>
        <label>{t("from")}<input type="date" value={draft.from ?? ""} onChange={set("from")} /></label>
        <label>{t("to")}<input type="date" value={draft.to ?? ""} onChange={set("to")} /></label>
        <label>{t("action")}
          <select value={draft.action ?? ""} onChange={set("action")}>
            <option value="">{t("any")}</option>
            {actions.map((a) => <option key={a} value={a}>{t(`actionValue.${a}`)}</option>)}
          </select>
        </label>
        <label>{t("source")}
          <select value={draft.source ?? ""} onChange={set("source")}>
            <option value="">{t("any")}</option>
            {sources.map((s) => <option key={s} value={s}>{t(`sourceValue.${s}`)}</option>)}
          </select>
        </label>
        <label>{t("result")}
          <select value={draft.result ?? ""} onChange={set("result")}>
            <option value="">{t("any")}</option>
            {results.map((r) => <option key={r} value={r}>{t(`resultValue.${r}`)}</option>)}
          </select>
        </label>
        <label>{t("user")}<input type="search" value={draft.user ?? ""} onChange={set("user")} /></label>
        <label>{t("order")}<input type="search" value={draft.order ?? ""} onChange={set("order")} placeholder="ORD-…" /></label>
        <label className="inline"><input type="checkbox" checked={grouped} onChange={(e) => setGrouped(e.target.checked)} />{t("groupByOrder")}</label>
        <div className="actions">
          <button type="submit" className="primary">{t("apply")}</button>
          <button type="button" onClick={() => { setDraft({}); setFilters({}); setPage(1); setGrouped(false); }}>{t("clear")}</button>
          <button type="button" disabled={exporting} onClick={() => void exportCsv()}>{exporting ? t("exporting") : t("export")}</button>
        </div>
      </form>
      <div aria-live="polite">{exportError && <p className="alert">{exportError}</p>}</div>
      {rows.error && <p className="alert" role="alert">{rows.error}</p>}
      {rows.loading && <p className="muted" role="status">{common("loading")}</p>}
      {rows.data && rows.data.items.length === 0 && <p className="muted">{t("empty")}</p>}
      {rows.data && rows.data.items.length > 0 && (
        <>
          <p className="muted small" role="status">{t("total", { count: rows.data.totalCount })}</p>
          <div className="table-wrap" tabIndex={0} role="region" aria-label={t("title")}>
            <table>
              <caption className="sr-only">{t("title")}</caption>
              <thead>
                <tr>
                  <th scope="col">{t("when")}</th>
                  <th scope="col">{t("customer")}</th>
                  <th scope="col">{t("who")}</th>
                  <th scope="col">{t("source")}</th>
                  <th scope="col">{t("action")}</th>
                  <th scope="col">{t("subscription")}</th>
                  <th scope="col" className="num">{t("quantity")}</th>
                  <th scope="col">{t("result")}</th>
                  <th scope="col">{t("orderAndRefs")}</th>
                </tr>
              </thead>
              {grouped
                ? groupByOrder(rows.data.items).map((g) => (
                  <Fragment key={g.key}>
                    <tbody aria-label={g.orderNumber ? t("orderGroup", { order: g.orderNumber }) : undefined}>
                      {g.orderNumber && (
                        <tr className="group-row">
                          <th scope="rowgroup" colSpan={9}>
                            {t("orderGroup", { order: g.orderNumber })}
                            <span className="muted small"> · {g.rows.map((r) => t(`resultValue.${r.result}`)).join(" → ")}</span>
                          </th>
                        </tr>
                      )}
                      {g.rows.map(row)}
                    </tbody>
                  </Fragment>
                ))
                : <tbody>{rows.data.items.map(row)}</tbody>}
            </table>
          </div>
          <nav className="pager" aria-label={t("page", { page, pages })}>
            <button type="button" disabled={page <= 1} onClick={() => setPage((p) => p - 1)}>{t("previous")}</button>
            <span className="muted small">{t("page", { page, pages })}</span>
            <button type="button" disabled={page >= pages} onClick={() => setPage((p) => p + 1)}>{t("next")}</button>
          </nav>
        </>
      )}
    </>
  );
}
