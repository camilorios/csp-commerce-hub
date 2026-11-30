"use client";

import { BarChart3, Download } from "lucide-react";
import { useTranslations } from "next-intl";
import { useState, type ReactNode } from "react";
import type { Api, LicenseInsightScope, LicenseInsightUserFilters } from "../../lib/api";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import { COPILOT_KEY, exportFileName, notice, SEGMENTS, totals, unusedSeats } from "../../lib/licenseInsight";
import type { LicenseInsightLicense, LicenseInsightOverview, LicenseInsightReport, LicenseInsightSegment, LicenseInsightUser } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";
import { Callout } from "../ui/Callout";
import { CopyButton } from "../ui/CopyButton";
import { DataTable, type Column } from "../ui/DataTable";
import { EmptyState } from "../ui/EmptyState";
import { KpiCard, KpiGrid } from "../ui/KpiCard";
import styles from "./LicenseInsightView.module.css";

type ViewApi = Pick<Api, "licenseInsightUsers" | "licenseInsightExport">;

export interface LicenseInsightViewProps {
  api: ViewApi;
  organizationId: string;
  scope: LicenseInsightScope;
  overview: LicenseInsightOverview;
  /** Admin consent link of the portal app for the customer's tenant («Autorizar el insight de licencias»). */
  consentUrl?: string | null;
  /** Console only: «Relanzar» and anything else next to the export button. */
  actions?: ReactNode;
}

/**
 * LICENSE-INSIGHT-01 (phase 2): the license and Microsoft 365 usage report of one customer, shared by the self-service
 * portal (the customer's Global Administrator) and the partner console. Read and export only; the console adds
 * «Relanzar» through `actions`. The cut-off date of the reports (about 48 h behind) is always on screen.
 */
export function LicenseInsightView({ api, organizationId, scope, overview, consentUrl, actions }: LicenseInsightViewProps) {
  const t = useTranslations("licenseInsight");
  const format = useFormat();
  const report = overview.report ?? null;
  const state = notice(overview);
  const latest = overview.latestRun;

  return (
    <div className={styles.view}>
      <div className={styles.bar}>
        <p className={styles.cutoff} data-testid="license-insight-cutoff">
          <strong>{t("cutoff")}</strong>{" "}
          {report?.run.reportRefreshDate ? format.day(report.run.reportRefreshDate) : t("cutoffUnknown")}
          {" · "}<span className="muted">{t("cutoffDelay")}</span>
          {report && <span className="muted">{" · "}{t("period", { days: Number(report.run.period.slice(1)) || 30 })}</span>}
          {report?.run.completedAt && <span className="muted">{" · "}{t("readAt", { date: format.dateTime(report.run.completedAt) })}</span>}
        </p>
        <div className="actions">
          {report && <ExportButton api={api} organizationId={organizationId} scope={scope} report={report} />}
          {actions}
        </div>
      </div>

      {state === "inProgress" && <Callout tone="info" title={t("inProgressTitle")}>{t("inProgressText")}</Callout>}
      {state === "consentRequired" && (
        <Callout tone="warn" title={t("consentTitle")}
          action={consentUrl && (
            <span className="actions">
              <a className="button primary" href={consentUrl} target="_blank" rel="noopener noreferrer">{t("consentAction")}</a>
              {scope === "partner" && <CopyButton value={consentUrl} label={t("consentCopy")} />}
            </span>
          )}>
          <p className="mt-0">{scope === "customer" ? t("consentTextCustomer") : t("consentTextPartner")}</p>
        </Callout>
      )}
      {state === "failed" && (
        <Callout tone="err" title={t("failedTitle")}>
          <p className="mt-0">{scope === "customer" ? t("failedTextCustomer") : t("failedTextPartner")}</p>
          {scope === "partner" && latest?.error && <p className="small"><code>{latest.error}</code></p>}
        </Callout>
      )}

      {!report && state !== "inProgress" && (
        <EmptyState icon={BarChart3} title={t("emptyTitle")}>
          <p className="mt-0">{scope === "customer" ? t("emptyTextCustomer") : t("emptyTextPartner")}</p>
        </EmptyState>
      )}
      {report && <Report api={api} organizationId={organizationId} scope={scope} report={report} />}
    </div>
  );
}

function ExportButton({ api, organizationId, scope, report }: { api: ViewApi; organizationId: string; scope: LicenseInsightScope; report: LicenseInsightReport }) {
  const t = useTranslations("licenseInsight");
  const errorMessage = useErrorMessage();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function download() {
    setBusy(true);
    setError(null);
    try {
      const blob = await api.licenseInsightExport(organizationId, scope);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = exportFileName(report);
      document.body.appendChild(link);
      link.click();
      link.remove();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <button className="primary" onClick={download} disabled={busy} aria-busy={busy || undefined}>
        <Download size={16} aria-hidden="true" /> {busy ? t("exporting") : t("export")}
      </button>
      {error && <p className="alert" role="alert">{t("exportFailed", { error })}</p>}
    </>
  );
}

function Report({ api, organizationId, scope, report }: { api: ViewApi; organizationId: string; scope: LicenseInsightScope; report: LicenseInsightReport }) {
  const t = useTranslations("licenseInsight");
  const format = useFormat();
  const sum = totals(report);
  const concealed = report.run.namesConcealed;
  const pct = (value: number | null | undefined) => (value == null ? t("noUsageData") : `${format.number(value, { maximumFractionDigits: 1 })} %`);
  const count = (value: number | null | undefined) => (value == null ? "—" : format.number(value));
  const copilotMissing = !report.run.copilotAvailable && !report.tools.some((x) => x.key === COPILOT_KEY);

  return (
    <>
      <KpiGrid label={t("kpisLabel")}>
        <KpiCard label={t("kpiAssigned")} value={count(sum.assigned)}
          footnote={sum.purchased != null ? t("kpiAssignedOf", { purchased: format.number(sum.purchased) }) : undefined} />
        <KpiCard label={t("kpiActive")} period={t("kpiPeriod")} value={count(sum.activeUsers)} tone="ok"
          footnote={concealed ? t("kpiConcealed") : t("kpiActiveNote")} />
        <KpiCard label={t("kpiInactive")} period={t("kpiPeriod")} value={count(sum.inactiveUsers)} tone={sum.inactiveUsers ? "warn" : "default"}
          footnote={concealed ? t("kpiConcealed") : t("kpiInactiveNote")} />
        <KpiCard label={t("kpiAdoption")} value={sum.adoption == null ? "—" : pct(sum.adoption)} definition={t("kpiAdoptionDefinition")}
          footnote={concealed ? t("kpiConcealed") : t("kpiAdoptionNote", { users: format.number(report.run.usersLicensed) })} />
        <KpiCard label={t("kpiUnused")} value={count(concealed ? sum.available + sum.assignedToDisabled : sum.available + (sum.assignedToInactive ?? 0) + sum.assignedToDisabled)}
          tone="warn" definition={t("kpiUnusedDefinition")}
          footnote={t("kpiUnusedNote", { available: sum.available, inactive: sum.assignedToInactive ?? 0, disabled: sum.assignedToDisabled })} />
      </KpiGrid>

      {concealed && (
        <Callout tone="info" title={t("concealedTitle")}>
          <p className="mt-0">{t("concealedText")}</p>
          <ol className={styles.steps}>
            <li>{t("concealedStep1")}</li>
            <li>{t("concealedStep2")}</li>
            <li>{t("concealedStep3")}</li>
          </ol>
          <p className="small muted">{t("concealedNote")}</p>
        </Callout>
      )}

      <div className={styles.columns}>
        <section className="card" aria-labelledby="li-tools">
          <h2 id="li-tools" className="mt-0">{t("toolsTitle")}</h2>
          <p className="muted small">{t("toolsLead")}</p>
          <div className="table-wrap">
            <table>
              <caption className="sr-only">{t("toolsTitle")}</caption>
              <thead>
                <tr>
                  <th scope="col">{t("colTool")}</th>
                  <th scope="col" className="num">{t("colLicensedUsers")}</th>
                  <th scope="col" className="num">{t("colUsing")}</th>
                  <th scope="col">{t("colAdoption")}</th>
                </tr>
              </thead>
              <tbody>
                {report.tools.map((tool) => (
                  <tr key={tool.key}>
                    <th scope="row">{tool.label}</th>
                    <td className="num">{format.number(tool.licensedUsers)}</td>
                    <td className="num">{count(tool.usersUsing)}</td>
                    <td><Meter value={tool.adoptionPercent} label={pct(tool.adoptionPercent)} /></td>
                  </tr>
                ))}
                {copilotMissing && (
                  <tr>
                    <th scope="row">{t("copilot")}</th>
                    <td className="num">—</td>
                    <td className="num">—</td>
                    <td className="muted">{t("noUsageData")}</td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
          {copilotMissing && <p className="muted small">{t("copilotUnavailable")}</p>}
        </section>

        <section className="card" aria-labelledby="li-segments">
          <h2 id="li-segments" className="mt-0">{t("segmentsTitle")}</h2>
          <p className="muted small">{t("segmentsLead")}</p>
          {concealed || report.segments.length === 0 ? <p className="muted">{t("noUsageData")}</p> : (
            <div className="table-wrap">
              <table>
                <caption className="sr-only">{t("segmentsTitle")}</caption>
                <thead>
                  <tr><th scope="col">{t("colSegment")}</th><th scope="col" className="num">{t("colUsers")}</th><th scope="col">{t("colShare")}</th></tr>
                </thead>
                <tbody>
                  {SEGMENTS.map((segment) => {
                    const s = report.segments.find((x) => x.segment === segment);
                    return (
                      <tr key={segment}>
                        <th scope="row">{t(`segment.${segment}`)}<br /><span className="muted small">{t(`segmentHint.${segment}`)}</span></th>
                        <td className="num">{format.number(s?.users ?? 0)}</td>
                        <td><Meter value={s?.percent ?? 0} label={pct(s?.percent ?? 0)} /></td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
          {report.run.licensedWithoutMeasurableTools > 0 && (
            <p className="muted small">{t("withoutMeasurable", { n: report.run.licensedWithoutMeasurableTools })}</p>
          )}
        </section>
      </div>

      <LicenseInventory licenses={report.licenses} concealed={concealed} />

      {concealed
        ? (
          <section className="card mt-6" aria-labelledby="li-users">
            <h2 id="li-users" className="mt-0">{t("usersTitle")}</h2>
            <p className="muted">{t("usersConcealed")}</p>
          </section>
        )
        : <UserDetail api={api} organizationId={organizationId} scope={scope} report={report} />}
    </>
  );
}

/** A bar for a percentage, with the number in words next to it (never the bar alone). */
function Meter({ value, label }: { value: number | null | undefined; label: string }) {
  return (
    <span className={styles.meter}>
      {value != null && <span className={styles.track} aria-hidden="true"><span className={styles.fill} style={{ width: `${Math.min(100, Math.max(0, value))}%` }} /></span>}
      <span className={styles.meterLabel}>{label}</span>
    </span>
  );
}

function LicenseInventory({ licenses, concealed }: { licenses: LicenseInsightLicense[]; concealed: boolean }) {
  const t = useTranslations("licenseInsight");
  const format = useFormat();
  const n = (value: number | null | undefined) => (value == null ? "—" : format.number(value));
  const statusLabel = (s: string | null) => {
    if (!s || s === "Enabled") return null;
    const key = `licenseStatus.${s}` as "licenseStatus.Warning";
    return t.has(key) ? t(key) : s;
  };
  const columns: Column<LicenseInsightLicense>[] = [
    {
      key: "name", header: t("colLicense"), sortValue: (l) => l.displayName,
      cell: (l) => (
        <>
          <strong>{l.displayName}</strong>{statusLabel(l.capabilityStatus) && <> <span className="badge warn">{statusLabel(l.capabilityStatus)}</span></>}
          <br /><code className="small">{l.skuPartNumber}</code>
        </>
      ),
    },
    { key: "purchased", header: t("colPurchased"), numeric: true, sortValue: (l) => l.purchased ?? Number.MAX_SAFE_INTEGER, cell: (l) => (l.unlimited ? t("unlimited") : n(l.purchased)) },
    { key: "assigned", header: t("colAssigned"), numeric: true, sortValue: (l) => l.assigned, cell: (l) => n(l.assigned) },
    { key: "available", header: t("colAvailable"), numeric: true, sortValue: (l) => l.available ?? -1, cell: (l) => (l.unlimited ? t("unlimited") : n(l.available)) },
    { key: "inactive", header: t("colInactiveHolders"), numeric: true, sortValue: (l) => l.inactiveUsers ?? -1, cell: (l) => (l.inactiveUsers == null ? t("noUsageData") : n(l.inactiveUsers)) },
    { key: "disabled", header: t("colDisabled"), numeric: true, sortValue: (l) => l.assignedToDisabled, cell: (l) => n(l.assignedToDisabled) },
    {
      key: "unused", header: t("colUnused"), numeric: true, sortValue: (l) => unusedSeats(l) ?? -1,
      cell: (l) => { const u = unusedSeats(l); return u == null ? "—" : u > 0 ? <strong>{n(u)}</strong> : n(u); },
    },
    {
      key: "adoption", header: t("colAverageAdoption"), numeric: true, sortValue: (l) => l.averageAdoption ?? -1,
      cell: (l) => (l.averageAdoption == null ? t("noUsageData") : `${format.number(l.averageAdoption, { maximumFractionDigits: 1 })} %`),
    },
  ];
  return (
    <section className="card mt-6" aria-labelledby="li-licenses">
      <h2 id="li-licenses" className="mt-0">{t("licensesTitle")}</h2>
      <p className="muted small">{concealed ? t("licensesLeadConcealed") : t("licensesLead")}</p>
      <DataTable caption={t("licensesTitle")} columns={columns} rows={licenses} rowKey={(l) => l.skuPartNumber}
        empty={{ title: t("licensesEmpty") }} pageSize={50} />
    </section>
  );
}

const PAGE_SIZE = 25;

function UserDetail({ api, organizationId, scope, report }: { api: ViewApi; organizationId: string; scope: LicenseInsightScope; report: LicenseInsightReport }) {
  const t = useTranslations("licenseInsight");
  const format = useFormat();
  const [draft, setDraft] = useState("");
  const [filters, setFilters] = useState<LicenseInsightUserFilters>({});
  const [page, setPage] = useState(1);
  const users = useLoader(() => api.licenseInsightUsers(organizationId, scope, filters, page, PAGE_SIZE),
    [api, organizationId, scope, filters.segment, filters.sku, filters.search, page, report.run.id]);
  const data = users.data;
  const totalPages = data ? Math.max(1, Math.ceil(data.totalCount / data.pageSize)) : 1;
  const apply = (next: LicenseInsightUserFilters) => { setPage(1); setFilters(next); };

  return (
    <section className="card mt-6" aria-labelledby="li-users">
      <h2 id="li-users" className="mt-0">{t("usersTitle")}</h2>
      <p className="muted small">{t("usersLead")}</p>
      <form className="toolbar" role="search" onSubmit={(e) => { e.preventDefault(); apply({ ...filters, search: draft.trim() || undefined }); }}>
        <label>
          {t("searchLabel")}
          <input type="search" value={draft} onChange={(e) => setDraft(e.target.value)} placeholder={t("searchPlaceholder")} />
        </label>
        <label>
          {t("segmentFilter")}
          <select value={filters.segment ?? ""} onChange={(e) => apply({ ...filters, segment: e.target.value || undefined })}>
            <option value="">{t("allSegments")}</option>
            {[...SEGMENTS, "NoMeasurableTools" as LicenseInsightSegment].map((s) => <option key={s} value={s}>{t(`segment.${s}`)}</option>)}
          </select>
        </label>
        <label>
          {t("licenseFilter")}
          <select value={filters.sku ?? ""} onChange={(e) => apply({ ...filters, sku: e.target.value || undefined })}>
            <option value="">{t("allLicenses")}</option>
            {report.licenses.map((l) => <option key={l.skuPartNumber} value={l.skuPartNumber}>{l.displayName}</option>)}
          </select>
        </label>
        <button type="submit">{t("search")}</button>
      </form>
      {users.error && <p className="alert" role="alert">{users.error}</p>}
      {users.loading && <p className="muted" role="status">{t("loadingUsers")}</p>}
      {data && data.items.length === 0 && <p className="muted">{t("usersEmpty")}</p>}
      {data && data.items.length > 0 && (
        <>
          <div className="table-wrap">
            <table>
              <caption className="muted cell-button">{t("usersCount", { n: data.totalCount })}</caption>
              <thead>
                <tr>
                  <th scope="col">{t("colUser")}</th>
                  <th scope="col">{t("colDepartment")}</th>
                  <th scope="col">{t("colLicenses")}</th>
                  <th scope="col">{t("colSegment")}</th>
                  <th scope="col" className="num">{t("colAdoption")}</th>
                  <th scope="col">{t("colUnusedTools")}</th>
                  <th scope="col">{t("colLastActivity")}</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((u) => <UserRow key={u.userPrincipalName} user={u} />)}
              </tbody>
            </table>
          </div>
          <div className="actions mt-3">
            <button disabled={page <= 1} onClick={() => setPage(page - 1)}>{t("previous")}</button>
            <span className="muted">{t("page", { page, total: totalPages })}</span>
            <button disabled={page >= totalPages} onClick={() => setPage(page + 1)}>{t("next")}</button>
          </div>
        </>
      )}
      {data && <p className="muted small">{format.number(data.totalCount)} · {t("usersFootnote")}</p>}
    </section>
  );
}

const segmentTone: Record<LicenseInsightSegment, string> = { Inactive: "badge bad", Low: "badge warn", Medium: "badge info", High: "badge ok", NoMeasurableTools: "badge" };

function UserRow({ user: u }: { user: LicenseInsightUser }) {
  const t = useTranslations("licenseInsight");
  const format = useFormat();
  return (
    <tr>
      <td><strong>{u.displayName ?? u.userPrincipalName}</strong><br /><span className="muted small">{u.userPrincipalName}</span></td>
      <td>{u.department}{u.jobTitle && <><br /><span className="muted small">{u.jobTitle}</span></>}</td>
      <td className="small">{u.licenses.map((l) => l.displayName).join("; ") || "—"}</td>
      <td><span className={segmentTone[u.segment]}>{t(`segment.${u.segment}`)}</span></td>
      <td className="num">{u.measurableTools > 0 ? `${format.number(u.adoptionPercent, { maximumFractionDigits: 1 })} %` : "—"}</td>
      <td className="small">{u.unusedTools.join(", ") || "—"}</td>
      <td>{u.lastActivityDate ? format.day(u.lastActivityDate) : t("never")}</td>
    </tr>
  );
}
