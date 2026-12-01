"use client";

import { useTranslations } from "next-intl";
import { useSearchParams } from "next/navigation";
import { useState } from "react";
import { ManagedPlansPanel } from "../../../../components/managed/ManagedPlansPanel";
import { PlanTagTasksPanel } from "../../../../components/managed/PlanTagTasksPanel";
import { GdapConsoleSummary, GdapStateBadge, GDAP_STATES } from "../../../../components/gdap/GdapConsole";
import { PORTAL_STATES, SelfServicePortalsPanel } from "../../../../components/portals/SelfServicePortalsPanel";
import { LicenseInsightStatus } from "../../../../components/license-insight/LicenseInsightStatus";
import { StatusBadge } from "../../../../components/ui/StatusBadge";
import { useFormat, useLabels } from "../../../../lib/i18n";
import { canRelaunchLicenseInsight, licenseInsightEnabled } from "../../../../lib/licenseInsight";
import { isPartnerManager, isPlatformAdmin } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { GdapState, Member, OrganizationSummary, SelfServicePortalState } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

type Tab = "customers" | "portals";
type SelectedOrganization = Pick<OrganizationSummary, "id" | "name">;

export default function OrganizationsAdminPage() {
  const { api, me } = useSession();
  // CSPHUB-UI-05: the console's header search opens this page with ?q=<name>.
  const params = useSearchParams();
  const initial = params?.get("q") ?? "";
  // PORTAL-SS-ADMIN-01: ?tab=portals opens "Portales de autoservicio".
  const [tab, setTab] = useState<Tab>(params?.get("tab") === "portals" ? "portals" : "customers");
  const [search, setSearch] = useState(initial);
  const [query, setQuery] = useState(initial);
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<SelectedOrganization | null>(null);
  const [gdap, setGdap] = useState<GdapState | "">("");
  const [portal, setPortal] = useState<SelfServicePortalState | "">("");
  const manager = isPartnerManager(me);
  // LICENSE-INSIGHT-01 (phase 3): the insight state in «Portales de autoservicio», only with the feature on.
  const insightOn = licenseInsightEnabled(me);
  const t = useTranslations("organizations");
  const common = useTranslations("common");
  const pt = useTranslations("selfServicePortals");

  const orgs = useLoader(manager && tab === "customers" ? () => api.organizations(query, page, gdap || undefined, portal || undefined) : null,
    [api, query, page, gdap, portal, tab]);
  // GDAP-01: column, filter and summary only while the partner has the GDAP read on.
  const gdapSummary = useLoader(manager ? () => api.gdapSummary() : null, [api]);
  const gdapOn = gdapSummary.data?.enabled === true;
  const gt = useTranslations("gdap");

  if (!manager) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  const totalPages = orgs.data ? Math.max(1, Math.ceil(orgs.data.totalCount / orgs.data.pageSize)) : 1;

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t("lead")}</p>
      <div role="tablist" aria-label={t("tabsLabel")} className="actions mb-4">
        {(["customers", "portals"] as const).map((k) => (
          <button key={k} type="button" role="tab" id={`tab-${k}`} aria-controls={tab === k ? `panel-${k}` : undefined} aria-selected={tab === k} tabIndex={tab === k ? 0 : -1}
            className={tab === k ? "primary" : undefined}
            onClick={() => { setTab(k); setSelected(null); }}
            onKeyDown={(e) => {
              if (e.key !== "ArrowRight" && e.key !== "ArrowLeft") return;
              const next = k === "customers" ? "portals" : "customers";
              setTab(next);
              setSelected(null);
              document.getElementById(`tab-${next}`)?.focus();
            }}>
            {k === "customers" ? t("tabCustomers") : t("tabPortals")}
          </button>
        ))}
      </div>
      {tab === "customers" && (
        <div role="tabpanel" id="panel-customers" aria-labelledby="tab-customers">
          <form className="toolbar" role="search" onSubmit={(e) => { e.preventDefault(); setPage(1); setQuery(search.trim()); setSelected(null); }}>
            <label>
              {t("searchLabel")}
              <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} className="min-w-80" />
            </label>
            {gdapOn && (
              <label>
                {gt("filterLabel")}
                <select value={gdap} onChange={(e) => { setPage(1); setGdap(e.target.value as GdapState | ""); setSelected(null); }}>
                  <option value="">{gt("filterAll")}</option>
                  {GDAP_STATES.map((s) => <option key={s} value={s}>{gt(`consoleState.${s}`)}</option>)}
                </select>
              </label>
            )}
            <label>
              {t("portalFilterLabel")}
              <select value={portal} onChange={(e) => { setPage(1); setPortal(e.target.value as SelfServicePortalState | ""); setSelected(null); }}>
                <option value="">{t("portalFilterAll")}</option>
                {PORTAL_STATES.map((s) => <option key={s} value={s}>{pt(`kpi${s}` as "kpiActive")}</option>)}
              </select>
            </label>
            <button type="submit">{t("search")}</button>
          </form>
          {gdapOn && gdapSummary.data && <GdapConsoleSummary summary={gdapSummary.data} onPick={(s) => { setPage(1); setGdap(s); setSelected(null); }} />}
          {orgs.error && <p className="alert" role="alert">{orgs.error}</p>}
          {orgs.loading && <p className="muted" role="status">{common("loading")}</p>}
          {orgs.data && (
            <>
              <div className="table-wrap">
                <table>
                  <caption className="muted cell-button">{t("count", { n: orgs.data.totalCount })}</caption>
                  <thead>
                    <tr><th scope="col">{t("colName")}</th><th scope="col">{t("colCountry")}</th><th scope="col">{t("colTenant")}</th><th scope="col">{t("colPortal")}</th>{gdapOn && <th scope="col">{gt("colGdap")}</th>}<th scope="col"><span className="sr-only">{t("colAction")}</span></th></tr>
                  </thead>
                  <tbody>
                    {orgs.data.items.map((o) => (
                      <tr key={o.id} aria-selected={selected?.id === o.id}>
                        <td><strong>{o.name}</strong></td>
                        <td>{o.countryCode}</td>
                        <td><code>{o.partnerCenterTenantId ?? "—"}</code></td>
                        <td>
                          {o.portal ? <StatusBadge kind="portal" status={o.portal} /> : "—"}
                          {insightOn && <LicenseInsightStatus status={o.licenseInsight} organizationId={o.id} name={o.name} compact />}
                        </td>
                        {gdapOn && <td>{o.gdap ? <GdapStateBadge status={o.gdap} /> : "—"}</td>}
                        <td><button onClick={() => setSelected(o)} aria-label={`${t("members")}: ${o.name}`}>{t("members")}</button></td>
                      </tr>
                    ))}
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
        </div>
      )}
      {tab === "portals" && (
        <div role="tabpanel" id="panel-portals" aria-labelledby="tab-portals">
          <SelfServicePortalsPanel api={api} canSuspend={isPlatformAdmin(me)}
            insightOn={insightOn} canRelaunchInsight={canRelaunchLicenseInsight(me)}
            onManageAccess={(p) => setSelected({ id: p.organizationId, name: p.name })} />
        </div>
      )}
      {selected && (
        <MembersPanel key={selected.id} organization={selected} myObjectId={me.objectId} />
      )}
      {selected && tab === "customers" && <ManagedPlansPanel key={`plans-${selected.id}`} api={api} organizationId={selected.id} organizationName={selected.name} />}
      <PlanTagTasksPanel api={api} />
    </>
  );
}

/**
 * ACCESS-AUTO-01: read-only. Customers' Global Administrators get in automatically and lose access when the role is gone,
 * so the console only shows who got in, their last session, whether they still were Global Administrator, and why the
 * rule removed someone.
 */
function MembersPanel({ organization, myObjectId }: { organization: SelectedOrganization; myObjectId: string | null }) {
  const { api } = useSession();
  const members = useLoader(() => api.members(organization.id), [api, organization.id]);
  const t = useTranslations("organizations");
  const labels = useLabels();
  const format = useFormat();

  const globalAdmin = (m: Member) => (m.isGlobalAdmin == null ? t("unknown") : m.isGlobalAdmin ? t("yes") : t("no"));
  const status = (m: Member) => {
    if (m.active) return t("active");
    const since = t("revoked", { date: m.revokedAt ? format.dateTime(m.revokedAt) : t("never") });
    const key = `revokedReason.${m.revokedReason}` as "revokedReason.NotGlobalAdmin";
    const reason = m.revokedReason && t.has(key) ? t(key) : null;
    return reason ? `${since} · ${reason}` : since;
  };

  return (
    <section className="card mt-6" aria-labelledby="members-title">
      <h2 id="members-title" className="mt-0">{t("membersOf", { name: organization.name })}</h2>
      <p className="muted">{t("membersLead")}</p>
      {members.error && <p className="alert" role="alert">{members.error}</p>}
      {members.data?.length === 0 && <p className="muted">{t("noMembers")}</p>}
      {members.data && members.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <caption className="sr-only">{t("membersOf", { name: organization.name })}</caption>
            <thead>
              <tr>
                <th scope="col">{t("colMember")}</th>
                <th scope="col">{t("colOrigin")}</th>
                <th scope="col">{t("colLastSignIn")}</th>
                <th scope="col">{t("colGlobalAdmin")}</th>
                <th scope="col">{t("colStatus")}</th>
              </tr>
            </thead>
            <tbody>
              {members.data.map((m) => (
                <tr key={m.id}>
                  <td>
                    <strong>{m.email ?? <code>{m.userObjectId}</code>}</strong>
                    {m.userObjectId === myObjectId && ` ${t("you")}`}
                    <br /><span className="muted">{labels.role(m.role)}</span>
                  </td>
                  <td>{t(`origin.${m.origin ?? "Manual"}`)}</td>
                  <td>{m.lastSignInAt ? format.dateTime(m.lastSignInAt) : t("never")}</td>
                  <td>{globalAdmin(m)}</td>
                  <td><span className={m.active ? "badge ok" : "badge bad"}>{status(m)}</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
