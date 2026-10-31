"use client";

import { useState } from "react";
import { Dialog } from "../ui/Dialog";
import { BelowCostApproval, belowCostReady, noBelowCost, type BelowCostDecision } from "../BelowCostApproval";
import { PlanCard } from "../PlanCard";
import { effectiveMargin, listPrice, withPublication } from "../../lib/catalogAdmin";
import { formatUsd } from "../../lib/format";
import { toneFor } from "../../lib/marketplace";
import { useSession } from "../../lib/session";
import type { CatalogItemAdmin, Category, OrganizationSummary } from "../../lib/types";
import { errorMessage, useLoader } from "../../lib/useLoader";


export function ItemEditor({ item, categories, onClose, onSaved }: {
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
  const [initialForm] = useState(() => JSON.stringify(form));
  const dirty = JSON.stringify(form) !== initialForm || audience !== item.audience;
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
    <Dialog title="Editar producto" open onClose={onClose} dirty={dirty}>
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
    </Dialog>
  );
}

export function useOrgSearch() {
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

export function AudiencePicker({ audience, onChange }: { audience: CatalogItemAdmin["audience"]; onChange: (a: CatalogItemAdmin["audience"]) => void }) {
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

export function CustomerPrices({ item, cost }: { item: CatalogItemAdmin; cost: number }) {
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
          <input type="number" min="0" step="0.01" value={value} onChange={(e) => setValue(e.target.value)} aria-label="Valor" className="w-28" />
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
