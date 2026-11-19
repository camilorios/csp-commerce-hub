"use client";

import { Download, RefreshCw } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useMemo, useState } from "react";
import { useErrorMessage, useFormat } from "../../../../../lib/i18n";
import { isPartnerManager } from "../../../../../lib/permissions";
import { useSession } from "../../../../../lib/session";
import { filterCustomers, type PlanFilter } from "../../../../../lib/supportDashboard";
import type { SupportDashboard, SupportSeverity } from "../../../../../lib/types";
import { useLoader } from "../../../../../lib/useLoader";

const severityTone: Record<SupportSeverity, string> = { Low: "", Medium: "", High: "warn", Critical: "bad" };
const gdapTone: Record<string, string> = { Active: "ok", Expiring: "warn", Pending: "warn", Expired: "bad" };
type AgeLabel = "lt1d" | "1to3d" | "3to7d" | "7to30d" | "gt30d";
type GdapLabel = "Active" | "Expiring" | "Pending" | "Expired" | "None" | "Unverified";

/** ADMIN-SUP-01: follow-up board of the support desk (portal-soporte «Admin.cs»), partner staff only. */
export default function SupportDashboardPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const common = useTranslations("common");
  const board = useLoader(manager ? () => api.supportDashboard() : null, [api]);

  if (!manager) return <p className="alert" role="alert">{common("partnerOnly")}</p>;
  return (
    <>
      {board.error && <p className="alert" role="alert">{board.error}</p>}
      {board.loading && !board.data && <p className="muted" role="status">{common("loading")}</p>}
      {board.data && <Board data={board.data} onRefresh={board.reload} />}
    </>
  );
}

function Board({ data, onRefresh }: { data: SupportDashboard; onRefresh: () => void }) {
  const { api } = useSession();
  const t = useTranslations("supportDashboard");
  const desk = useTranslations("supportDesk");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const [plan, setPlan] = useState<PlanFilter>("all");
  const [search, setSearch] = useState("");
  const [exportError, setExportError] = useState<string | null>(null);
  const customers = useMemo(() => filterCustomers(data.customers, plan, search), [data.customers, plan, search]);

  async function exportCsv(view: "customers" | "cases") {
    setExportError(null);
    try {
      const url = URL.createObjectURL(await api.supportDashboardCsv(view));
      const link = document.createElement("a");
      link.href = url;
      link.download = `soporte-${view === "cases" ? "casos-abiertos" : "clientes"}-${new Date().toISOString().slice(0, 10)}.csv`;
      link.click();
      URL.revokeObjectURL(url);
    } catch (err) {
      setExportError(errorMessage(err));
    }
  }

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
          <p className="muted small">{t("generatedAt", { date: format.dateTime(data.generatedAt) })}</p>
        </div>
        <div className="actions">
          <button type="button" onClick={onRefresh}><RefreshCw size={16} aria-hidden="true" /> {t("refresh")}</button>
          <button type="button" onClick={() => void exportCsv("customers")}><Download size={16} aria-hidden="true" /> {t("exportCustomers")}</button>
          <button type="button" onClick={() => void exportCsv("cases")}><Download size={16} aria-hidden="true" /> {t("exportCases")}</button>
        </div>
      </div>
      <div aria-live="polite">{exportError && <p className="alert">{exportError}</p>}</div>

      <section className="dash-kpis" aria-label={t("title")}>
        <Kpi title={t("kpiOpen")} value={data.openCases} sub={t("kpiOpenSub")} />
        <Kpi title={t("kpiUrgent")} value={data.urgentOpenCases} sub={t("kpiUrgentSub")} />
        <Kpi title={t("kpiClosed")} value={data.closedCases} sub={t("kpiClosedSub")} />
        <Kpi title={t("kpiWithPlan")} value={data.customersWithPlan} sub={t("kpiPlanSub")} />
        <Kpi title={t("kpiWithoutPlan")} value={data.customersWithoutPlan} sub={t("kpiPlanSub")} />
      </section>

      <div className="dash-recs">
        <section className="card" aria-labelledby="sd-severity">
          <h2 id="sd-severity" className="mt-0">{t("bySeverity")}</h2>
          <table>
            <thead><tr><th scope="col">{t("colUrgency")}</th><th scope="col">{t("colCount")}</th><th scope="col">{t("colOldest")}</th></tr></thead>
            <tbody>
              {data.openBySeverity.map((s) => (
                <tr key={s.severity}>
                  <td><span className={`badge ${severityTone[s.severity]}`}>{desk(`severity.${s.severity}`)}</span></td>
                  <td>{s.count}</td>
                  <td>{s.oldestOpenedAt ? format.date(s.oldestOpenedAt) : "—"}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
        <section className="card" aria-labelledby="sd-age">
          <h2 id="sd-age" className="mt-0">{t("byAge")}</h2>
          <table>
            <tbody>
              {data.openByAge.map((b) => (
                <tr key={b.label}><th scope="row">{t(`age.${b.label as AgeLabel}`)}</th><td>{b.count}</td></tr>
              ))}
            </tbody>
          </table>
        </section>
      </div>

      <section className="dash-section" aria-labelledby="sd-customers">
        <h2 id="sd-customers" className="section-title">{t("customers")}</h2>
        <div className="toolbar">
          <label>
            {t("filterPlan")}
            <select value={plan} onChange={(e) => setPlan(e.target.value as PlanFilter)}>
              <option value="all">{t("filterAll")}</option>
              <option value="withPlan">{t("filterWithPlan")}</option>
              <option value="withoutPlan">{t("filterWithoutPlan")}</option>
              <option value="withOpen">{t("filterWithOpen")}</option>
            </select>
          </label>
          <label>
            {t("search")}
            <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} />
          </label>
        </div>
        {!data.gdapAvailable && <p className="muted small">{t("gdapPending")}</p>}
        <div className="table-wrap">
          <table>
            <caption className="muted cell-button">{t("customersCount", { shown: customers.length, total: data.customers.length })}</caption>
            <thead>
              <tr>
                <th scope="col">{t("colCustomer")}</th><th scope="col">{t("colPlan")}</th><th scope="col">{t("colOpen")}</th>
                <th scope="col">{t("colUrgent")}</th><th scope="col">{t("colClosed")}</th><th scope="col">{t("colOldestOpen")}</th>
                {data.gdapAvailable && <th scope="col">{t("colGdap")}</th>}
              </tr>
            </thead>
            <tbody>
              {customers.map((c) => (
                <tr key={c.organizationId}>
                  <td><strong>{c.name}</strong>{c.tenantId && <><br /><code className="small">{c.tenantId}</code></>}</td>
                  <td>{c.hasManagedPlan ? c.managedPlans.join(", ") : <span className="badge">{t("noPlan")}</span>}</td>
                  <td>{c.openCases}</td>
                  <td>{c.urgentOpenCases > 0 ? <span className="badge bad">{c.urgentOpenCases}</span> : 0}</td>
                  <td>{c.closedCases}</td>
                  <td>{c.oldestOpenAt ? format.date(c.oldestOpenAt) : "—"}</td>
                  {data.gdapAvailable && <td>{c.gdap ? <span className={`badge ${gdapTone[c.gdap] ?? ""}`}>{t(`gdapState.${c.gdap as GdapLabel}`)}</span> : "—"}</td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      <section className="dash-section" aria-labelledby="sd-cases">
        <h2 id="sd-cases" className="section-title">{t("openCases")}</h2>
        {data.openCaseList.length === 0 ? <p className="muted">{t("noOpenCases")}</p> : (
          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th scope="col">{t("colCase")}</th><th scope="col">{t("colSubject")}</th><th scope="col">{t("colCustomer")}</th>
                  <th scope="col">{t("colUrgency")}</th><th scope="col">{t("colStatus")}</th><th scope="col">{t("colLevel")}</th>
                  <th scope="col">{t("colAge")}</th><th scope="col">{t("colAssigned")}</th>
                </tr>
              </thead>
              <tbody>
                {data.openCaseList.map((c) => (
                  <tr key={c.id}>
                    <td><Link href={`/portal/admin/support?case=${encodeURIComponent(c.id)}`}>{c.number}</Link></td>
                    <td>{c.subject}</td>
                    <td>{c.organizationName}{!c.hasManagedPlan && <> <span className="badge">{t("noPlan")}</span></>}</td>
                    <td><span className={`badge ${severityTone[c.severity]}`}>{desk(`severity.${c.severity}`)}</span></td>
                    <td>{desk(`status.${c.status}`)}</td>
                    <td>{desk(`level.${c.level}`)}</td>
                    <td>{t("days", { n: c.ageDays })}</td>
                    <td>{c.assignedToName ?? t("unassigned")}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>
    </>
  );
}

function Kpi({ title, value, sub }: { title: string; value: number; sub: string }) {
  return (
    <div className="card kpi">
      <span className="eyebrow">{title}</span>
      <strong>{value}</strong>
      <span className="muted small">{sub}</span>
    </div>
  );
}
