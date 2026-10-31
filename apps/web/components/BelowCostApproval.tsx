"use client";

import { formatUsd } from "../lib/format";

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
  if (priceUsd >= costUsd) return null;
  return (
    <div className="below-cost" role="group" aria-label="Precio por debajo del costo">
      <p className="alert small">
        El precio ({formatUsd(priceUsd)}) queda por debajo de tu costo ({formatUsd(costUsd)}): venderías con pérdida.
      </p>
      {isPlatformAdmin ? (
        <>
          <label className="check">
            <input type="checkbox" checked={value.allow} onChange={(e) => onChange({ ...value, allow: e.target.checked })} />
            Autorizo vender por debajo del costo
          </label>
          {value.allow && (
            <label>
              Justificación (queda en la auditoría)
              <textarea rows={2} value={value.justification} onChange={(e) => onChange({ ...value, justification: e.target.value })} placeholder="Ej.: promoción de lanzamiento acordada con el cliente" />
            </label>
          )}
        </>
      ) : (
        <p className="muted small">Solo un PlatformAdmin puede autorizar un precio por debajo del costo.</p>
      )}
    </div>
  );
}

/** Whether a save may proceed: prices above cost, or below cost with an approved, justified decision. */
export const belowCostReady = (priceUsd: number, costUsd: number, d: BelowCostDecision) =>
  priceUsd >= costUsd || (d.allow && d.justification.trim().length >= 10);
