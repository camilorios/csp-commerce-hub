"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { isPartnerManager } from "../../../lib/permissions";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

// Title and text of each step are messages `console.steps.<key>`.
const steps = [
  { href: "/portal/admin/sync", key: "sync" },
  { href: "/portal/admin/catalog", key: "catalog" },
  { href: "/portal/admin/organizations", key: "access" },
  { href: "/portal", key: "buy" },
  { href: "/portal/admin/approvals", key: "approve" },
  { href: "/portal/admin/billing", key: "bill" },
] as const;

export default function ConsoleHome() {
  const { api, me } = useSession();
  const queue = useLoader(isPartnerManager(me) ? () => api.partnerQueue() : null, [api]);
  const t = useTranslations("console");

  if (!me.isPartnerStaff) return <p className="alert" role="alert">{t("partnerOnly")}</p>;

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t.rich("lead", { portal: (chunks) => <Link href="/portal">{chunks}</Link> })}</p>
      {isPartnerManager(me) && (
        <div className="grid">
          <Link className="card kpi" href="/portal/admin/approvals"><strong>{queue.data?.length ?? "…"}</strong> {t("awaitingReview")}</Link>
        </div>
      )}
      {queue.error && <p className="alert" role="alert">{queue.error}</p>}
      <h2>{t("guide")}</h2>
      <ol className="steps">
        {steps.map((s) => (
          <li key={s.href}><Link href={s.href}><strong>{t(`steps.${s.key}.title`)}</strong></Link><span className="muted">{t(`steps.${s.key}.text`)}</span></li>
        ))}
      </ol>
    </>
  );
}
