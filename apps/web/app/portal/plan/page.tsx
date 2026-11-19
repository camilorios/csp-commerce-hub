"use client";

import { ListChecks } from "lucide-react";
import Link from "next/link";
import { useTranslations } from "next-intl";
import { useState } from "react";
import { EmptyState } from "../../../components/ui/EmptyState";
import { serviceLines, type ServiceLine } from "../../../lib/managedServices";
import { MARKETPLACE_PATH } from "../../../lib/navigation";
import { groupByArea, includedCount, levelKey, levelOf, planTiers, tierOf } from "../../../lib/planActivities";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

/**
 * «Qué incluye mi plan» (PLANS-CAT-01): the customer's managed-services plan on each service line and the matrix of
 * support activities with the line (L1, L2, L3) that attends each one in Business, Enterprise and VIP.
 */
export default function PlanPage() {
  const { api, organizationId } = useSession();
  const t = useTranslations("plan");
  const lines = useTranslations("managed.line");
  const common = useTranslations("common");
  const matrix = useLoader(() => api.planActivities(), [api]);
  const plan = useLoader(organizationId ? () => api.customerPlan(organizationId) : null, [api, organizationId]);
  const [line, setLine] = useState<ServiceLine>("Microsoft365");
  const [query, setQuery] = useState("");
  const [onlyMine, setOnlyMine] = useState(false);

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const myTier = tierOf(plan.data, line);
  const activities = matrix.data?.serviceLines.find((l) => l.serviceLine === line)?.activities ?? [];
  const groups = groupByArea(activities, query, onlyMine ? myTier : null);

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
        </div>
      </div>

      <div className="plan-lines" role="group" aria-label={t("serviceLine")}>
        {serviceLines.map((l) => (
          <button key={l} type="button" className={`plan-line-card${l === line ? " selected" : ""}`} aria-pressed={l === line} onClick={() => setLine(l)}>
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

      {activities.length > 0 && (
        <>
          <div className="filters">
            <label>
              {t("search")}
              <input type="search" value={query} onChange={(e) => setQuery(e.target.value)} />
            </label>
            {myTier && (
              <label className="inline">
                <input type="checkbox" checked={onlyMine} onChange={(e) => setOnlyMine(e.target.checked)} />
                {t("onlyMine", { plan: myTier })}
              </label>
            )}
          </div>
          <p className="muted small">
            {planTiers.map((tier) => t("includedCount", { plan: tier, count: includedCount(activities, tier), total: activities.length })).join(" · ")}
          </p>
          <p className="muted small">{t("legend")}</p>
          {groups.length === 0 && <p className="muted">{t("noMatches")}</p>}
          {groups.map((g) => (
            <section key={g.area} className="plan-area" aria-label={g.area}>
              <h2 className="section-title">{g.area}</h2>
              <div className="table-wrap">
                <table className="plan-matrix">
                  <thead>
                    <tr>
                      <th scope="col">{t("activity")}</th>
                      <th scope="col">{t("type")}</th>
                      {planTiers.map((tier) => (
                        <th key={tier} scope="col" className={tier === myTier ? "mine" : undefined}>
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
        </>
      )}
    </>
  );
}

function LevelCell({ level, mine }: { level: number; mine: boolean }) {
  const t = useTranslations("plan.level");
  const key = levelKey(level);
  return <td className={`plan-level ${key}${mine ? " mine" : ""}`}>{t(key)}</td>;
}

