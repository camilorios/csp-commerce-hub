"use client";

import { useTranslations } from "next-intl";
import type { PlanActivity, PlanTier } from "../../lib/types";
import { levelBreakdown, planTiers } from "../../lib/planActivities";

/** The plan the partner recommends (PLANS-M365-02): it carries the «★ Recomendado» badge and the primary button. */
export const RECOMMENDED_TIER: PlanTier = "Enterprise";

const levels = ["L1", "L2", "L3"] as const;

interface Props {
  activities: PlanActivity[];
  /** The customer's plan on this line; its card gets «Tu plan actual» and the green border. */
  current: PlanTier | null;
  /** The plan the matrix below is filtered to, if any. */
  selected: PlanTier | null;
  /** The id of the matrix the buttons filter and scroll to. */
  matrixId: string;
  onSeeIncluded: (tier: PlanTier) => void;
}

/**
 * PLANS-M365-02: the Business, Enterprise and VIP cards of the managed-services plans. Every count (activities included
 * and per level) is computed from the matrix, so a new version of the data updates the cards without code changes.
 */
export function PlanTierCards({ activities, current, selected, matrixId, onSeeIncluded }: Props) {
  const t = useTranslations("plan.tiers");

  return (
    <section className="tier-plans" aria-labelledby="tier-plans-title">
      <header className="tier-plans-head">
        <h2 id="tier-plans-title">{t("title")}</h2>
        <p className="muted">{t("lead")}</p>
      </header>
      <ul className="tier-cards" aria-label={t("listLabel")}>
        {planTiers.map((tier) => {
          const counts = levelBreakdown(activities, tier);
          const recommended = tier === RECOMMENDED_TIER;
          const mine = tier === current;
          const titleId = `tier-${tier}-title`;
          return (
            <li key={tier} className={`tier-card${recommended ? " recommended" : ""}${mine ? " current" : ""}`}>
              <article aria-labelledby={titleId}>
                {recommended && (
                  <span className="tier-ribbon">
                    <span aria-hidden="true">★ </span>
                    {t("recommended")}
                  </span>
                )}
                {mine && <span className="tier-current">{t("current")}</span>}
                <h3 id={titleId}>{tier}</h3>
                <p className="tier-description">{t(`description.${tier}`)}</p>
                <p className="tier-total">
                  <strong>{counts.total}</strong>
                  <span>{t("included")}</span>
                </p>
                <ul className="tier-levels" aria-label={t("levelsLabel", { plan: tier })}>
                  {levels.map((level) => {
                    const count = counts[level];
                    return (
                      <li key={level} className={count === 0 ? "off" : undefined}>
                        <span className={`tier-chip ${level}`} aria-hidden="true">{level}</span>
                        <span className="tier-level-name">
                          <span className="sr-only">{level}: </span>
                          {t(`levelName.${level}`)}
                        </span>
                        {count === 0 ? (
                          <span className="tier-level-count">
                            <span aria-hidden="true">—</span>
                            <span className="sr-only">{t("levelNone")}</span>
                          </span>
                        ) : (
                          <span className="tier-level-count">
                            <span aria-hidden="true">{count}</span>
                            <span className="sr-only">{t("levelCount", { count })}</span>
                          </span>
                        )}
                      </li>
                    );
                  })}
                </ul>
                <button
                  type="button"
                  className={`tier-cta${recommended ? " primary" : ""}`}
                  aria-label={t("seeIncludedLabel", { plan: tier })}
                  aria-controls={matrixId}
                  aria-pressed={selected === tier}
                  onClick={() => onSeeIncluded(tier)}
                >
                  {t("seeIncluded")}
                </button>
              </article>
            </li>
          );
        })}
      </ul>
    </section>
  );
}
