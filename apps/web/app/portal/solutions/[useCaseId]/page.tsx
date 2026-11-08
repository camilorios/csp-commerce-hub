"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { useParams } from "next/navigation";
import { UseCaseDetail } from "../../../../components/solutions/UseCaseDetail";
import { useCatalog, useUseCases } from "../../../../lib/queries";
import { useSession } from "../../../../lib/session";

export default function UseCasePage() {
  const { useCaseId } = useParams<{ useCaseId: string }>();
  const { organizationId } = useSession();
  const items = useCatalog();
  const useCases = useUseCases();
  const useCase = useCases.data?.find((u) => u.slug === useCaseId);
  const t = useTranslations("solutions");
  const common = useTranslations("common");

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;
  if (useCases.loading) return <p className="muted" role="status">{common("loading")}</p>;
  if (useCases.error) return <p className="alert" role="alert">{useCases.error}</p>;
  if (!useCase) {
    return <p className="alert" role="alert">{t("notFound")} <Link href="/portal/solutions">{t("seeAll")}</Link></p>;
  }
  return (
    <>
      <UseCaseDetail useCase={useCase} items={items.data ?? []} loading={items.loading} />
      {items.error && <p className="alert" role="alert">{items.error}</p>}
    </>
  );
}
