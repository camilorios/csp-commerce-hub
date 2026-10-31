"use client";

import { useMemo, useState } from "react";
import { BulkImport } from "../../../../components/BulkImport";
import { PriceListBuilder } from "../../../../components/PriceListBuilder";
import { effectiveMargin, managedServicesTemplate, withPublication } from "../../../../lib/catalogAdmin";
import { formatUsd, termLabel } from "../../../../lib/format";
import { toneFor } from "../../../../lib/marketplace";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { CatalogItemAdmin } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";
import { CategoryChips, CategorySetup, ManagedServicesSetup, CategoryForm } from "../../../../components/catalog-admin/Categories";
import { ItemEditor } from "../../../../components/catalog-admin/ItemEditor";
import { NewItemWizard } from "../../../../components/catalog-admin/NewItemWizard";
import { BelowCostPanel } from "../../../../components/catalog-admin/BelowCostPanel";

type Message = { ok: boolean; text: string } | null;
type StatusFilter = "all" | "published" | "draft";

export default function CatalogAdminPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const categories = useLoader(manager ? () => api.categories() : null, [api]);
  const items = useLoader(manager ? () => api.adminItems() : null, [api]);
  const [message, setMessage] = useState<Message>(null);
  const [categoryId, setCategoryId] = useState<string | null>(null);
  const [status, setStatus] = useState<StatusFilter>("all");
  const [search, setSearch] = useState("");
  const [editing, setEditing] = useState<CatalogItemAdmin | null>(null);

  const cats = useMemo(() => categories.data ?? [], [categories.data]);
  const catIndex = useMemo(() => new Map(cats.map((c, i) => [c.id, { cat: c, index: i }])), [cats]);

  if (!manager) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

  const all = items.data ?? [];
  const term = search.trim().toLowerCase();
  const visible = all.filter((i) =>
    (!categoryId || i.categoryId === categoryId) &&
    (status === "all" || (status === "published") === i.isPublished) &&
    (!term || i.name.toLowerCase().includes(term) || i.sku.toLowerCase().includes(term)));
  const count = (pred: (i: CatalogItemAdmin) => boolean) => all.filter(pred).length;

  async function togglePublish(item: CatalogItemAdmin) {
    setMessage(null);
    try {
      await api.updateItem(item.id, withPublication(item, !item.isPublished));
      setMessage({ ok: true, text: item.isPublished ? `"${item.name}" ya no se muestra a los clientes.` : `"${item.name}" publicado en el marketplace.` });
      items.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Catálogo y precios</h1>
          <p className="muted">Lo que publiques aquí es lo que cada cliente ve en su marketplace. Los clientes nunca ven tu costo ni tu margen.</p>
        </div>
        <label className="search">
          <span className="sr-only">Buscar en el catálogo</span>
          <input type="search" placeholder="Buscar producto o SKU…" value={search} onChange={(e) => setSearch(e.target.value)} />
        </label>
      </div>

      <ol className="howto">
        <li><strong>Sube</strong> la lista de precios de Partner Center y elige las licencias más vendidas (abajo).</li>
        <li><strong>Edita</strong> nombre, características, costo y margen o precio fijo.</li>
        <li><strong>Publica</strong> para todos los clientes o solo para algunos, con precios especiales por cliente.</li>
      </ol>

      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      <BelowCostPanel version={all.length} />
      {categories.data && cats.length === 0 && <CategorySetup onDone={categories.reload} />}
      {categories.data && !cats.some((c) => c.slug === managedServicesTemplate.category.slug) && (
        <ManagedServicesSetup categories={cats} onDone={(n) => { categories.reload(); items.reload(); setStatus("draft"); setMessage({ ok: true, text: `Categoría "Servicios administrados" y ${n} planes creados como borradores. Edítalos y publícalos.` }); }} />
      )}

      <CategoryChips categories={cats} items={all} selected={categoryId} onSelect={setCategoryId} />
      <div className="segmented" role="group" aria-label="Estado">
        {([["all", "Todos", all.length], ["published", "Publicados", count((i) => i.isPublished)], ["draft", "Borradores", count((i) => !i.isPublished)]] as const).map(([k, label, n]) => (
          <button key={k} aria-pressed={status === k} onClick={() => setStatus(k)}>{label} ({n})</button>
        ))}
      </div>

      {items.error && <p className="alert" role="alert">{items.error}</p>}
      {items.loading && <p className="muted" role="status">Cargando catálogo…</p>}
      {items.data && visible.length === 0 && <div className="empty card"><p className="muted">{all.length === 0 ? "El catálogo está vacío. Importa productos desde Partner Center abajo." : "No hay productos con estos filtros."}</p></div>}

      <div className="admin-grid">
        {visible.map((i) => {
          const c = catIndex.get(i.categoryId);
          const margin = effectiveMargin(i.costUsd, i.listPrice.unitPriceUsd);
          return (
            <article key={i.id} className={`admin-card ${toneFor(c?.cat.slug, c?.index)}`}>
              <div className="plan-tags">
                {c?.cat.group === "AddOn" && <span className="tag">Add-on</span>}
                <span className="tag tone">{c?.cat.name ?? "Sin categoría"}</span>
                {i.badge && <span className="ribbon">{i.badge}</span>}
                {i.isFeatured && <span className="tag">★ Destacado</span>}
              </div>
              <h3>{i.name}</h3>
              <p className="muted small">{termLabel(i.termDuration, i.billingCycle)} · <code>{i.sku}</code></p>
              <dl className="money">
                <div><dt>Costo</dt><dd>{formatUsd(i.costUsd)}</dd></div>
                <div><dt>{i.fixedListPriceUsd !== null ? "Precio fijo" : "Margen"}</dt><dd>{i.fixedListPriceUsd !== null ? formatUsd(i.fixedListPriceUsd) : `${i.defaultMarginPercent} %`}</dd></div>
                <div><dt>Precio cliente</dt><dd><strong>{formatUsd(i.listPrice.unitPriceUsd)}</strong></dd></div>
              </dl>
              {margin !== null && margin < 0 && <p className="alert small">Precio por debajo del costo ({margin} %).</p>}
              <p className="small">
                <span className={`badge ${i.isPublished ? "ok" : ""}`}>{i.isPublished ? "Publicado" : "Borrador"}</span>{" "}
                <span className="muted">{i.publishToAllCustomers ? "Todos los clientes" : `${i.audience.length} cliente${i.audience.length === 1 ? "" : "s"}`}</span>
              </p>
              <div className="actions">
                <button className="primary" onClick={() => setEditing(i)}>Editar</button>
                <button onClick={() => togglePublish(i)}>{i.isPublished ? "Despublicar" : "Publicar"}</button>
              </div>
            </article>
          );
        })}
      </div>

      <details className="card add-panel" open={items.data?.length === 0}>
        <summary><strong>Construir el catálogo desde la lista de precios de Partner Center</strong> <span className="muted">· recomendado</span></summary>
        <PriceListBuilder categories={cats} onCategoriesChanged={categories.reload} onChanged={(text) => { setMessage({ ok: true, text }); items.reload(); }} />
      </details>
      <details className="card add-panel">
        <summary><strong>+ Importar varios productos (costo manual)</strong></summary>
        <BulkImport categories={cats} items={all} onCreated={(n) => { setMessage({ ok: true, text: `${n} borrador${n === 1 ? "" : "es"} creado${n === 1 ? "" : "s"}. Edítalos y publícalos.` }); setStatus("draft"); items.reload(); }} />
      </details>
      <details className="card add-panel">
        <summary><strong>+ Agregar un producto desde Partner Center</strong></summary>
        <NewItemWizard categories={cats} onCreated={(created) => { setMessage({ ok: true, text: `"${created.name}" creado. Complétalo y publícalo.` }); items.reload(); setEditing(created); }} />
      </details>
      <details className="card add-panel">
        <summary><strong>Categorías</strong> <span className="muted">({cats.length})</span></summary>
        <CategoryForm categories={cats} onCreated={categories.reload} />
      </details>

      {editing && (
        <ItemEditor
          item={editing}
          categories={cats}
          onClose={() => setEditing(null)}
          onSaved={(saved) => { setEditing(null); setMessage({ ok: true, text: `"${saved.name}" guardado.` }); items.reload(); }}
        />
      )}
    </>
  );
}
