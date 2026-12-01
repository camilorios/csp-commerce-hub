"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import type { createApi } from "../../lib/api";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import type { RelaunchPortalResult, SelfServicePortal, SelfServicePortalState } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";
import { ConfirmDialog } from "../ui/ConfirmDialog";
import { LicenseInsightStatus } from "../license-insight/LicenseInsightStatus";
import { KpiCard, KpiGrid } from "../ui/KpiCard";
import { StatusBadge } from "../ui/StatusBadge";

type Api = Pick<ReturnType<typeof createApi>, "selfServicePortals" | "suspendPortal" | "reactivatePortal" | "relaunchPortal" | "relaunchLicenseInsight">;

export const PORTAL_STATES: readonly SelfServicePortalState[] = ["Active", "Unused", "Suspended"];

type Action = { kind: "suspend" | "reactivate" | "relaunch" | "insight"; portal: SelfServicePortal };

/**
 * PORTAL-SS-ADMIN-01: "Portales de autoservicio" in the partner's "Clientes y acceso". Indicators, then each customer with
 * "Suspender" / "Reactivar" (platform admins), "Relanzar" (sync + draft statements, each step under its own policy) and
 * "Gestionar accesos" (the existing read-only members panel). Every action asks for confirmation first.
 *
 * LICENSE-INSIGHT-01 (phase 3): with `insightOn` (MeDto.features.licenseInsight) each customer also shows its license
 * insight (latest read, cut-off date, link to its console view) and, with `canRelaunchInsight` (ManageOrganizations),
 * «Relanzar insight», the existing POST …/license-insight/runs. With the feature off nothing of it is shown.
 */
export function SelfServicePortalsPanel({ api, canSuspend, onManageAccess, insightOn = false, canRelaunchInsight = false }: {
  api: Api; canSuspend: boolean; onManageAccess: (portal: SelfServicePortal) => void; insightOn?: boolean; canRelaunchInsight?: boolean;
}) {
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [state, setState] = useState<SelfServicePortalState | "">("");
  const [page, setPage] = useState(1);
  const [action, setAction] = useState<Action | null>(null);
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const overview = useLoader(() => api.selfServicePortals(query, state || undefined, page), [api, query, state, page]);
  const t = useTranslations("selfServicePortals");
  const common = useTranslations("common");
  const orgT = useTranslations("organizations");
  const format = useFormat();
  const errorMessage = useErrorMessage();

  const data = overview.data;
  const totalPages = data ? Math.max(1, Math.ceil(data.customers.totalCount / data.customers.pageSize)) : 1;

  function relaunchText(result: RelaunchPortalResult, name: string) {
    const code = (c?: string | null) => (c && t.has(`relaunchCode.${c}` as "relaunchCode.NotLinked") ? ` (${t(`relaunchCode.${c}` as "relaunchCode.NotLinked")})` : "");
    const s = result.statements;
    const statements = s.status === "Done"
      ? t("relaunchStatements.Done", { invoice: s.invoiceNumber ?? "—", created: s.created ?? 0, rebuilt: s.rebuilt ?? 0, skipped: s.skippedNotDraft ?? 0 })
        + ((s.linesAssigned ?? 0) > 0 ? `; ${t("linesAssigned", { n: s.linesAssigned ?? 0 })}` : "")
      : t(`relaunchStatements.${s.status}`, { invoice: "", created: 0, rebuilt: 0, skipped: 0 }) + code(s.code);
    return `${t("relaunched", { name })} ${t(`relaunchSync.${result.sync.status}`)}${code(result.sync.code)}; ${statements}.`;
  }

  async function run() {
    if (!action) return;
    const { kind, portal } = action;
    setBusy(true);
    setMessage(null);
    try {
      if (kind === "suspend") {
        await api.suspendPortal(portal, reason.trim());
        setMessage({ ok: true, text: t("suspended", { name: portal.name }) });
      } else if (kind === "reactivate") {
        await api.reactivatePortal(portal);
        setMessage({ ok: true, text: t("reactivated", { name: portal.name }) });
      } else if (kind === "insight") {
        await api.relaunchLicenseInsight(portal.organizationId);
        setMessage({ ok: true, text: t("insightRelaunched", { name: portal.name }) });
      } else {
        const result = await api.relaunchPortal(portal.organizationId);
        setMessage({ ok: true, text: relaunchText(result, portal.name) });
      }
      overview.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
      setAction(null);
      setReason("");
    }
  }

  return (
    <section aria-labelledby="portals-title">
      <h2 id="portals-title" className="mt-0">{t("title")}</h2>
      <p className="muted">{t("lead")}</p>
      {data && (
        <KpiGrid label={t("kpisLabel")}>
          <KpiCard label={t("kpiTotal")} value={data.total} />
          <KpiCard label={t("kpiActive")} value={data.active} tone="ok" definition={t("kpiActiveDefinition")} />
          <KpiCard label={t("kpiUnused")} value={data.unused} definition={t("kpiUnusedDefinition")} />
          <KpiCard label={t("kpiSuspended")} value={data.suspended} tone={data.suspended > 0 ? "err" : "default"} definition={t("kpiSuspendedDefinition")} />
          <KpiCard label={t("kpiLastAccess")} value={data.lastAccessAt ? format.date(data.lastAccessAt) : t("never")}
            footnote={data.lastAccessAt ? format.dateTime(data.lastAccessAt) : undefined} definition={t("kpiLastAccessDefinition")} />
        </KpiGrid>
      )}
      <form className="toolbar mt-3" role="search" onSubmit={(e) => { e.preventDefault(); setPage(1); setQuery(search.trim()); }}>
        <label>
          {t("searchLabel")}
          <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} className="min-w-80" />
        </label>
        <label>
          {t("stateLabel")}
          <select value={state} onChange={(e) => { setPage(1); setState(e.target.value as SelfServicePortalState | ""); }}>
            <option value="">{t("stateAll")}</option>
            {PORTAL_STATES.map((s) => <option key={s} value={s}>{t(`kpi${s}` as "kpiActive")}</option>)}
          </select>
        </label>
        <button type="submit">{t("search")}</button>
      </form>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"} role={message.ok ? "status" : "alert"}>{message.text}</p>}</div>
      {overview.error && <p className="alert" role="alert">{overview.error}</p>}
      {overview.loading && <p className="muted" role="status">{common("loading")}</p>}
      {data && data.customers.items.length === 0 && <p className="muted">{t("none")}</p>}
      {data && data.customers.items.length > 0 && (
        <>
          <div className="table-wrap">
            <table>
              <caption className="muted cell-button">{t("count", { n: data.customers.totalCount })}</caption>
              <thead>
                <tr>
                  <th scope="col">{t("colCustomer")}</th>
                  <th scope="col">{t("colState")}</th>
                  <th scope="col">{t("colAccesses")}</th>
                  <th scope="col">{t("colLastAccess")}</th>
                  {insightOn && <th scope="col">{t("colLicenseInsight")}</th>}
                  <th scope="col"><span className="sr-only">{t("colActions")}</span></th>
                </tr>
              </thead>
              <tbody>
                {data.customers.items.map((p) => (
                  <tr key={p.organizationId}>
                    <td><strong>{p.name}</strong><br /><code className="muted small">{p.partnerCenterTenantId ?? "—"}</code></td>
                    <td>
                      <StatusBadge kind="portal" status={p.state} />
                      {p.state === "Suspended" && p.suspendedAt && (
                        <div className="muted small">
                          {t("suspendedSince", { date: format.dateTime(p.suspendedAt) })}
                          {p.suspensionReason && <> · {p.suspensionReason}</>}
                        </div>
                      )}
                    </td>
                    <td>{t("accesses", { active: p.activeMembers, total: p.totalMembers })}</td>
                    <td>{p.lastAccessAt ? format.dateTime(p.lastAccessAt) : t("never")}</td>
                    {insightOn && (
                      <td>{p.licenseInsight ? <LicenseInsightStatus status={p.licenseInsight} organizationId={p.organizationId} name={p.name} /> : "—"}</td>
                    )}
                    <td>
                      <div className="actions">
                        {canSuspend && p.state !== "Suspended" && (
                          <button className="danger" disabled={busy} onClick={() => setAction({ kind: "suspend", portal: p })}
                            aria-label={`${t("suspend")}: ${p.name}`}>{t("suspend")}</button>
                        )}
                        {canSuspend && p.state === "Suspended" && (
                          <button disabled={busy} onClick={() => setAction({ kind: "reactivate", portal: p })}
                            aria-label={`${t("reactivate")}: ${p.name}`}>{t("reactivate")}</button>
                        )}
                        <button disabled={busy} onClick={() => setAction({ kind: "relaunch", portal: p })}
                          aria-label={`${t("relaunch")}: ${p.name}`}>{t("relaunch")}</button>
                        {insightOn && canRelaunchInsight && p.status === "Active" && p.partnerCenterTenantId && (
                          <button disabled={busy || p.licenseInsight?.state === "InProgress"} onClick={() => setAction({ kind: "insight", portal: p })}
                            aria-label={`${t("insightRelaunch")}: ${p.name}`}>{t("insightRelaunch")}</button>
                        )}
                        <button disabled={busy} onClick={() => onManageAccess(p)}
                          aria-label={`${t("manageAccess")}: ${p.name}`}>{t("manageAccess")}</button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="actions mt-3">
            <button disabled={page <= 1} onClick={() => setPage(page - 1)}>{orgT("previous")}</button>
            <span className="muted">{orgT("page", { page, total: totalPages })}</span>
            <button disabled={page >= totalPages} onClick={() => setPage(page + 1)}>{orgT("next")}</button>
          </div>
        </>
      )}
      {action && (
        <ConfirmDialog
          title={t(`${action.kind}Title`, { name: action.portal.name })}
          open
          danger={action.kind === "suspend"}
          confirmLabel={t(`${action.kind}Confirm`)}
          busy={busy || (action.kind === "suspend" && reason.trim().length < 3)}
          onClose={() => { setAction(null); setReason(""); }}
          onConfirm={() => void run()}
        >
          <p className="mt-0">{t(`${action.kind}Text`)}</p>
          {action.kind === "suspend" && (
            <label>
              {t("suspendReason")}
              <textarea value={reason} maxLength={500} required rows={3} onChange={(e) => setReason(e.target.value)} />
            </label>
          )}
        </ConfirmDialog>
      )}
    </section>
  );
}
