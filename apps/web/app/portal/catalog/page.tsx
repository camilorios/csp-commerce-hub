"use client";

import Link from "next/link";
import { useState } from "react";
import { notifyCartChanged } from "../../../components/AppShell";
import { ensureDraft } from "../../../lib/api";
import { formatUsd } from "../../../lib/format";
import { commitmentText, countBy, emptyFilters, filterCatalog, kindInfo, priceUnit, type MarketFilters } from "../../../lib/marketplace";
import { useSession } from "../../../lib/session";
import type { CatalogItem, CatalogItemKind } from "../../../lib/types";
import { errorMessage, useLoader } from "../../../lib/useLoader";

export default function MarketplacePage() {
  const { api, organizationId } = useSession();
  const [filters, setFilters] = useState<MarketFilters>(emptyFilters);
  const [toast, setToast] = useState<{ ok: boolean; text: string } | null>(null);
  const categories = useLoader(() => api.categories(), [api]);
  const items = useLoader(organizationId ? () => api.allCatalog(organizationId) : null, [api, organizationId]);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización para ver el marketplace.</p>;

  const all = items.data ?? [];
  const visible = filterCatalog(all, filters);
  const byCategory = countBy(all, (i) => i.categoryId);
  const byKind = countBy(all, (i) => i.kind);
  const toggle = <T,>(list: T[], value: T) => (list.includes(value) ? list.filter((x) => x !== value) : [...list, value]);

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Marketplace</h1>
          <p className="muted">Licencias de Microsoft 365, Azure y software. Precios en USD para tu organización.</p>
        </div>
        <label className="search">
          <span className="sr-only">Buscar productos</span>
          <input type="search" placeholder="Buscar productos…" value={filters.search} onChange={(e) => setFilters({ ...filters, search: e.target.value })} />
        </label>
      </div>
      <div aria-live="polite">
        {toast && (
          <p className={toast.ok ? "notice" : "alert"}>
            {toast.text} {toast.ok && <Link href="/portal/cart">Ver carrito →</Link>}
          </p>
        )}
      </div>

      <div className="market">
        <aside className="filters" aria-label="Filtros">
          <section>
            <div className="filter-head"><h2>Categorías</h2>{filters.categoryIds.length > 0 && <button className="link" onClick={() => setFilters({ ...filters, categoryIds: [] })}>Limpiar</button>}</div>
            {categories.data?.map((c) => (
              <label key={c.id} className="check">
                <input type="checkbox" checked={filters.categoryIds.includes(c.id)} onChange={() => setFilters({ ...filters, categoryIds: toggle(filters.categoryIds, c.id) })} />
                {c.name} <span className="muted">({byCategory[c.id] ?? 0})</span>
              </label>
            ))}
          </section>
          <section>
            <div className="filter-head"><h2>Tipo</h2>{filters.kinds.length > 0 && <button className="link" onClick={() => setFilters({ ...filters, kinds: [] })}>Limpiar</button>}</div>
            {(Object.keys(kindInfo) as CatalogItemKind[]).filter((k) => byKind[k]).map((k) => (
              <label key={k} className="check">
                <input type="checkbox" checked={filters.kinds.includes(k)} onChange={() => setFilters({ ...filters, kinds: toggle(filters.kinds, k) })} />
                {kindInfo[k].label} <span className="muted">({byKind[k]})</span>
              </label>
            ))}
          </section>
          <section>
            <h2>Ordenar</h2>
            <select value={filters.sort} onChange={(e) => setFilters({ ...filters, sort: e.target.value as MarketFilters["sort"] })}>
              <option value="name">Nombre</option>
              <option value="price-asc">Precio: menor a mayor</option>
              <option value="price-desc">Precio: mayor a menor</option>
            </select>
          </section>
        </aside>

        <section aria-label="Productos">
          {items.error && <p className="alert" role="alert">{items.error}</p>}
          {items.loading && <p className="muted" role="status">Cargando productos…</p>}
          {items.data && <p className="muted result-count">{visible.length} de {all.length} productos</p>}
          {items.data && all.length === 0 && (
            <div className="empty card">
              <h2>El marketplace está vacío</h2>
              <p className="muted">Tu proveedor aún no ha publicado productos. Vuelve más tarde.</p>
            </div>
          )}
          <div className="product-grid">
            {visible.map((item) => (
              <ProductCard key={item.id} item={item} categoryName={categories.data?.find((c) => c.id === item.categoryId)?.name}
                onAdded={(text, ok) => { setToast({ ok, text }); if (ok) notifyCartChanged(); }} />
            ))}
          </div>
        </section>
      </div>
    </>
  );
}

function ProductCard({ item, categoryName, onAdded }: { item: CatalogItem; categoryName?: string; onAdded: (text: string, ok: boolean) => void }) {
  const { api, organizationId } = useSession();
  const [qty, setQty] = useState(item.minQuantity);
  const [busy, setBusy] = useState(false);
  const kind = kindInfo[item.kind];
  const clamp = (n: number) => Math.min(item.maxQuantity, Math.max(item.minQuantity, n || item.minQuantity));

  async function add() {
    setBusy(true);
    try {
      const draft = await ensureDraft(api, organizationId!);
      await api.addItem(draft, item.id, qty);
      onAdded(`Agregaste ${qty} × ${item.name} al carrito.`, true);
    } catch (e) {
      onAdded(errorMessage(e), false);
    } finally {
      setBusy(false);
    }
  }

  return (
    <article className="product-card">
      <div className="product-top">
        <span className={`product-icon ${kind.tone}`} aria-hidden="true">{kind.short}</span>
        <div>
          <h3>{item.name}</h3>
          <p className="muted small">{categoryName ?? kind.label} · {commitmentText(item.termDuration)}</p>
        </div>
      </div>
      {item.description && <p className="product-desc">{item.description}</p>}
      <div className="product-bottom">
        <div className="price">
          {item.price ? <><strong>{formatUsd(item.price.unitPriceUsd)}</strong> <span className="muted small">{priceUnit(item)}</span></> : <span className="muted">Precio a consultar</span>}
        </div>
        <div className="buy">
          <div className="stepper" role="group" aria-label={`Cantidad de ${item.name}`}>
            <button type="button" aria-label="Menos" onClick={() => setQty(clamp(qty - 1))} disabled={qty <= item.minQuantity}>−</button>
            <input inputMode="numeric" value={qty} aria-label="Cantidad" onChange={(e) => setQty(clamp(Number(e.target.value)))} />
            <button type="button" aria-label="Más" onClick={() => setQty(clamp(qty + 1))} disabled={qty >= item.maxQuantity}>+</button>
          </div>
          <button className="primary" disabled={busy} onClick={add}>{busy ? "Agregando…" : "Agregar"}</button>
        </div>
      </div>
    </article>
  );
}
