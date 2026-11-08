"use client";

import { PackageSearch } from "lucide-react";
import Link from "next/link";
import { Suspense } from "react";
import { ProductCard } from "../../../components/marketplace/ProductCard";
import { EmptyState } from "../../../components/ui/EmptyState";
import { categoriesWithItems, emptyFilters, filterCatalog, type SortKey } from "../../../lib/marketplace";
import { useCatalog, useCategories } from "../../../lib/queries";
import { useSession } from "../../../lib/session";
import type { Category } from "../../../lib/types";
import { useDebouncedUrlParam, useUrlParam } from "../../../lib/useUrlState";
import { groupVariants, MAX_COMPARE, toggleCompare, type ProductGroup } from "../../../lib/variants";
import Loading from "../loading";


export default function MarketplacePage() {
  // useSearchParams needs a Suspense boundary for static rendering.
  return <Suspense fallback={<Loading />}><Marketplace /></Suspense>;
}

function Marketplace() {
  const { organizationId } = useSession();
  // Search, sort, categories and comparison live in the URL: /portal/catalog?q=e5&cat=enterprise&sort=price-asc (Diagnóstico 4.3).
  const [search, setSearch] = useDebouncedUrlParam("q");
  // Without an explicit choice, a search orders by relevance and browsing by price (UX-09).
  const [sortParam, setSort] = useUrlParam("sort");
  const [compareParam, setCompareParam] = useUrlParam("compare");
  const searching = search.trim() !== "";
  const sort = ((sortParam === "relevance" && !searching) || !sortParam ? (searching ? "relevance" : "price-asc") : sortParam) as SortKey;
  const compare = compareParam ? compareParam.split(",") : [];
  const categories = useCategories();
  const items = useCatalog();

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización para ver el marketplace.</p>;

  const cats = categories.data ?? [];
  const groupOf = new Map(cats.map((c) => [c.id, c.group]));
  const all = filterCatalog(items.data ?? [], { ...emptyFilters, search, sort });
  const groups = groupVariants(all);
  const plans = groups.filter((g) => groupOf.get(g.primary.categoryId) !== "AddOn");
  const addOns = groups.filter((g) => groupOf.get(g.primary.categoryId) === "AddOn");
  // Featured plans appear once: in their own row, not again among the plans (Diagnóstico 5.1-6).
  const showFeatured = !search;
  const featured = showFeatured ? plans.filter((g) => g.primary.isFeatured) : [];
  const regular = plans.filter((g) => !featured.includes(g));
  const toggle = (key: string) => setCompareParam(toggleCompare(compare, key).join(","));
  const compareProps = (g: ProductGroup) => ({ comparing: compare.includes(g.key), onCompare: () => toggle(g.key) });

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
            {searching && <option value="relevance">Relevancia</option>}
            <option value="price-asc">Precio: menor a mayor</option>
            <option value="price-desc">Precio: mayor a menor</option>
            <option value="name">Nombre</option>
          </select>
        </div>
      </div>
      <p className="sr-only" aria-live="polite">{items.data ? `${groups.length} productos` : ""}</p>

      {items.error && <p className="alert" role="alert">{items.error}</p>}
      {items.loading && <div className="skeleton-grid">{[0, 1, 2].map((i) => <div key={i} className="skeleton skeleton-card" />)}</div>}
      {items.data && items.data.length === 0 && (
        <EmptyState icon={PackageSearch} title="El marketplace está vacío">Tu proveedor aún no ha publicado productos.</EmptyState>
      )}
      {items.data && items.data.length > 0 && groups.length === 0 && (
        <EmptyState icon={PackageSearch} title="Sin resultados">No encontramos “{search.trim()}”. Prueba con otra búsqueda, por ejemplo “E3”, “Teams”, “correo” o “Copilot”.</EmptyState>
      )}

      {featured.length > 0 && (
        <section aria-labelledby="popular">
          <h2 id="popular" className="section-title">★ Planes más populares</h2>
          <div className="featured-grid">
            {featured.map((g) => <ProductCard key={g.key} group={g} cats={cats} variant="featured" {...compareProps(g)} />)}
          </div>
        </section>
      )}

      {regular.length > 0 && <Section title="Planes" subtitle={`${regular.length} planes`} groups={regular} cats={cats} group="Plan" param="cat" compareProps={compareProps} />}
      {addOns.length > 0 && (
        <Section title="Add-ons · amplía cualquier plan" subtitle={`${addOns.length} complementos para mejorar capacidades específicas`} groups={addOns} cats={cats} group="AddOn" param="addon" compareProps={compareProps} />
      )}

      {compare.length > 0 && (
        <div className="compare-bar" role="region" aria-label="Comparación">
          <span>{compare.length} de {MAX_COMPARE} planes para comparar</span>
          <Link className="button primary" href={`/portal/catalog/compare?keys=${compare.join(",")}`}>Comparar</Link>
          <button className="link" onClick={() => setCompareParam("")}>Limpiar</button>
        </div>
      )}
    </>
  );
}

function Section({ title, subtitle, groups, cats, group, param, compareProps }: {
  title: string; subtitle: string; groups: ProductGroup[]; cats: Category[]; group: Category["group"]; param: string;
  compareProps: (g: ProductGroup) => { comparing: boolean; onCompare: () => void };
}) {
  const [slug, setSlug] = useUrlParam(param);
  const tabs = categoriesWithItems(cats, groups.map((g) => g.primary), group);
  const selected = tabs.find((c) => c.slug === slug)?.id ?? null;
  const setSelected = (id: string | null) => setSlug(tabs.find((c) => c.id === id)?.slug ?? "");
  const visible = selected ? groups.filter((g) => g.primary.categoryId === selected) : groups;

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
        {visible.map((g) => <ProductCard key={g.key} group={g} cats={cats} variant={group === "AddOn" ? "addon" : "plan"} {...compareProps(g)} />)}
      </div>
    </section>
  );
}
