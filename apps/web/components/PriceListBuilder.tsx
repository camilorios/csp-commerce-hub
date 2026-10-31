"use client";

import { useMemo, useState } from "react";
import { buildItemFromOffer, matchOffer, recommendedCategories, suggestSku } from "../lib/catalogAdmin";
import { formatDate, formatUsd, termLabel } from "../lib/format";
import { useSession } from "../lib/session";
import type { Category, PriceListOffer, ProductOffer } from "../lib/types";
import { errorMessage, useLoader } from "../lib/useLoader";

type Pricing = "erp" | "margin";
const rowKey = (o: PriceListOffer) => [o.productId, o.skuId, o.termDuration, o.billingCycle, o.segment].join("|");
type RowState = { state: "creating" | "created" | "error"; error?: string };

/**
 * Builds the catalog from the Partner Center NCE price list: upload the file once, pick the best-selling licenses
 * (preselected) and create them with the real partner cost and either Microsoft's ERP price or cost + margin.
 */
export function PriceListBuilder({ categories, onChanged, onCategoriesChanged }: {
  categories: Category[]; onChanged: (text: string) => void; onCategoriesChanged?: () => void;
}) {
  const { api } = useSession();
  const summary = useLoader(() => api.priceListSummary(), [api]);
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const offers = useLoader(summary.data ? () => api.priceListOffers(query) : null, [api, summary.data, query]);
  const [selected, setSelected] = useState<Set<string> | null>(null);
  const [pricing, setPricing] = useState<Pricing>("erp");
  const [margin, setMargin] = useState("15");
  const [fallbackCategory, setFallbackCategory] = useState("");
  const [status, setStatus] = useState<Record<string, RowState>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const bySlug = useMemo(() => new Map(categories.map((c) => [c.slug, c])), [categories]);
  const rows = offers.data ?? [];
  // Default selection: recommended annual-commitment, monthly-billed offers that are not in the catalog yet.
  const chosen = selected ?? new Set(rows.filter((o) => o.isRecommended && !o.catalogItemId && o.termDuration === "P1Y" && o.billingCycle === "monthly").map(rowKey));
  const categoryFor = (o: PriceListOffer) => (o.suggestedCategorySlug ? bySlug.get(o.suggestedCategorySlug) : undefined) ?? categories.find((c) => c.id === fallbackCategory);
  const priceFor = (o: PriceListOffer) =>
    pricing === "erp" && o.erpPriceUsd !== null ? o.erpPriceUsd : Math.round(o.costUsd * (1 + (Number(margin) || 0) / 100) * 100) / 100;

  function toggle(o: PriceListOffer) {
    const next = new Set(chosen);
    if (next.has(rowKey(o))) next.delete(rowKey(o));
    else next.add(rowKey(o));
    setSelected(next);
  }

  async function upload(file: File) {
    setBusy(true);
    setError(null);
    try {
      const s = await api.uploadPriceList(file);
      onChanged(`Lista de precios cargada: ${s.rows.toLocaleString("es")} precios de ${s.products.toLocaleString("es")} productos (${s.market}, ${s.currency}).`);
      summary.reload();
      setSelected(null);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function applyCosts() {
    setBusy(true);
    setError(null);
    try {
      const r = await api.applyPriceListCosts();
      onChanged(`Costos actualizados: ${r.updated} cambiaron, ${r.unchanged} sin cambios, ${r.notInPriceList} no están en la lista.` +
        (r.belowCost > 0 ? ` Atención: ${r.belowCost} precio${r.belowCost === 1 ? "" : "s"} quedan por debajo del costo (ver "Precios en pérdida").` : ""));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function create() {
    setBusy(true);
    setError(null);
    const offersByProduct = new Map<string, ProductOffer[]>();
    const selectedRows = rows.filter((r) => chosen.has(rowKey(r)) && !r.catalogItemId);
    // Suggested categories that do not exist yet (e.g. a fresh database) are created from the recommended set.
    const known = new Map(bySlug);
    for (const slug of new Set(selectedRows.map((r) => r.suggestedCategorySlug).filter((s): s is string => !!s && !known.has(s)))) {
      const template = recommendedCategories.find((c) => c.slug === slug);
      if (!template) continue;
      try {
        known.set(slug, await api.createCategory(template.name, template.slug, recommendedCategories.indexOf(template), template.group));
      } catch (e) {
        setError(`No se pudo crear la categoría ${template.name}: ${errorMessage(e)}`);
      }
    }
    const resolveCategory = (o: PriceListOffer) =>
      (o.suggestedCategorySlug ? known.get(o.suggestedCategorySlug) : undefined) ?? categories.find((c) => c.id === fallbackCategory);
    let created = 0;
    for (const o of selectedRows) {
      const key = rowKey(o);
      const category = resolveCategory(o);
      setStatus((s) => ({ ...s, [key]: { state: "creating" } }));
      try {
        if (!category) throw new Error("Sin categoría: elige una “Categoría si no hay sugerida”.");
        if (!offersByProduct.has(o.productId)) offersByProduct.set(o.productId, await api.productOffers(o.productId));
        const offer = matchOffer(offersByProduct.get(o.productId)!, o.skuId, o.termDuration, o.billingCycle);
        if (!offer) throw new Error("La oferta no está disponible para comprar en tu mercado de Partner Center.");
        const item = buildItemFromOffer(o.productId, null, offer, {
          categoryId: category.id, name: o.skuTitle, sku: suggestSku(o.productId, offer), costUsd: String(o.costUsd), marginPercent: margin, publish: false,
        });
        await api.createItem({ ...item, fixedListPriceUsd: pricing === "erp" && o.erpPriceUsd !== null ? o.erpPriceUsd : null });
        setStatus((s) => ({ ...s, [key]: { state: "created" } }));
        created++;
      } catch (e) {
        setStatus((s) => ({ ...s, [key]: { state: "error", error: errorMessage(e) } }));
      }
    }
    setBusy(false);
    if (created > 0) {
      onCategoriesChanged?.();
      onChanged(`${created} producto${created === 1 ? "" : "s"} creado${created === 1 ? "" : "s"} como borrador con su costo real. Revísalos y publícalos.`);
      offers.reload();
      setSelected(null);
    }
  }

  const pending = rows.filter((r) => chosen.has(rowKey(r)) && !r.catalogItemId).length;

  return (
    <div className="stack">
      <div className="pricelist-status">
        {summary.data ? (
          <p>
            <span className="badge ok">Lista cargada</span>{" "}
            {summary.data.rows.toLocaleString("es")} precios · {summary.data.products.toLocaleString("es")} productos · mercado {summary.data.market} · {summary.data.currency} · {formatDate(summary.data.importedAt)}
          </p>
        ) : summary.loading ? <p className="muted">Consultando…</p> : <p><span className="badge warn">Sin lista de precios</span></p>}
        <ol className="muted small">
          <li>En Partner Center abre <strong>Pricing → Price lists → NCE</strong>, marca <strong>License-based services</strong> y pulsa <strong>Download</strong>.</li>
          <li>Sube aquí el archivo descargado (.zip o .csv). Reemplaza la lista anterior de ese mercado.</li>
        </ol>
        <div className="actions">
          <label className="button">
            {busy ? "Procesando…" : summary.data ? "Subir lista nueva" : "Subir lista de precios"}
            <input type="file" accept=".csv,.zip" className="sr-only" disabled={busy} onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f); e.target.value = ""; }} />
          </label>
          {summary.data && <button disabled={busy} onClick={applyCosts}>Actualizar costos del catálogo</button>}
        </div>
        <p className="muted small">La API de precios de Microsoft solo acepta usuarios Admin/Sales Agent, por eso la lista se carga como archivo.</p>
      </div>

      {error && <p className="alert" role="alert">{error}</p>}

      {summary.data && (
        <>
          <div className="page-head">
            <div>
              <h3>{query ? `Resultados para “${query}”` : "Licencias más vendidas"}</h3>
              <p className="muted small">{query ? "Marca las que quieras agregar." : "Preseleccionadas: compromiso anual con pago mensual. Agrega otros plazos o busca más licencias."}</p>
            </div>
            <form className="actions" role="search" onSubmit={(e) => { e.preventDefault(); setQuery(search.trim()); setSelected(null); }}>
              <input type="search" aria-label="Buscar en la lista de precios" placeholder="Buscar en la lista completa…" value={search} onChange={(e) => setSearch(e.target.value)} />
              <button type="submit">Buscar</button>
              {query && <button type="button" className="link" onClick={() => { setQuery(""); setSearch(""); setSelected(null); }}>Ver recomendadas</button>}
            </form>
          </div>

          <div className="actions">
            <div className="segmented" role="radiogroup" aria-label="Precio al cliente">
              <button type="button" aria-pressed={pricing === "erp"} onClick={() => setPricing("erp")}>Precio sugerido de Microsoft (ERP)</button>
              <button type="button" aria-pressed={pricing === "margin"} onClick={() => setPricing("margin")}>Costo + margen</button>
            </div>
            {pricing === "margin" && <label>Margen %<input type="number" min="0" max="300" step="0.5" value={margin} onChange={(e) => setMargin(e.target.value)} style={{ width: "6rem" }} /></label>}
            <label>
              Categoría si no hay sugerida
              <select value={fallbackCategory} onChange={(e) => setFallbackCategory(e.target.value)}>
                <option value="">—</option>
                {categories.map((c) => <option key={c.id} value={c.id}>{c.group === "AddOn" ? `Add-on · ${c.name}` : c.name}</option>)}
              </select>
            </label>
          </div>

          {offers.loading && <p className="muted" role="status">Cargando…</p>}
          {offers.error && <p className="alert">{offers.error}</p>}
          {offers.data?.length === 0 && <p className="muted">{query ? "Sin resultados en la lista." : "Ninguna licencia recomendada aparece en la lista cargada."}</p>}
          {rows.length > 0 && (
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th scope="col"><span className="sr-only">Seleccionar</span></th><th scope="col">Licencia</th><th scope="col">Plazo</th><th scope="col">Categoría</th>
                    <th scope="col" className="num">Tu costo</th><th scope="col" className="num">ERP Microsoft</th><th scope="col" className="num">Precio cliente</th><th scope="col" className="num">Margen</th><th scope="col">Estado</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((o) => {
                    const key = rowKey(o);
                    const price = priceFor(o);
                    const st = status[key];
                    return (
                      <tr key={key} className={o.catalogItemId ? "muted" : ""}>
                        <td><input type="checkbox" aria-label={`Seleccionar ${o.skuTitle}`} disabled={!!o.catalogItemId || busy} checked={!o.catalogItemId && chosen.has(key)} onChange={() => toggle(o)} /></td>
                        <td><strong>{o.skuTitle}</strong>{o.segment && o.segment !== "Commercial" && <span className="muted small"> · {o.segment}</span>}</td>
                        <td>{termLabel(o.termDuration, o.billingCycle)}</td>
                        <td>{categoryFor(o)?.name ?? <span className="muted small">—</span>}{o.isAddOn && <span className="tag">Add-on</span>}</td>
                        <td className="num">{formatUsd(o.costUsd)}</td>
                        <td className="num">{o.erpPriceUsd !== null ? formatUsd(o.erpPriceUsd) : "—"}</td>
                        <td className="num"><strong>{formatUsd(price)}</strong></td>
                        <td className="num">{o.costUsd > 0 ? `${Math.round(((price - o.costUsd) / o.costUsd) * 1000) / 10} %` : "—"}</td>
                        <td>
                          {o.catalogItemId ? <span className="badge ok">En catálogo</span>
                            : st?.state === "creating" ? <span className="muted small">Creando…</span>
                            : st?.state === "created" ? <span className="badge ok">Creado</span>
                            : st?.state === "error" ? <span className="badge bad" title={st.error}>Error</span> : null}
                          {st?.error && <div className="alert small">{st.error}</div>}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
          <div className="actions">
            <button className="primary" disabled={busy || pending === 0} onClick={create}>
              {busy ? "Creando…" : `Agregar ${pending} al catálogo como borrador${pending === 1 ? "" : "es"}`}
            </button>
          </div>
        </>
      )}
    </div>
  );
}
