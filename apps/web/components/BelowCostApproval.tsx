"use client";

import { useTranslations } from "next-intl";
import { useFormat } from "../lib/i18n";

export interface BelowCostDecision {
  allow: boolean;
  justification: string;
}

export const noBelowCost: BelowCostDecision = { allow: false, justification: "" };

/**
 * Shown when a price would not cover the partner's cost (Diagnóstico P0-04). Only a PlatformAdmin can approve it, and
 * the justification is stored with the price and recorded in the audit trail.
 */
export function BelowCostApproval({ priceUsd, costUsd, isPlatformAdmin, value, onChange }: {
  priceUsd: number; costUsd: number; isPlatformAdmin: boolean; value: BelowCostDecision; onChange: (v: BelowCostDecision) => void;
}) {
  const t = useTranslations("belowCost");
  const format = useFormat();
  if (priceUsd >= costUsd) return null;
  return (
    <div className="below-cost" role="group" aria-label={t("label")}>
      <p className="alert small">
        {t("warning", { price: format.usd(priceUsd), cost: format.usd(costUsd) })}
      </p>
      {isPlatformAdmin ? (
        <>
          <label className="check">
            <input type="checkbox" checked={value.allow} onChange={(e) => onChange({ ...value, allow: e.target.checked })} />
            {t("authorize")}
          </label>
          {value.allow && (
            <label>
              {t("justificationLabel")}
              <textarea rows={2} value={value.justification} onChange={(e) => onChange({ ...value, justification: e.target.value })} placeholder={t("justificationPlaceholder")} />
            </label>
          )}
        </>
      ) : (
        <p className="muted small">{t("adminOnly")}</p>
      )}
    </div>
  );
}

/** Whether a save may proceed: prices above cost, or below cost with an approved, justified decision. */
export const belowCostReady = (priceUsd: number, costUsd: number, d: BelowCostDecision) =>
  priceUsd >= costUsd || (d.allow && d.justification.trim().length >= 10);
