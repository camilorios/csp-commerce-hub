"use client";

import { ListChecks } from "lucide-react";
import Link from "next/link";
import { useTranslations } from "next-intl";
import { useRef, useState } from "react";
import { PlanTierCards } from "../../../components/plan/PlanTierCards";
import { EmptyState } from "../../../components/ui/EmptyState";
import { PageHeader } from "../../../components/ui/PageHeader";
import { serviceLines, type ServiceLine } from "../../../lib/managedServices";
import { MARKETPLACE_PATH } from "../../../lib/navigation";
import { adminCenters, groupByArea, includedCount, levelKey, levelOf, planTiers, tierOf } from "../../../lib/planActivities";
import { useSession } from "../../../lib/session";
import type { PlanTier } from "../../../lib/types";
import { useLoader } from "../../../lib/useLoader";

/**
 * «Qué incluye mi plan» (PLANS-CAT-01): the customer's managed-services plan on each service line and the matrix of
 * support activities with the line (L1, L2, L3) that attends each one in Business, Enterprise and VIP. On Microsoft 365
 * (PLANS-M365-02) the matrix is preceded by the Business, Enterprise and VIP cards, whose «Ver qué incluye» filters the
 * matrix to that plan and scrolls to it; each area shows its admin center when the data declares it.
 */
const MATRIX_ID = "plan-matrix";

export default function PlanPage() {
  const { api, organizationId } = useSession();
  const t = useTranslations("plan");
  const lines = useTranslations("managed.line");
  const common = useTranslations("common");
  const matrix = useLoader(() => api.planActivities(), [api]);
  const plan = useLoader(organizationId ? () => api.customerPlan(organizationId) : null, [api, organizationId]);
  const [line, setLine] = useState<ServiceLine>("Microsoft365");
  const [query, setQuery] = useState("");
  const [filterTier, setFilterTier] = useState<PlanTier | null>(null);
  const matrixHeading = useRef<HTMLHeadingElement>(null);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const myTier = tierOf(plan.data, line);
  const activities = matrix.data?.serviceLines.find((l) => l.serviceLine === line)?.activities ?? [];
  const groups = groupByArea(activities, query, filterTier);
  const centers = adminCenters(matrix.data, line);
  const showTiers = line === "Microsoft365" && activities.length > 0;

  const chooseLine = (l: ServiceLine) => {
    setLine(l);
    setFilterTier(null);
  };

  const seeIncluded = (tier: PlanTier) => {
    setFilterTier(tier);
    setQuery("");
    const heading = matrixHeading.current;
    const reduce = typeof window !== "undefined" && window.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
    heading?.scrollIntoView?.({ behavior: reduce ? "auto" : "smooth", block: "start" });
    heading?.focus({ preventScroll: true });
  };

  return (
    <>
      {/* CSPHUB-UI-14: same header as the rest of the portal; the cards and the 103-activity matrix of #124 stay as they are. */}
      <PageHeader title={t("title")} context={<p>{t("lead")}</p>} />

      <div className="plan-lines" role="group" aria-label={t("serviceLine")}>
        {serviceLines.map((l) => (
          <button key={l} type="button" className={`plan-line-card${l === line ? " selected" : ""}`} aria-pressed={l === line} onClick={() => chooseLine(l)}>
            <span className="plan-line-name">{lines(l)}</span>
            <span className="muted small">
              {plan.loading ? common("loading") : tierOf(plan.data, l) ? t("yourPlan", { plan: tierOf(plan.data, l)! }) : t("noPlan")}
            </span>
          </button>
        ))}
      </div>

      {plan.error && <p className="alert" role="alert">{plan.error}</p>}
      {matrix.error && <p className="alert" role="alert">{matrix.error}</p>}
      {matrix.loading && <p className="muted" role="status">{common("loading")}</p>}

      {!plan.loading && !myTier && (
        <p className="info-note">
          {t("noPlanText", { line: lines(line) })} <Link href={MARKETPLACE_PATH}>{t("seePlans")}</Link>
        </p>
      )}

      {matrix.data && activities.length === 0 && (
        <EmptyState icon={ListChecks} title={t("emptyTitle", { line: lines(line) })}><p className="mt-0">{t("emptyText")}</p></EmptyState>
      )}

      {showTiers && (
        <PlanTierCards activities={activities} current={myTier} selected={filterTier} matrixId={MATRIX_ID} onSeeIncluded={seeIncluded} />
      )}

      {activities.length > 0 && (
        <section id={MATRIX_ID} className="plan-matrix-section" aria-labelledby="plan-matrix-title">
          <h2 id="plan-matrix-title" ref={matrixHeading} tabIndex={-1} className="plan-matrix-title">{t("matrixTitle")}</h2>
          <div className="filters">
            <label>
              {t("search")}
              <input type="search" value={query} onChange={(e) => setQuery(e.target.value)} />
            </label>
            <label>
              {t("filterPlan")}
              <select value={filterTier ?? ""} onChange={(e) => setFilterTier((e.target.value || null) as PlanTier | null)}>
                <option value="">{t("allPlans")}</option>
                {planTiers.map((tier) => (
                  <option key={tier} value={tier}>
                    {tier === myTier ? t("yourColumn", { plan: t("filterOption", { plan: tier }) }) : t("filterOption", { plan: tier })}
                  </option>
                ))}
              </select>
            </label>
          </div>
          <p className="muted small" role="status">
            {filterTier ? t("filtered", { count: includedCount(activities, filterTier), plan: filterTier }) : ""}
          </p>
          <p className="muted small">
            {planTiers.map((tier) => t("includedCount", { plan: tier, count: includedCount(activities, tier), total: activities.length })).join(" · ")}
          </p>
          <p className="muted small">{t("legend")}</p>
          {groups.length === 0 && <p className="muted">{t("noMatches")}</p>}
          {groups.map((g) => (
            <section key={g.area} className="plan-area" aria-label={g.area}>
              <h3 className="section-title">{g.area}</h3>
              {centers.get(g.area) && <p className="muted small plan-area-center">{t("adminCenter", { center: centers.get(g.area)! })}</p>}
              <div className="table-wrap">
                <table className="plan-matrix">
                  <thead>
                    <tr>
                      <th scope="col">{t("activity")}</th>
                      <th scope="col">{t("type")}</th>
                      {planTiers.map((tier) => (
                        <th key={tier} scope="col" className={[tier === myTier && "mine", tier === filterTier && "focus"].filter(Boolean).join(" ") || undefined}>
                          {tier === myTier ? t("yourColumn", { plan: tier }) : tier}
                        </th>
                      ))}
                    </tr>
                  </thead>
                  <tbody>
                    {g.activities.map((a) => (
                      <tr key={a.id}>
                        <th scope="row">{a.name}</th>
                        <td>{t(`activityType.${a.type}`)}</td>
                        {planTiers.map((tier) => <LevelCell key={tier} level={levelOf(a, tier)} mine={tier === myTier} />)}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          ))}
          {matrix.data && <p className="muted small">{t("version", { version: matrix.data.version })}</p>}
        </section>
      )}
    </>
  );
}

function LevelCell({ level, mine }: { level: number; mine: boolean }) {
  const t = useTranslations("plan.level");
  const key = levelKey(level);
  return <td className={`plan-level ${key}${mine ? " mine" : ""}`}>{t(key)}</td>;
}

