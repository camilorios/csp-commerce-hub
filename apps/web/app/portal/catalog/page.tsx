"use client";

import Link from "next/link";
import { useState } from "react";
import { notifyCartChanged } from "../../../components/AppShell";
import { PlanCard } from "../../../components/PlanCard";
import { usePortalConfig } from "../../../components/Providers";
import { ensureDraft } from "../../../lib/api";
import { categoriesWithItems, emptyFilters, filterCatalog, toneFor, type SortKey } from "../../../lib/marketplace";
import { useSession } from "../../../lib/session";
import type { CatalogItem, Category } from "../../../lib/types";
import { errorMessage, useLoader } from "../../../lib/useLoader";

type Toast = { ok: boolean; text: string } | null;

export default function MarketplacePage() {
  const { api, organizationId } = useSession();
  const [search, setSearch] = useState("");
  const [sort, setSort] = useState<SortKey>("price-asc");
  const [toast, setToast] = useState<Toast>(null);
  const categories = useLoader(() => api.categories(), [api]);
  const items = useLoader(organizationId ? () => api.allCatalog(organizationId) : null, [api, organizationId]);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización para ver el marketplace.</p>;

  const cats = categories.data ?? [];
  const groupOf = new Map(cats.map((c) => [c.id, c.group]));
  const all = filterCatalog(items.data ?? [], { ...emptyFilters, search, sort });
  const plans = all.filter((i) => groupOf.get(i.categoryId) !== "AddOn");
  const addOns = all.filter((i) => groupOf.get(i.categoryId) === "AddOn");
  const featured = plans.filter((i) => i.isFeatured);
  const onAdded = (text: string, ok: boolean) => { setToast({ ok, text }); if (ok) notifyCartChanged(); };

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Marketplace</h1>
          <p className="muted">Planes de Microsoft 365, Azure y complementos. Precios en USD para tu organización.</p>
        </div>
        <div className="actions">
          <label className="search">
            <span className="sr-only">Buscar productos</span>
            <input type="search" placeholder="Buscar productos…" value={search} onChange={(e) => setSearch(e.target.value)} />
          </label>
          <select aria-label="Ordenar" value={sort} onChange={(e) => setSort(e.target.value as SortKey)}>
            <option value="price-asc">Precio: menor a mayor</option>
            <option value="price-desc">Precio: mayor a menor</option>
            <option value="name">Nombre</option>
          </select>
        </div>
      </div>
      <div aria-live="polite" className="toast-slot">
        {toast && <p className={toast.ok ? "notice" : "alert"}>{toast.text} {toast.ok && <Link href="/portal/cart">Ver carrito →</Link>}</p>}
      </div>

      {items.error && <p className="alert" role="alert">{items.error}</p>}
      {items.loading && <p className="muted" role="status">Cargando productos…</p>}
      {items.data && items.data.length === 0 && (
        <div className="empty card"><h2>El marketplace está vacío</h2><p className="muted">Tu proveedor aún no ha publicado productos.</p></div>
      )}

      {featured.length > 0 && !search && (
        <section aria-labelledby="popular">
          <h2 id="popular" className="section-title">★ Planes más populares</h2>
          <div className="featured-grid">
            {featured.map((i) => <Product key={i.id} item={i} cats={cats} variant="featured" onAdded={onAdded} />)}
          </div>
        </section>
      )}

      {plans.length > 0 && <Section title="Planes" subtitle={`${plans.length} planes`} items={plans} cats={cats} group="Plan" onAdded={onAdded} />}
      {addOns.length > 0 && (
        <Section title="Add-ons · amplía cualquier plan" subtitle={`${addOns.length} complementos para mejorar capacidades específicas`} items={addOns} cats={cats} group="AddOn" onAdded={onAdded} />
      )}
    </>
  );
}

function Section({ title, subtitle, items, cats, group, onAdded }: {
  title: string; subtitle: string; items: CatalogItem[]; cats: Category[]; group: Category["group"]; onAdded: (text: string, ok: boolean) => void;
}) {
  const [selected, setSelected] = useState<string | null>(null);
  const tabs = categoriesWithItems(cats, items, group);
  const visible = selected ? items.filter((i) => i.categoryId === selected) : items;

  return (
    <section className="market-section" aria-label={title}>
      <h2 className="section-title">{title}</h2>
      <p className="muted small">{subtitle}</p>
      {tabs.length > 1 && (
        <div className="chips" role="group" aria-label={`Filtrar ${title}`}>
          <button className="chip" aria-pressed={selected === null} onClick={() => setSelected(null)}>Todos</button>
          {tabs.map((c) => <button key={c.id} className="chip" aria-pressed={selected === c.id} onClick={() => setSelected(c.id)}>{c.name}</button>)}
        </div>
      )}
      <div className={group === "AddOn" ? "addon-grid" : "plan-grid"}>
        {visible.map((i) => <Product key={i.id} item={i} cats={cats} variant={group === "AddOn" ? "addon" : "plan"} onAdded={onAdded} />)}
      </div>
    </section>
  );
}

function Product({ item, cats, variant, onAdded }: {
  item: CatalogItem; cats: Category[]; variant: "plan" | "featured" | "addon"; onAdded: (text: string, ok: boolean) => void;
}) {
  const { api, organizationId } = useSession();
  const config = usePortalConfig();
  const [qty, setQty] = useState(item.minQuantity);
  const [busy, setBusy] = useState(false);
  const index = cats.findIndex((c) => c.id === item.categoryId);
  const category = cats[index];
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
    <PlanCard
      data={{ ...item, priceUsd: item.price?.unitPriceUsd ?? null }}
      categoryName={category?.name}
      tone={toneFor(category?.slug, index)}
      variant={variant}
    >
      {item.isQuoteOnly ? (
        config.brand.supportEmail
          ? <a className="button primary block" href={`mailto:${config.brand.supportEmail}?subject=${encodeURIComponent(`Cotización: ${item.name}`)}`}>Solicitar cotización →</a>
          : <p className="muted small">Contacta a tu proveedor para cotizar este plan.</p>
      ) : (
      <div className="buy">
        <div className="stepper" role="group" aria-label={`Cantidad de ${item.name}`}>
          <button type="button" aria-label="Menos" onClick={() => setQty(clamp(qty - 1))} disabled={qty <= item.minQuantity}>−</button>
          <input inputMode="numeric" value={qty} aria-label="Cantidad" onChange={(e) => setQty(clamp(Number(e.target.value)))} />
          <button type="button" aria-label="Más" onClick={() => setQty(clamp(qty + 1))} disabled={qty >= item.maxQuantity}>+</button>
        </div>
        <button className={variant === "addon" ? "outline" : "primary"} disabled={busy} onClick={add}>
          {busy ? "Agregando…" : variant === "addon" ? "Agregar al plan →" : "Agregar"}
        </button>
      </div>
      )}
    </PlanCard>
  );
}
