"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import type { Api } from "../../lib/api";
import type { AccessRequest, OrganizationRole, OrganizationSummary } from "../../lib/types";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import { useLoader } from "../../lib/useLoader";

type PanelApi = Pick<Api, "accessRequests" | "approveAccess" | "rejectAccess" | "organizations">;

/**
 * Pending access requests (Diagnóstico UX-11): automatic ones from users of customers' own Entra tenants, and the ones
 * sent with the "Solicitar acceso" form. A request without organization shows the company the user typed, and the
 * partner picks the organization when approving it.
 */
export function AccessRequestsPanel({ api, onApproved }: { api: PanelApi; onApproved: () => void }) {
  const requests = useLoader(() => api.accessRequests(), [api]);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const t = useTranslations("accessRequests");
  const errorMessage = useErrorMessage();

  async function decide(fn: () => Promise<void>, text: string) {
    setMessage(null);
    try {
      await fn();
      setMessage({ ok: true, text });
      requests.reload();
      onApproved();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  if (!requests.data || requests.data.length === 0) return null;
  const unassigned = requests.data.filter((r) => !r.organizationId).length;
  return (
    <section className="card mb-6" aria-labelledby="requests-title">
      <h2 id="requests-title" className="mt-0">{t("title", { n: requests.data.length })}</h2>
      {unassigned > 0 && <p className="muted">{t("unassigned", { n: unassigned })}</p>}
      <div className="table-wrap">
        <table>
          <thead><tr><th scope="col">{t("colUser")}</th><th scope="col">{t("colOrganization")}</th><th scope="col">{t("colDate")}</th><th scope="col"><span className="sr-only">{t("colActions")}</span></th></tr></thead>
          <tbody>
            {requests.data.map((r) => <RequestRow key={r.id} api={api} request={r} decide={decide} />)}
          </tbody>
        </table>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}

function RequestRow({ api, request: r, decide }: {
  api: PanelApi;
  request: AccessRequest;
  decide: (fn: () => Promise<void>, text: string) => Promise<void>;
}) {
  const [organization, setOrganization] = useState<OrganizationSummary | null>(null);
  const needsOrganization = !r.organizationId;
  const t = useTranslations("accessRequests");
  const format = useFormat();
  const target = r.organizationId ?? organization?.id;
  const approve = (role: OrganizationRole, text: string) =>
    decide(() => api.approveAccess(r.id, role, needsOrganization ? target ?? undefined : undefined), text);

  return (
    <tr>
      <td>
        <strong>{r.displayName ?? "—"}</strong>
        <div className="muted">{r.userPrincipalName}</div>
        {r.message && <p className="small">“{r.message}”</p>}
      </td>
      <td>
        {r.organizationName ?? <span className="badge warn">{t("noOrganization")}</span>}
        {r.requestedCompanyName && <div className="muted small">{t.rich("requestedCompany", { name: r.requestedCompanyName, strong: (c) => <strong>{c}</strong> })}</div>}
        {needsOrganization && (
          <>
            <div className="muted small">{t("tenant")} <code>{r.tenantId}</code></div>
            <OrganizationPicker api={api} requestId={r.id} initialSearch={r.requestedCompanyName ?? ""} value={organization} onChange={setOrganization} />
          </>
        )}
      </td>
      <td>{format.date(r.createdAt)}</td>
      <td className="actions">
        <button className="primary" disabled={!target} onClick={() => approve("CustomerAdmin", t("approvedAdmin"))}>{t("approveAdmin")}</button>
        <button disabled={!target} onClick={() => approve("CustomerUser", t("approvedUser"))}>{t("approveUser")}</button>
        <button className="danger" onClick={() => decide(() => api.rejectAccess(r.id), t("rejected"))}>{t("reject")}</button>
      </td>
    </tr>
  );
}

/** Finds the organization for a request without one: search by name or tenant, then choose. */
function OrganizationPicker({ api, requestId, initialSearch, value, onChange }: {
  api: PanelApi;
  requestId: string;
  initialSearch: string;
  value: OrganizationSummary | null;
  onChange: (o: OrganizationSummary | null) => void;
}) {
  const [search, setSearch] = useState(initialSearch);
  const [results, setResults] = useState<OrganizationSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const searchId = `org-search-${requestId}`;
  const selectId = `org-select-${requestId}`;
  const t = useTranslations("accessRequests");
  const errorMessage = useErrorMessage();

  async function find() {
    setError(null);
    try {
      const page = await api.organizations(search.trim(), 1);
      setResults(page.items);
      onChange(page.items.length === 1 ? page.items[0] : null);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <div className="mt-3">
      <label htmlFor={searchId} className="small">{t("searchOrganization")}</label>
      <div className="actions">
        <input id={searchId} type="search" value={search} onChange={(e) => setSearch(e.target.value)}
          onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void find(); } }} />
        <button type="button" onClick={() => void find()}>{t("search")}</button>
      </div>
      {results && (results.length === 0
        ? <p className="muted small" role="status">{t("noResults")}</p>
        : (
          <label htmlFor={selectId} className="small">
            {t("assignTo")}
            <select id={selectId} value={value?.id ?? ""} onChange={(e) => onChange(results.find((o) => o.id === e.target.value) ?? null)}>
              <option value="">{t("chooseOrganization")}</option>
              {results.map((o) => <option key={o.id} value={o.id}>{o.partnerCenterTenantId ? o.name : t("noTenant", { name: o.name })}</option>)}
            </select>
          </label>
        ))}
      {error && <p className="alert small" role="alert">{error}</p>}
    </div>
  );
}
