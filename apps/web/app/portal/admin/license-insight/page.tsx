"use client";

import { RotateCw } from "lucide-react";
import { useTranslations } from "next-intl";
import { useSearchParams } from "next/navigation";
import { Suspense, useState } from "react";
import { LicenseInsightView } from "../../../../components/license-insight/LicenseInsightView";
import { usePortalConfig } from "../../../../components/Providers";
import { PageHeader } from "../../../../components/ui/PageHeader";
import { adminConsentUrl } from "../../../../lib/authErrors";
import { useErrorMessage } from "../../../../lib/i18n";
import { canRelaunchLicenseInsight, canSeeLicenseInsightConsole } from "../../../../lib/licenseInsight";
import { useSession } from "../../../../lib/session";
import type { OrganizationSummary } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

type Selected = Pick<OrganizationSummary, "id" | "name" | "partnerCenterTenantId">;

/**
 * LICENSE-INSIGHT-01 (phase 2): the license and usage insight of each customer in the partner console. Every partner role
 * sees it and exports it (PartnerStaff); «Relanzar» is only for ManageOrganizations (PlatformAdmin, PartnerOperator), so
 * FinanceAnalyst reads without relaunching. ?org=<id> opens a customer directly.
 */
export default function LicenseInsightConsolePage() {
  return <Suspense><LicenseInsightConsole /></Suspense>;
}

function LicenseInsightConsole() {
  const { api, me } = useSession();
  const t = useTranslations("licenseInsight");
  const common = useTranslations("common");
  const params = useSearchParams();
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState<string | null>(null);
  const [selected, setSelected] = useState<Selected | null>(null);
  const initialOrg = params?.get("org") ?? null;
  const allowed = canSeeLicenseInsightConsole(me);

  const results = useLoader(allowed && query !== null ? () => api.organizations(query, 1) : null, [api, query, allowed]);
  // ?org=<id>: the organization is read once to show its name.
  const fromUrl = useLoader(allowed && initialOrg && !selected ? () => api.organizations(initialOrg, 1) : null, [api, initialOrg, allowed]);
  const current: Selected | null = selected ?? fromUrl.data?.items.find((o) => o.id === initialOrg) ?? null;

  if (!allowed) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  return (
    <>
      <PageHeader title={t("consoleTitle")} context={<p>{t("consoleLead")}</p>} />
      <form className="toolbar" role="search" onSubmit={(e) => { e.preventDefault(); setQuery(search.trim()); }}>
        <label>
          {t("customerSearchLabel")}
          <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} className="min-w-80" />
        </label>
        <button type="submit">{t("search")}</button>
      </form>
      {results.error && <p className="alert" role="alert">{results.error}</p>}
      {results.data && (
        results.data.items.length === 0
          ? <p className="muted">{t("noCustomers")}</p>
          : (
            <ul className="actions mb-4" aria-label={t("customerResults")}>
              {results.data.items.map((o) => (
                <li key={o.id}>
                  <button type="button" className={current?.id === o.id ? "primary" : undefined} aria-pressed={current?.id === o.id}
                    onClick={() => setSelected(o)}>{o.name}</button>
                </li>
              ))}
            </ul>
          )
      )}
      {current ? <CustomerInsight key={current.id} organization={current} canRelaunch={canRelaunchLicenseInsight(me)} />
        : <p className="muted">{t("pickCustomer")}</p>}
    </>
  );
}

function CustomerInsight({ organization, canRelaunch }: { organization: Selected; canRelaunch: boolean }) {
  const { api } = useSession();
  const config = usePortalConfig();
  const t = useTranslations("licenseInsight");
  const common = useTranslations("common");
  const errorMessage = useErrorMessage();
  const overview = useLoader(() => api.licenseInsight(organization.id, "partner"), [api, organization.id]);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const running = overview.data?.latestRun?.status === "Pending" || overview.data?.latestRun?.status === "Running";
  // The customer's own admin consent link, to send it to them when the read is ConsentRequired.
  const consentUrl = config.entra.clientId && organization.partnerCenterTenantId
    ? adminConsentUrl(config.entra.clientId, organization.partnerCenterTenantId) : null;

  async function relaunch() {
    setBusy(true);
    setMessage(null);
    try {
      await api.relaunchLicenseInsight(organization.id);
      setMessage({ ok: true, text: t("relaunched") });
      overview.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="li-customer" className="mt-4">
      <h2 id="li-customer">{t("customerHeading", { name: organization.name })}</h2>
      {overview.error && <p className="alert" role="alert">{overview.error}</p>}
      {overview.loading && <p className="muted" role="status">{common("loading")}</p>}
      {message && <p className={message.ok ? "muted" : "alert"} role={message.ok ? "status" : "alert"}>{message.text}</p>}
      {overview.data && (
        <LicenseInsightView api={api} organizationId={organization.id} scope="partner" overview={overview.data} consentUrl={consentUrl}
          actions={(
            <>
              <button onClick={() => overview.reload()}>{t("refresh")}</button>
              {canRelaunch && (
                <button onClick={relaunch} disabled={busy || running} aria-busy={busy || undefined}>
                  <RotateCw size={16} aria-hidden="true" /> {busy ? t("relaunching") : t("relaunch")}
                </button>
              )}
            </>
          )} />
      )}
    </section>
  );
}
