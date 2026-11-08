import { useTranslations } from "next-intl";

/** Route-level skeleton while a portal page loads (Diagnóstico 4.1). */
export default function Loading() {
  const t = useTranslations("common");
  return (
    <div role="status" aria-label={t("loadingShort")}>
      <div className="skeleton skeleton-title" />
      <div className="skeleton-grid">{[0, 1, 2, 3].map((i) => <div key={i} className="skeleton skeleton-card" />)}</div>
    </div>
  );
}
