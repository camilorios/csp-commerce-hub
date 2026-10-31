"use client";

import { useMemo, useState } from "react";
import { BulkImport } from "../../../../components/BulkImport";
import { BelowCostApproval, belowCostReady, noBelowCost, type BelowCostDecision } from "../../../../components/BelowCostApproval";
import { PlanCard } from "../../../../components/PlanCard";
import { PriceListBuilder } from "../../../../components/PriceListBuilder";
import {
  buildItemFromOffer, effectiveMargin, listPrice, managedServiceItem, managedServicesTemplate, offerLabel, recommendedCategories, slugify, suggestSku, withPublication, type ItemDraft,
} from "../../../../lib/catalogAdmin";
import { formatUsd, termLabel } from "../../../../lib/format";
import { toneFor } from "../../../../lib/marketplace";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { CatalogItemAdmin, Category, CategoryGroup, OrganizationSummary, PartnerCenterProduct, ProductOffer } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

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

function CategoryChips({ categories, items, selected, onSelect }: {
  categories: Category[]; items: { categoryId: string }[]; selected: string | null; onSelect: (id: string | null) => void;
}) {
  const groups: [CategoryGroup, string][] = [["Plan", "Planes"], ["AddOn", "Add-ons"]];
  return (
    <div className="chip-rows">
      <div className="chips" role="group" aria-label="Categorías">
        <button className="chip" aria-pressed={selected === null} onClick={() => onSelect(null)}>Todo ({items.length})</button>
      </div>
      {groups.map(([group, label]) => {
        const list = categories.filter((c) => c.group === group);
        if (list.length === 0) return null;
        return (
          <div key={group} className="chips" role="group" aria-label={label}>
            <span className="chips-label">{label}</span>
            {list.map((c) => (
              <button key={c.id} className="chip" aria-pressed={selected === c.id} onClick={() => onSelect(c.id)}>
                {c.name} ({items.filter((i) => i.categoryId === c.id).length})
              </button>
            ))}
          </div>
        );
      })}
    </div>
  );
}

function CategorySetup({ onDone }: { onDone: () => void }) {
  const { api } = useSession();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function create() {
    setBusy(true);
    setError(null);
    try {
      for (const [index, c] of recommendedCategories.entries()) await api.createCategory(c.name, c.slug, index, c.group);
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="card setup">
      <h2>Empieza por las categorías</h2>
      <p className="muted">Crea las familias de Microsoft 365 (Business, Enterprise, Frontline, Office 365, Education…) y los grupos de add-ons (Seguridad, Cumplimiento, Comunicaciones, IA, Dispositivos) en un clic.</p>
      <button className="primary" disabled={busy} onClick={create}>{busy ? "Creando…" : "Crear categorías recomendadas"}</button>
      {error && <p className="alert" role="alert">{error}</p>}
    </div>
  );
}

function ManagedServicesSetup({ categories, onDone }: { categories: Category[]; onDone: (created: number) => void }) {
  const { api } = useSession();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function create() {
    setBusy(true);
    setError(null);
    try {
      const { category, plans } = managedServicesTemplate;
      const existing = categories.find((c) => c.slug === category.slug);
      const categoryId = existing?.id ?? (await api.createCategory(category.name, category.slug, categories.length, category.group)).id;
      for (const plan of plans) await api.createItem(managedServiceItem(plan, categoryId));
      onDone(plans.length);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="card setup">
      <h2>Servicios administrados</h2>
      <p className="muted">Crea la categoría y tres planes de ejemplo (Essential $49, Professional $79 y Enterprise a medida) como borradores, listos para editar antes de publicar. Son servicios tuyos: no se envían a Partner Center.</p>
      <button className="primary" disabled={busy} onClick={create}>{busy ? "Creando…" : "Crear servicios administrados"}</button>
      {error && <p className="alert" role="alert">{error}</p>}
    </div>
  );
}

function CategoryForm({ categories, onCreated }: { categories: Category[]; onCreated: () => void }) {
  const { api } = useSession();
  const [name, setName] = useState("");
  const [group, setGroup] = useState<CategoryGroup>("Plan");
  const [message, setMessage] = useState<Message>(null);
  const missing = recommendedCategories.filter((r) => !categories.some((c) => c.slug === r.slug));

  async function create(n: string, slug: string, g: CategoryGroup) {
    setMessage(null);
    try {
      await api.createCategory(n, slug, categories.length, g);
      setMessage({ ok: true, text: `Categoría "${n}" creada.` });
      setName("");
      onCreated();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <div className="stack">
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void create(name.trim(), slugify(name), group); }}>
        <label>Nombre<input value={name} onChange={(e) => setName(e.target.value)} placeholder="Frontline" /></label>
        <label>
          Tipo
          <select value={group} onChange={(e) => setGroup(e.target.value as CategoryGroup)}>
            <option value="Plan">Plan</option>
            <option value="AddOn">Add-on</option>
          </select>
        </label>
        <button type="submit" disabled={name.trim().length < 2}>Crear categoría</button>
      </form>
      {missing.length > 0 && (
        <p className="muted small">
          Sugeridas:{" "}
          {missing.map((r) => <button key={r.slug} className="chip small" onClick={() => create(r.name, r.slug, r.group)}>+ {r.name}</button>)}
        </p>
      )}
      {message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}
    </div>
  );
}

function ItemEditor({ item, categories, onClose, onSaved }: {
  item: CatalogItemAdmin; categories: Category[]; onClose: () => void; onSaved: (item: CatalogItemAdmin) => void;
}) {
  const { api } = useSession();
  const [form, setForm] = useState({
    name: item.name,
    description: item.description ?? "",
    categoryId: item.categoryId,
    badge: item.badge ?? "",
    bestFor: item.bestFor ?? "",
    highlights: item.highlights.join("\n"),
    isFeatured: item.isFeatured,
    isQuoteOnly: item.isQuoteOnly,
    costUsd: String(item.costUsd),
    pricing: item.fixedListPriceUsd !== null ? "fixed" as const : "margin" as const,
    marginPercent: String(item.defaultMarginPercent),
    fixedPrice: item.fixedListPriceUsd !== null ? String(item.fixedListPriceUsd) : "",
    isPublished: item.isPublished,
    publishToAll: item.publishToAllCustomers,
  });
  const isService = item.kind === "ManagedService";
  const { me } = useSession();
  const isPlatformAdmin = me.partnerRoles.includes("PlatformAdmin");
  const [belowCost, setBelowCost] = useState<BelowCostDecision>(item.fixedListPriceUsd !== null && item.fixedListPriceUsd < item.costUsd
    ? { allow: true, justification: "" } : noBelowCost);
  const [audience, setAudience] = useState(item.audience);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = <K extends keyof typeof form>(k: K, v: (typeof form)[K]) => setForm((f) => ({ ...f, [k]: v }));

  const cost = Number(form.costUsd) || 0;
  const fixed = form.pricing === "fixed" && form.fixedPrice !== "" ? Number(form.fixedPrice) : null;
  const price = listPrice(cost, Number(form.marginPercent) || 0, fixed);
  const margin = effectiveMargin(cost, price);
  const highlights = form.highlights.split("\n").map((h) => h.trim()).filter(Boolean);
  const category = categories.find((c) => c.id === form.categoryId);
  const tone = toneFor(category?.slug, categories.indexOf(category!));

  async function save() {
    setBusy(true);
    setError(null);
    try {
      const saved = await api.updateItem(item.id, {
        allowBelowCost: belowCost.allow,
        justification: belowCost.allow ? belowCost.justification.trim() : null,
        ...withPublication(item, form.isPublished),
        name: form.name.trim(),
        description: form.description.trim() || null,
        categoryId: form.categoryId,
        costUsd: cost,
        defaultMarginPercent: Number(form.marginPercent) || 0,
        fixedListPriceUsd: fixed,
        badge: form.badge.trim() || null,
        bestFor: form.bestFor.trim() || null,
        highlights,
        isFeatured: form.isFeatured,
        isQuoteOnly: isService && form.isQuoteOnly,
        publishToAllCustomers: form.publishToAll,
        audienceOrganizationIds: audience.map((a) => a.organizationId),
      });
      onSaved(saved);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="drawer-backdrop" onClick={onClose}>
      <section className="drawer" role="dialog" aria-modal="true" aria-labelledby="editor-title" onClick={(e) => e.stopPropagation()}>
        <header className="drawer-head">
          <h2 id="editor-title">Editar producto</h2>
          <button className="link" onClick={onClose}>Cerrar</button>
        </header>
        <div className="editor">
          <form className="editor-form" onSubmit={(e) => { e.preventDefault(); void save(); }}>
            <fieldset>
              <legend>Cómo se muestra</legend>
              <label>Nombre visible<input value={form.name} onChange={(e) => set("name", e.target.value)} maxLength={200} /></label>
              <label>
                Categoría
                <select value={form.categoryId} onChange={(e) => set("categoryId", e.target.value)}>
                  {(["Plan", "AddOn"] as const).map((g) => (
                    <optgroup key={g} label={g === "Plan" ? "Planes" : "Add-ons"}>
                      {categories.filter((c) => c.group === g).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                    </optgroup>
                  ))}
                </select>
              </label>
              <div className="row">
                <label>Etiqueta<input value={form.badge} onChange={(e) => set("badge", e.target.value)} maxLength={30} placeholder="Más vendido" /></label>
                <label className="check"><input type="checkbox" checked={form.isFeatured} onChange={(e) => set("isFeatured", e.target.checked)} /> Destacar en “Más populares”</label>
              </div>
              <label>Ideal para<input value={form.bestFor} onChange={(e) => set("bestFor", e.target.value)} maxLength={200} placeholder="Pymes de hasta 300 usuarios" /></label>
              <label>Características (una por línea, máx. 10)<textarea rows={5} value={form.highlights} onChange={(e) => set("highlights", e.target.value)} placeholder={"Teams, Exchange y SharePoint\n1 TB de OneDrive\nApps de escritorio"} /></label>
              <label>Descripción<textarea rows={2} value={form.description} onChange={(e) => set("description", e.target.value)} /></label>
            </fieldset>

            <fieldset>
              <legend>Precio</legend>
              {isService && (
                <label className="check"><input type="checkbox" checked={form.isQuoteOnly} onChange={(e) => set("isQuoteOnly", e.target.checked)} /> Precio a medida: el cliente solicita cotización en lugar de comprar</label>
              )}
              <label>{isService ? "Costo de entrega (USD por usuario)" : "Costo partner (USD por licencia)"}<input type="number" min="0" step="0.01" value={form.costUsd} onChange={(e) => set("costUsd", e.target.value)} /></label>
              <div className="segmented" role="radiogroup" aria-label="Cómo calcular el precio">
                <button type="button" aria-pressed={form.pricing === "margin"} onClick={() => set("pricing", "margin")}>Margen sobre costo</button>
                <button type="button" aria-pressed={form.pricing === "fixed"} onClick={() => set("pricing", "fixed")}>Precio fijo</button>
              </div>
              {form.pricing === "margin"
                ? <label>Margen (%)<input type="number" min="0" max="300" step="0.5" value={form.marginPercent} onChange={(e) => set("marginPercent", e.target.value)} /></label>
                : <label>Precio al cliente (USD)<input type="number" min="0.01" step="0.01" value={form.fixedPrice} onChange={(e) => set("fixedPrice", e.target.value)} /></label>}
              <BelowCostApproval priceUsd={price} costUsd={cost} isPlatformAdmin={isPlatformAdmin} value={belowCost} onChange={setBelowCost} />
              <dl className="money">
                <div><dt>Precio cliente</dt><dd><strong>{formatUsd(price)}</strong></dd></div>
                <div><dt>Ganancia / licencia</dt><dd>{formatUsd(price - cost)}</dd></div>
                <div><dt>Margen real</dt><dd className={margin !== null && margin < 0 ? "bad" : ""}>{margin === null ? "—" : `${margin} %`}</dd></div>
              </dl>
            </fieldset>

            <fieldset>
              <legend>Publicación</legend>
              <label className="check"><input type="checkbox" checked={form.isPublished} onChange={(e) => set("isPublished", e.target.checked)} /> Publicado en el marketplace</label>
              <div className="segmented" role="radiogroup" aria-label="Quién lo ve">
                <button type="button" aria-pressed={form.publishToAll} onClick={() => set("publishToAll", true)}>Todos los clientes</button>
                <button type="button" aria-pressed={!form.publishToAll} onClick={() => set("publishToAll", false)}>Clientes seleccionados</button>
              </div>
              {!form.publishToAll && <AudiencePicker audience={audience} onChange={setAudience} />}
            </fieldset>

            {error && <p className="alert" role="alert">{error}</p>}
            <div className="actions">
              <button type="submit" className="primary" disabled={busy || form.name.trim().length < 2 || !belowCostReady(price, cost, belowCost)}>{busy ? "Guardando…" : "Guardar"}</button>
              <button type="button" onClick={onClose}>Cancelar</button>
            </div>

            <CustomerPrices item={item} cost={cost} />
          </form>

          <aside className="preview" aria-label="Vista previa">
            <p className="eyebrow">Así lo verá el cliente</p>
            <PlanCard
              data={{ name: form.name || "Nombre del producto", description: form.description || null, kind: item.kind, termDuration: item.termDuration,
                billingCycle: item.billingCycle, priceUsd: price, badge: form.badge || null, bestFor: form.bestFor || null, highlights, isFeatured: form.isFeatured, isQuoteOnly: isService && form.isQuoteOnly }}
              categoryName={category?.name}
              tone={tone}
              variant={category?.group === "AddOn" ? "addon" : form.isFeatured ? "featured" : "plan"}
            >
              <button className={category?.group === "AddOn" ? "outline" : "primary"} disabled>{category?.group === "AddOn" ? "Agregar al plan →" : "Agregar"}</button>
            </PlanCard>
          </aside>
        </div>
      </section>
    </div>
  );
}

function useOrgSearch() {
  const { api } = useSession();
  const [term, setTerm] = useState("");
  const [results, setResults] = useState<OrganizationSummary[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  async function find() {
    setError(null);
    try {
      setResults((await api.organizations(term.trim())).items);
    } catch (e) {
      setError(errorMessage(e));
    }
  }
  return { term, setTerm, results, setResults, find, error };
}

function AudiencePicker({ audience, onChange }: { audience: CatalogItemAdmin["audience"]; onChange: (a: CatalogItemAdmin["audience"]) => void }) {
  const s = useOrgSearch();
  return (
    <div className="stack">
      <div className="chips">
        {audience.length === 0 && <span className="muted small">Ningún cliente seleccionado todavía.</span>}
        {audience.map((a) => (
          <span key={a.organizationId} className="chip selected">
            {a.name} <button type="button" className="link" aria-label={`Quitar ${a.name}`} onClick={() => onChange(audience.filter((x) => x.organizationId !== a.organizationId))}>×</button>
          </span>
        ))}
      </div>
      <div className="actions">
        <label>Buscar cliente<input value={s.term} onChange={(e) => s.setTerm(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void s.find(); } }} placeholder="Nombre del cliente" /></label>
        <button type="button" onClick={s.find} disabled={s.term.trim().length < 2}>Buscar</button>
      </div>
      {s.error && <p className="alert small">{s.error}</p>}
      {s.results && (
        <div className="chips">
          {s.results.length === 0 && <span className="muted small">Sin resultados.</span>}
          {s.results.filter((o) => !audience.some((a) => a.organizationId === o.id)).map((o) => (
            <button type="button" key={o.id} className="chip" onClick={() => onChange([...audience, { organizationId: o.id, name: o.name }])}>+ {o.name}</button>
          ))}
        </div>
      )}
    </div>
  );
}

function CustomerPrices({ item, cost }: { item: CatalogItemAdmin; cost: number }) {
  const { api } = useSession();
  const prices = useLoader(() => api.itemPrices(item.id), [api, item.id]);
  const s = useOrgSearch();
  const [org, setOrg] = useState<OrganizationSummary | null>(null);
  const [mode, setMode] = useState<"margin" | "fixed">("margin");
  const [value, setValue] = useState("");
  const [error, setError] = useState<string | null>(null);
  const { me } = useSession();
  const isPlatformAdmin = me.partnerRoles.includes("PlatformAdmin");
  const [belowCost, setBelowCost] = useState<BelowCostDecision>(noBelowCost);
  const candidate = value === "" ? cost : listPrice(cost, Number(value), mode === "fixed" ? Number(value) : null);

  async function run(fn: () => Promise<unknown>) {
    setError(null);
    try {
      await fn();
      prices.reload();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <fieldset>
      <legend>Precios especiales por cliente</legend>
      <p className="muted small">Sustituyen el precio de lista solo para ese cliente.</p>
      {prices.data?.length === 0 && <p className="muted small">Ningún cliente tiene precio especial.</p>}
      {prices.data && prices.data.length > 0 && (
        <ul className="plain">
          {prices.data.map((p) => (
            <li key={p.organizationId} className="cart-line">
              <span><strong>{p.organizationName}</strong><br /><span className="muted small">{p.fixedUnitPriceUsd !== null ? "Precio fijo" : `Margen ${p.marginPercent} %`}</span></span>
              <span className="cart-line-end">
                <strong>{formatUsd(p.price.unitPriceUsd)}</strong>
                <button type="button" className="link" onClick={() => run(() => api.deleteCustomerPrice(p.organizationId, item.id))}>Quitar</button>
              </span>
            </li>
          ))}
        </ul>
      )}
      {!org ? (
        <>
          <div className="actions">
            <label>Cliente<input value={s.term} onChange={(e) => s.setTerm(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void s.find(); } }} placeholder="Buscar cliente" /></label>
            <button type="button" onClick={s.find} disabled={s.term.trim().length < 2}>Buscar</button>
          </div>
          {s.results && <div className="chips">{s.results.map((o) => <button type="button" key={o.id} className="chip" onClick={() => setOrg(o)}>{o.name}</button>)}</div>}
        </>
      ) : (
        <div className="actions">
          <span className="chip selected">{org.name} <button type="button" className="link" onClick={() => setOrg(null)} aria-label="Cambiar cliente">×</button></span>
          <select value={mode} onChange={(e) => setMode(e.target.value as "margin" | "fixed")} aria-label="Tipo de precio">
            <option value="margin">Margen %</option>
            <option value="fixed">Precio fijo USD</option>
          </select>
          <input type="number" min="0" step="0.01" value={value} onChange={(e) => setValue(e.target.value)} aria-label="Valor" style={{ width: "7rem" }} />
          {value !== "" && <span className="muted small">= {formatUsd(listPrice(cost, Number(value), mode === "fixed" ? Number(value) : null))}</span>}
          <BelowCostApproval priceUsd={candidate} costUsd={cost} isPlatformAdmin={isPlatformAdmin} value={belowCost} onChange={setBelowCost} />
          <button type="button" disabled={value === "" || !belowCostReady(candidate, cost, belowCost)} onClick={() => run(async () => {
            const approval = { allowBelowCost: belowCost.allow, justification: belowCost.allow ? belowCost.justification.trim() : null };
            await api.setCustomerPrice(org.id, item.id, mode === "margin"
              ? { marginPercent: Number(value), fixedUnitPriceUsd: null, ...approval }
              : { marginPercent: null, fixedUnitPriceUsd: Number(value), ...approval });
            setOrg(null); setValue(""); setBelowCost(noBelowCost);
          })}>Aplicar</button>
        </div>
      )}
      {error && <p className="alert small">{error}</p>}
    </fieldset>
  );
}

function NewItemWizard({ categories, onCreated }: { categories: Category[]; onCreated: (item: CatalogItemAdmin) => void }) {
  const { api } = useSession();
  const [search, setSearch] = useState("");
  const [products, setProducts] = useState<PartnerCenterProduct[] | null>(null);
  const [product, setProduct] = useState<PartnerCenterProduct | null>(null);
  const [offers, setOffers] = useState<ProductOffer[] | null>(null);
  const [offer, setOffer] = useState<ProductOffer | null>(null);
  const [draft, setDraft] = useState<ItemDraft>({ categoryId: "", name: "", sku: "", costUsd: "", marginPercent: "15", publish: false });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function run<T>(fn: () => Promise<T>): Promise<T | undefined> {
    setBusy(true);
    setError(null);
    try {
      return await fn();
    } catch (e) {
      setError(errorMessage(e));
      return undefined;
    } finally {
      setBusy(false);
    }
  }

  async function findProducts() {
    setProduct(null); setOffers(null); setOffer(null);
    const page = await run(() => api.partnerCenterProducts(search.trim()));
    if (page) setProducts(page.items);
  }

  async function chooseProduct(p: PartnerCenterProduct) {
    setProduct(p); setOffer(null);
    const list = await run(() => api.productOffers(p.productId));
    if (list) setOffers(list);
  }

  function chooseOffer(o: ProductOffer) {
    setOffer(o);
    setDraft((d) => ({ ...d, name: o.skuTitle ?? product?.title ?? "", sku: suggestSku(product!.productId, o) }));
  }

  async function create() {
    if (!product || !offer) return;
    const created = await run(() => api.createItem(buildItemFromOffer(product.productId, product.productType, offer, draft)));
    if (created) {
      onCreated(created);
      setOffer(null); setOffers(null); setProduct(null); setProducts(null); setSearch("");
      setDraft((d) => ({ ...d, name: "", sku: "", costUsd: "" }));
    }
  }

  const canCreate = offer && draft.categoryId && draft.name.trim().length >= 2 && draft.sku.trim().length >= 2 && Number(draft.costUsd) >= 0 && draft.costUsd !== "";

  return (
    <ol className="wizard">
      <li>
        <form className="actions" role="search" onSubmit={(e) => { e.preventDefault(); void findProducts(); }}>
          <label>
            1. Busca el producto sincronizado
            <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Business Basic" />
          </label>
          <button type="submit" disabled={busy || search.trim().length < 2}>Buscar</button>
        </form>
        {products?.length === 0 && <p className="muted">Sin resultados. ¿Sincronizaste el catálogo en Partner Center?</p>}
        {products && products.length > 0 && !product && (
          <div className="chips">
            {products.map((p) => <button key={`${p.productId}-${p.targetView}`} className="chip" onClick={() => chooseProduct(p)} disabled={busy}>{p.title}</button>)}
          </div>
        )}
        {product && <p>Producto: <strong>{product.title}</strong> <code>{product.productId}</code> <button className="link" onClick={() => { setProduct(null); setOffers(null); setOffer(null); }}>Cambiar</button></p>}
      </li>
      {product && (
        <li>
          {busy && !offers && <p className="muted" role="status">Consultando SKUs en Partner Center…</p>}
          {offers?.length === 0 && <p className="muted">No hay ofertas comprables para este producto.</p>}
          {offers && offers.length > 0 && (
            <label>
              2. Elige la oferta (SKU, plazo y facturación)
              <select value={offer ? `${offer.availabilityId}|${offer.termDuration}|${offer.billingCycle}` : ""}
                onChange={(e) => {
                  const o = offers.find((x) => `${x.availabilityId}|${x.termDuration}|${x.billingCycle}` === e.target.value);
                  if (o) chooseOffer(o);
                }}>
                <option value="">Selecciona…</option>
                {offers.map((o) => (
                  <option key={`${o.availabilityId}|${o.termDuration}|${o.billingCycle}`} value={`${o.availabilityId}|${o.termDuration}|${o.billingCycle}`}>{offerLabel(o)}</option>
                ))}
              </select>
            </label>
          )}
        </li>
      )}
      {offer && (
        <li>
          <form className="grid" onSubmit={(e) => { e.preventDefault(); void create(); }}>
            <label>3. Nombre visible<input value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
            <label>
              Categoría
              <select value={draft.categoryId} onChange={(e) => setDraft({ ...draft, categoryId: e.target.value })}>
                <option value="">Selecciona…</option>
                {categories.map((c) => <option key={c.id} value={c.id}>{c.group === "AddOn" ? `Add-on · ${c.name}` : c.name}</option>)}
              </select>
            </label>
            <label>Costo partner (USD)<input type="number" min="0" step="0.01" value={draft.costUsd} onChange={(e) => setDraft({ ...draft, costUsd: e.target.value })} /></label>
            <label>Margen (%)<input type="number" min="0" max="300" step="0.5" value={draft.marginPercent} onChange={(e) => setDraft({ ...draft, marginPercent: e.target.value })} /></label>
            <label>SKU interno<input value={draft.sku} onChange={(e) => setDraft({ ...draft, sku: e.target.value })} /></label>
            <p className="muted small">Se crea como borrador; después lo editas y publicas. Cantidad {offer.minimumQuantity}–{offer.maximumQuantity}.</p>
            <div><button type="submit" className="primary" disabled={busy || !canCreate}>Crear producto</button></div>
          </form>
        </li>
      )}
      {error && <p className="alert" role="alert">{error}</p>}
    </ol>
  );
}

/** Prices that no longer cover the cost, e.g. after a new price list (Diagnóstico P0-04). */
function BelowCostPanel({ version }: { version: number }) {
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
