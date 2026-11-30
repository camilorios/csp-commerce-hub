"use client";

import { useTranslations } from "next-intl";
import { LicenseInsightView } from "../../../components/license-insight/LicenseInsightView";
import { usePortalConfig } from "../../../components/Providers";
import { PageHeader } from "../../../components/ui/PageHeader";
import { adminConsentUrl } from "../../../lib/authErrors";
import { canSeeLicenseUsage } from "../../../lib/licenseInsight";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

/**
 * LICENSE-INSIGHT-01 (phase 2): «Uso de licencias» of the customer's own organization, only for its Global Administrator
 * (the API re-checks the `wids` claim and the membership on every request). Read and export only.
 */
export default function LicenseUsagePage() {
  const { api, me, organizationId } = useSession();
  const config = usePortalConfig();
  const t = useTranslations("licenseInsight");
  const common = useTranslations("common");
  const allowed = canSeeLicenseUsage(me, organizationId);
  const overview = useLoader(allowed && organizationId ? () => api.licenseInsight(organizationId, "customer") : null, [api, organizationId, allowed]);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;
  if (!allowed) return <p className="alert" role="alert">{t("onlyGlobalAdmin")}</p>;

  // ACCESS-AUTO-02: back to this page after consenting; the same admin consent link as the sign-in screen.
  const back = typeof window === "undefined" ? undefined : `${window.location.origin}/`;
  const consentUrl = config.entra.clientId ? adminConsentUrl(config.entra.clientId, me.tenantId ?? undefined, back) : null;
  const org = me.organizations.find((o) => o.id === organizationId);

  return (
    <>
      <PageHeader title={t("customerTitle")} context={<p>{t("customerLead", { name: org?.name ?? "" })}</p>} />
      {overview.error && <p className="alert" role="alert">{overview.error}</p>}
      {overview.loading && <p className="muted" role="status">{common("loading")}</p>}
      {overview.data && (
        <LicenseInsightView api={api} organizationId={organizationId} scope="customer" overview={overview.data} consentUrl={consentUrl} />
      )}
    </>
  );
}
