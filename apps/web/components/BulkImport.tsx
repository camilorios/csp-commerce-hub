"use client";

import { useState } from "react";
import { buildItemFromOffer, importableOffers, kindFor, listPrice, offerIdentity, offerKey, offerLabel, suggestSku } from "../lib/catalogAdmin";
import { formatUsd } from "../lib/format";
import { useSession } from "../lib/session";
import type { CatalogItemAdmin, Category, PartnerCenterProduct, ProductOffer } from "../lib/types";
import { errorMessage } from "../lib/useLoader";

interface Row {
  product: PartnerCenterProduct;
  offers: ProductOffer[] | null;
  offer: string;
  name: string;
  categoryId: string;
  cost: string;
  margin: string;
  state: "loading" | "ready" | "none" | "creating" | "created" | "error";
  error?: string;
}

/**
 * Bulk import of synced Partner Center products as draft catalog items. Partner Center does not return the
 * partner's cost, so it is typed per row; items are created unpublished for review in the editor.
 */
export function BulkImport({ categories, items, onCreated }: { categories: Category[]; items: CatalogItemAdmin[]; onCreated: (count: number) => void }) {
  const { api } = useSession();
  const [search, setSearch] = useState("");
  const [products, setProducts] = useState<PartnerCenterProduct[] | null>(null);
  const [rows, setRows] = useState<Row[]>([]);
  const [defaults, setDefaults] = useState({ categoryId: "", margin: "15" });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const patch = (productId: string, change: Partial<Row>) =>
    setRows((rs) => rs.map((r) => (r.product.productId === productId ? { ...r, ...change } : r)));

  async function find() {
    setError(null);
    try {
      setProducts((await api.partnerCenterProducts(search.trim(), 100)).items);
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  async function toggle(p: PartnerCenterProduct) {
    if (rows.some((r) => r.product.productId === p.productId)) {
      setRows((rs) => rs.filter((r) => r.product.productId !== p.productId));
      return;
    }
    setRows((rs) => [...rs, { product: p, offers: null, offer: "", name: p.title ?? p.productId, categoryId: defaults.categoryId, cost: "", margin: defaults.margin, state: "loading" }]);
    try {
      const existing = new Set(items.map((i) => offerIdentity(i.partnerCenterProductId, i.partnerCenterSkuId, i.termDuration, i.billingCycle)));
      const offers = importableOffers(p.productId, await api.productOffers(p.productId), existing);
      const first = offers[0];
      patch(p.productId, first
        ? { offers, offer: offerKey(first), name: first.skuTitle ?? p.title ?? p.productId, state: "ready" }
        : { offers, state: "none" });
    } catch (e) {
      patch(p.productId, { state: "error", error: errorMessage(e) });
    }
  }

  function applyDefaults() {
    setRows((rs) => rs.map((r) => (r.state === "ready" ? { ...r, categoryId: defaults.categoryId || r.categoryId, margin: defaults.margin } : r)));
  }

  const valid = (r: Row) => r.state === "ready" && r.categoryId && r.name.trim().length >= 2 && r.cost !== "" && Number(r.cost) >= 0;
  const ready = rows.filter(valid);

  async function createAll() {
    setBusy(true);
    let created = 0;
    for (const r of ready) {
      const offer = r.offers!.find((o) => offerKey(o) === r.offer)!;
      patch(r.product.productId, { state: "creating" });
      try {
        await api.createItem(buildItemFromOffer(r.product.productId, r.product.productType, offer,
          { categoryId: r.categoryId, name: r.name, sku: suggestSku(r.product.productId, offer), costUsd: r.cost, marginPercent: r.margin, publish: false }));
        patch(r.product.productId, { state: "created" });
        created++;
      } catch (e) {
        patch(r.product.productId, { state: "error", error: errorMessage(e) });
      }
    }
    setBusy(false);
    if (created > 0) onCreated(created);
  }

  const selected = new Set(rows.map((r) => r.product.productId));

  return (
    <div className="stack">
      <p className="muted small">
        1. Busca y marca productos sincronizados. 2. Elige la oferta y escribe tu costo (Partner Center no lo envía). 3. Crea todos como borradores y luego edítalos y publícalos.
      </p>
      <form className="actions" role="search" onSubmit={(e) => { e.preventDefault(); void find(); }}>
        <label>Buscar productos sincronizados<input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Microsoft 365, Defender, Teams… (vacío = todos)" /></label>
        <button type="submit">Buscar</button>
      </form>
      {error && <p className="alert" role="alert">{error}</p>}
      {products?.length === 0 && <p className="muted">Sin resultados. Sincroniza los productos en Partner Center.</p>}
      {products && products.length > 0 && (
        <div className="pick-list" role="group" aria-label="Productos">
          {products.map((p) => (
            <label key={`${p.productId}-${p.targetView}`} className="check">
              <input type="checkbox" checked={selected.has(p.productId)} onChange={() => toggle(p)} />
              {p.title ?? p.productId} <span className="muted small">{kindFor(p.productType) === "Microsoft365License" ? "" : p.productType}</span>
            </label>
          ))}
        </div>
      )}

      {rows.length > 0 && (
        <>
          <div className="actions">
            <label>
              Categoría para todos
              <select value={defaults.categoryId} onChange={(e) => setDefaults({ ...defaults, categoryId: e.target.value })}>
                <option value="">—</option>
                {categories.map((c) => <option key={c.id} value={c.id}>{c.group === "AddOn" ? `Add-on · ${c.name}` : c.name}</option>)}
              </select>
            </label>
            <label>Margen para todos (%)<input type="number" min="0" max="300" step="0.5" value={defaults.margin} onChange={(e) => setDefaults({ ...defaults, margin: e.target.value })} style={{ width: "7rem" }} /></label>
            <button type="button" onClick={applyDefaults}>Aplicar a todas las filas</button>
          </div>
          <div className="table-wrap">
            <table>
              <thead>
                <tr><th scope="col">Producto / oferta</th><th scope="col">Nombre visible</th><th scope="col">Categoría</th><th scope="col" className="num">Costo USD</th><th scope="col" className="num">Margen %</th><th scope="col" className="num">Precio</th><th scope="col">Estado</th></tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.product.productId}>
                    <td>
                      <strong>{r.product.title}</strong>
                      {r.offers && r.offers.length > 0 && (
                        <select aria-label="Oferta" value={r.offer} disabled={r.state !== "ready"} onChange={(e) => {
                          const o = r.offers!.find((x) => offerKey(x) === e.target.value);
                          patch(r.product.productId, { offer: e.target.value, name: o?.skuTitle ?? r.name });
                        }}>
                          {r.offers.map((o) => <option key={offerKey(o)} value={offerKey(o)}>{offerLabel(o)}</option>)}
                        </select>
                      )}
                    </td>
                    <td><input aria-label="Nombre visible" value={r.name} disabled={r.state !== "ready"} onChange={(e) => patch(r.product.productId, { name: e.target.value })} /></td>
                    <td>
                      <select aria-label="Categoría" value={r.categoryId} disabled={r.state !== "ready"} onChange={(e) => patch(r.product.productId, { categoryId: e.target.value })}>
                        <option value="">Selecciona…</option>
                        {categories.map((c) => <option key={c.id} value={c.id}>{c.group === "AddOn" ? `Add-on · ${c.name}` : c.name}</option>)}
                      </select>
                    </td>
                    <td className="num"><input aria-label="Costo USD" type="number" min="0" step="0.01" value={r.cost} disabled={r.state !== "ready"} onChange={(e) => patch(r.product.productId, { cost: e.target.value })} style={{ width: "6rem" }} /></td>
                    <td className="num"><input aria-label="Margen" type="number" min="0" max="300" step="0.5" value={r.margin} disabled={r.state !== "ready"} onChange={(e) => patch(r.product.productId, { margin: e.target.value })} style={{ width: "5rem" }} /></td>
                    <td className="num">{r.cost !== "" ? formatUsd(listPrice(Number(r.cost), Number(r.margin) || 0, null)) : "—"}</td>
                    <td>
                      {r.state === "loading" && <span className="muted small">Consultando ofertas…</span>}
                      {r.state === "none" && <span className="muted small">Sin ofertas nuevas</span>}
                      {r.state === "ready" && (valid(r) ? <span className="badge">Listo</span> : <span className="muted small">Falta costo o categoría</span>)}
                      {r.state === "creating" && <span className="muted small">Creando…</span>}
                      {r.state === "created" && <span className="badge ok">Creado</span>}
                      {r.state === "error" && <span className="badge bad" title={r.error}>Error</span>}
                      {r.state !== "creating" && r.state !== "created" && <button type="button" className="link" onClick={() => toggle(r.product)}> Quitar</button>}
                      {r.error && <div className="alert small">{r.error}</div>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="actions">
            <button className="primary" disabled={busy || ready.length === 0} onClick={createAll}>
              {busy ? "Creando…" : `Crear ${ready.length} borrador${ready.length === 1 ? "" : "es"}`}
            </button>
            <button type="button" disabled={busy} onClick={() => setRows((rs) => rs.filter((r) => r.state !== "created"))}>Limpiar creados</button>
          </div>
        </>
      )}
    </div>
  );
}
