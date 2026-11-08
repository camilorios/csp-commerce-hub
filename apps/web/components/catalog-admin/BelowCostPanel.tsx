"use client";

import { useTranslations } from "next-intl";
import { useFormat } from "../../lib/i18n";
import { useSession } from "../../lib/session";
import { useLoader } from "../../lib/useLoader";


/** Prices that no longer cover the cost, e.g. after a new price list (Diagnóstico P0-04). */
export function BelowCostPanel({ version }: { version: number }) {
  const { api } = useSession();
  const rows = useLoader(() => api.belowCost(), [api, version]);
  const t = useTranslations("belowCost");
  const format = useFormat();
  if (!rows.data || rows.data.length === 0) return null;
  return (
    <section className="card below-cost-panel" aria-labelledby="below-cost-title">
      <h2 id="below-cost-title">{t("panelTitle", { count: rows.data.length })}</h2>
      <p className="muted small">{t("panelHint")}</p>
      <div className="table-wrap">
        <table>
          <thead><tr><th scope="col">{t("product")}</th><th scope="col">{t("customer")}</th><th scope="col" className="num">{t("cost")}</th><th scope="col" className="num">{t("price")}</th><th scope="col">{t("justification")}</th></tr></thead>
          <tbody>
            {rows.data.map((r) => (
              <tr key={`${r.catalogItemId}-${r.organizationId ?? "lista"}`}>
                <td>{r.itemName}</td>
                <td>{r.organizationName ?? t("listPrice")}</td>
                <td className="num">{format.usd(r.costUsd)}</td>
                <td className="num bad">{format.usd(r.priceUsd)}</td>
                <td>{r.justification ?? <span className="badge bad">{t("unauthorized")}</span>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
