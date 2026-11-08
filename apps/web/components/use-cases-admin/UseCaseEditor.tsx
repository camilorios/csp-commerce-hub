"use client";

import { useState } from "react";
import type { CatalogItemAdmin, UseCaseItemRole } from "../../lib/types";
import { draftErrors, emptyItem, emptyTier, type DraftItem, type DraftTier, type UseCaseDraft } from "../../lib/useCases";

/**
 * Simple editor for one use case (Diagnóstico 4.4). Each license links to a catalog item and/or a Partner Center
 * product and SKU; the portal matches by those identifiers, so renaming a catalog item does not break it.
 */
export function UseCaseEditor({ initial, catalog, saving, onSave, onCancel }: {
  initial: UseCaseDraft;
  catalog: CatalogItemAdmin[];
  saving: boolean;
  onSave: (draft: UseCaseDraft) => void;
  onCancel: () => void;
}) {
  const [draft, setDraft] = useState(initial);
  const [submitted, setSubmitted] = useState(false);
  const errors = draftErrors(draft);
  const set = (patch: Partial<UseCaseDraft>) => setDraft((d) => ({ ...d, ...patch }));
  const setTier = (ti: number, patch: Partial<DraftTier>) =>
    setDraft((d) => ({ ...d, tiers: d.tiers.map((t, i) => (i === ti ? { ...t, ...patch } : t)) }));
  const setItem = (ti: number, ii: number, patch: Partial<DraftItem>) =>
    setTier(ti, { items: draft.tiers[ti].items.map((x, i) => (i === ii ? { ...x, ...patch } : x)) });

  function submit(e: React.FormEvent) {
    e.preventDefault();
    setSubmitted(true);
    if (errors.length === 0) onSave(draft);
  }

  return (
    <form className="card stack" onSubmit={submit} aria-label="Editar caso de uso">
      <div className="row">
        <label className="grow">Título<input value={draft.title} onChange={(e) => set({ title: e.target.value })} /></label>
        <label>Identificador (URL)<input value={draft.slug} onChange={(e) => set({ slug: e.target.value })} placeholder="gestion-de-dispositivos" /></label>
        <label className="w-24">Orden<input type="number" value={draft.sortOrder} onChange={(e) => set({ sortOrder: e.target.value })} /></label>
        <label><input type="checkbox" checked={draft.isPublished} onChange={(e) => set({ isPublished: e.target.checked })} /> Publicado</label>
      </div>
      <label>Resumen<textarea rows={2} value={draft.summary} onChange={(e) => set({ summary: e.target.value })} /></label>
      <label>Lo que obtiene el cliente (uno por línea)<textarea rows={4} value={draft.outcomes} onChange={(e) => set({ outcomes: e.target.value })} /></label>
      <label>Servicio profesional<textarea rows={2} value={draft.service} onChange={(e) => set({ service: e.target.value })} /></label>

      {draft.tiers.map((tier, ti) => (
        <fieldset key={ti} className="card">
          <legend>Rango {ti + 1}</legend>
          <div className="row">
            <label className="grow">Etiqueta<input value={tier.label} onChange={(e) => setTier(ti, { label: e.target.value })} /></label>
            <label className="w-24">Desde<input type="number" min={1} value={tier.minUsers} onChange={(e) => setTier(ti, { minUsers: e.target.value })} /></label>
            <label className="w-24">Hasta<input type="number" min={1} value={tier.maxUsers} placeholder="sin límite" onChange={(e) => setTier(ti, { maxUsers: e.target.value })} /></label>
            <button type="button" onClick={() => set({ tiers: draft.tiers.filter((_, i) => i !== ti) })}>Quitar rango</button>
          </div>
          {tier.items.map((item, ii) => (
            <div key={ii} className="row">
              <label>Tipo
                <select value={item.role} onChange={(e) => setItem(ti, ii, { role: e.target.value as UseCaseItemRole })}>
                  <option value="Base">Licencia base</option>
                  <option value="AddOn">Complemento</option>
                </select>
              </label>
              <label className="grow">Nombre visible<input value={item.licenseName} onChange={(e) => setItem(ti, ii, { licenseName: e.target.value })} /></label>
              <label className="grow">Por qué<input value={item.why} onChange={(e) => setItem(ti, ii, { why: e.target.value })} /></label>
              <label>Ítem del catálogo
                <select value={item.catalogItemId} onChange={(e) => setItem(ti, ii, { catalogItemId: e.target.value })}>
                  <option value="">Sin vincular</option>
                  {catalog.map((c) => <option key={c.id} value={c.id}>{c.name} ({c.sku})</option>)}
                </select>
              </label>
              <label>Producto PC<input value={item.partnerCenterProductId} onChange={(e) => setItem(ti, ii, { partnerCenterProductId: e.target.value })} placeholder="CFQ7TTC0…" /></label>
              <label className="w-24">SKU PC<input value={item.partnerCenterSkuId} onChange={(e) => setItem(ti, ii, { partnerCenterSkuId: e.target.value })} placeholder="0001" /></label>
              <button type="button" aria-label={`Quitar licencia ${ii + 1} del rango ${ti + 1}`} onClick={() => setTier(ti, { items: tier.items.filter((_, i) => i !== ii) })}>Quitar</button>
            </div>
          ))}
          <div className="actions">
            <button type="button" onClick={() => setTier(ti, { items: [...tier.items, emptyItem("Base")] })}>+ Licencia base</button>
            <button type="button" onClick={() => setTier(ti, { items: [...tier.items, emptyItem("AddOn")] })}>+ Complemento</button>
          </div>
        </fieldset>
      ))}
      <div className="actions">
        <button type="button" onClick={() => set({ tiers: [...draft.tiers, emptyTier()] })}>+ Rango de usuarios</button>
      </div>

      {submitted && errors.length > 0 && (
        <ul className="alert" role="alert">{errors.map((e) => <li key={e}>{e}</li>)}</ul>
      )}
      <div className="actions">
        <button className="primary" type="submit" disabled={saving}>{saving ? "Guardando…" : "Guardar"}</button>
        <button type="button" onClick={onCancel}>Cancelar</button>
      </div>
    </form>
  );
}
