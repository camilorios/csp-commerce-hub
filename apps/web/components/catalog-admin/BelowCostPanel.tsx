"use client";

import { formatUsd } from "../../lib/format";
import { useSession } from "../../lib/session";
import { useLoader } from "../../lib/useLoader";


/** Prices that no longer cover the cost, e.g. after a new price list (Diagnóstico P0-04). */
export function BelowCostPanel({ version }: { version: number }) {
  const { api } = useSession();
  const rows = useLoader(() => api.belowCost(), [api, version]);
  if (!rows.data || rows.data.length === 0) return null;
  return (
    <section className="card below-cost-panel" aria-labelledby="below-cost-title">
      <h2 id="below-cost-title">Precios en pérdida ({rows.data.length})</h2>
      <p className="muted small">Estos precios quedan por debajo de tu costo. Revísalos o deja una justificación autorizada.</p>
      <div className="table-wrap">
        <table>
          <thead><tr><th scope="col">Producto</th><th scope="col">Cliente</th><th scope="col" className="num">Costo</th><th scope="col" className="num">Precio</th><th scope="col">Justificación</th></tr></thead>
          <tbody>
            {rows.data.map((r) => (
              <tr key={`${r.catalogItemId}-${r.organizationId ?? "lista"}`}>
                <td>{r.itemName}</td>
                <td>{r.organizationName ?? "Precio de lista"}</td>
                <td className="num">{formatUsd(r.costUsd)}</td>
                <td className="num bad">{formatUsd(r.priceUsd)}</td>
                <td>{r.justification ?? <span className="badge bad">Sin autorizar</span>}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}
