"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { UseCaseIcon } from "../../../components/solutions/UseCaseIcon";
import { useUseCases } from "../../../lib/queries";
import { useSession } from "../../../lib/session";

export default function SolutionsPage() {
  const { organizationId } = useSession();
  // Recommendations come from the API (Diagnóstico 4.4); the partner edits them in the console.
  const useCases = useUseCases();
  const t = useTranslations("solutions");
  const common = useTranslations("common");

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
        </div>
      </div>
      {useCases.loading && <p className="muted" role="status">{t("loading")}</p>}
      {useCases.data?.length === 0 && <div className="empty card"><p className="muted">{t("empty")}</p></div>}
      {/* Each use case has its own URL, so a recommendation can be shared or bookmarked (Diagnóstico 4.3). */}
      <div className="usecase-grid">
        {useCases.data?.map((u) => (
          <Link key={u.id} className="usecase-card" href={`/portal/solutions/${u.slug}`}>
            <span className="usecase-icon" aria-hidden="true"><UseCaseIcon id={u.slug} /></span>
            <strong>{u.title}</strong>
            <span className="muted small">{u.summary}</span>
            <span className="link-text">{t("seeRecommendation")}</span>
          </Link>
        ))}
      </div>
      {useCases.error && <p className="alert" role="alert">{useCases.error}</p>}
    </>
  );
}
