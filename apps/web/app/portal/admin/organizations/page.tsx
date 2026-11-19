"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { AccessRequestsPanel } from "../../../../components/access-requests/AccessRequestsPanel";
import { ManagedPlansPanel } from "../../../../components/managed/ManagedPlansPanel";
import { PlanTagTasksPanel } from "../../../../components/managed/PlanTagTasksPanel";
import { GdapConsoleSummary, GdapStateBadge, GDAP_STATES } from "../../../../components/gdap/GdapConsole";
import { isGuid } from "../../../../lib/catalogAdmin";
import { useErrorMessage, useLabels } from "../../../../lib/i18n";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { GdapState, OrganizationRole, OrganizationSummary } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

export default function OrganizationsAdminPage() {
  const { api, me, refreshMe, setOrganizationId } = useSession();
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<OrganizationSummary | null>(null);
  const [gdap, setGdap] = useState<GdapState | "">("");
  const manager = isPartnerManager(me);
  const t = useTranslations("organizations");
  const common = useTranslations("common");

  const orgs = useLoader(manager ? () => api.organizations(query, page, gdap || undefined) : null, [api, query, page, gdap]);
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
      <AccessRequestsPanel api={api} onApproved={refreshMe} />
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
                <tr><th scope="col">{t("colName")}</th><th scope="col">{t("colCountry")}</th><th scope="col">{t("colTenant")}</th>{gdapOn && <th scope="col">{gt("colGdap")}</th>}<th scope="col"><span className="sr-only">{t("colAction")}</span></th></tr>
              </thead>
              <tbody>
                {orgs.data.items.map((o) => (
                  <tr key={o.id} aria-selected={selected?.id === o.id}>
                    <td><strong>{o.name}</strong></td>
                    <td>{o.countryCode}</td>
                    <td><code>{o.partnerCenterTenantId ?? "—"}</code></td>
                    {gdapOn && <td>{o.gdap ? <GdapStateBadge status={o.gdap} /> : "—"}</td>}
                    <td><button onClick={() => setSelected(o)}>{t("members")}</button></td>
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
      {selected && (
        <MembersPanel
          key={selected.id}
          organization={selected}
          myObjectId={me.objectId}
          onSelfAdded={() => { refreshMe(); setOrganizationId(selected.id); }}
        />
      )}
      {selected && <ManagedPlansPanel key={`plans-${selected.id}`} api={api} organizationId={selected.id} organizationName={selected.name} />}
      <PlanTagTasksPanel api={api} />
    </>
  );
}

function MembersPanel({ organization, myObjectId, onSelfAdded }: {
  organization: OrganizationSummary;
  myObjectId: string | null;
  onSelfAdded: () => void;
}) {
  const { api } = useSession();
  const members = useLoader(() => api.members(organization.id), [api, organization.id]);
  const [objectId, setObjectId] = useState("");
  const [role, setRole] = useState<OrganizationRole>("CustomerAdmin");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const t = useTranslations("organizations");
  const labels = useLabels();
  const errorMessage = useErrorMessage();

  async function add() {
    setBusy(true);
    setMessage(null);
    try {
      const id = objectId.trim();
      await api.addMember(organization.id, id, role);
      setMessage({ ok: true, text: t("memberAdded") });
      setObjectId("");
      members.reload();
      if (id.toLowerCase() === myObjectId?.toLowerCase()) onSelfAdded();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card mt-6" aria-labelledby="members-title">
      <h2 id="members-title" className="mt-0">{t("membersOf", { name: organization.name })}</h2>
      {members.error && <p className="alert" role="alert">{members.error}</p>}
      {members.data?.length === 0 && <p className="muted">{t("noMembers")}</p>}
      {members.data && members.data.length > 0 && (
        <ul>
          {members.data.map((m) => (
            <li key={m.id}><code>{m.userObjectId}</code> · {labels.role(m.role)}{m.userObjectId === myObjectId && ` ${t("you")}`}</li>
          ))}
        </ul>
      )}
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void add(); }}>
        <label>
          {t("objectIdLabel")}
          <input value={objectId} onChange={(e) => setObjectId(e.target.value)} placeholder="00000000-0000-0000-0000-000000000000" className="min-w-88" />
        </label>
        {myObjectId && <button type="button" onClick={() => setObjectId(myObjectId)}>{t("useMyId")}</button>}
        <label>
          {t("role")}
          <select value={role} onChange={(e) => setRole(e.target.value as OrganizationRole)}>
            <option value="CustomerAdmin">{labels.role("CustomerAdmin")}</option>
            <option value="CustomerUser">{labels.role("CustomerUser")}</option>
          </select>
        </label>
        <button type="submit" className="primary" disabled={busy || !isGuid(objectId)}>{t("add")}</button>
      </form>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}
