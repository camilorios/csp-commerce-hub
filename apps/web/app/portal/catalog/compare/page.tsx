"use client";

import { ArrowLeft, Check, Minus } from "lucide-react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { Suspense } from "react";
import { formatUsd } from "../../../../lib/format";
import { commitmentText } from "../../../../lib/marketplace";
import { useCatalog } from "../../../../lib/queries";
import { comparisonRows, groupVariants, monthlyEquivalent, MAX_COMPARE } from "../../../../lib/variants";
import Loading from "../../loading";

export default function ComparePage() {
  return <Suspense fallback={<Loading />}><Compare /></Suspense>;
}

/** Side-by-side comparison of up to three plans (Diagnóstico UX-03), e.g. Business Basic vs Standard vs Premium. */
function Compare() {
  const keys = (useSearchParams().get("keys") ?? "").split(",").filter(Boolean).slice(0, MAX_COMPARE);
  const catalog = useCatalog();
  const groups = groupVariants(catalog.data ?? []).filter((g) => keys.includes(g.key));
  const products = keys.map((k) => groups.find((g) => g.key === k)?.primary).filter((p) => p !== undefined);
  const rows = comparisonRows(products);

  return (
    <>
      <Link href={`/portal/catalog?compare=${keys.join(",")}`} className="back-link"><ArrowLeft size={16} aria-hidden="true" /> Marketplace</Link>
      <h1>Comparar planes</h1>
      {catalog.loading && <p className="muted" role="status">Cargando…</p>}
      {!catalog.loading && products.length < 2 && <p className="muted">Elige al menos dos planes con “Comparar” en el marketplace.</p>}
      {products.length >= 2 && (
        <div className="table-wrap compare-table">
          <table>
            <thead>
              <tr>
                <th scope="col"><span className="sr-only">Característica</span></th>
                {products.map((p) => <th key={p.sku} scope="col"><Link href={`/portal/catalog/${encodeURIComponent(p.sku)}`}>{p.name}</Link></th>)}
              </tr>
            </thead>
            <tbody>
              <tr><th scope="row">Precio por usuario al mes</th>{products.map((p) => <td key={p.sku} className="num"><strong>{monthlyEquivalent(p) !== null ? formatUsd(monthlyEquivalent(p)!) : "—"}</strong></td>)}</tr>
              <tr><th scope="row">Compromiso</th>{products.map((p) => <td key={p.sku}>{commitmentText(p.termDuration)}</td>)}</tr>
              <tr><th scope="row">Ideal para</th>{products.map((p) => <td key={p.sku}>{p.bestFor ?? "—"}</td>)}</tr>
              {rows.map((r) => (
                <tr key={r.feature}>
                  <th scope="row">{r.feature}</th>
                  {r.included.map((yes, i) => (
                    <td key={products[i].sku} className="center-text">
                      {yes ? <Check size={18} aria-label="Incluido" className="yes" /> : <Minus size={18} aria-label="No incluido" className="no" />}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
