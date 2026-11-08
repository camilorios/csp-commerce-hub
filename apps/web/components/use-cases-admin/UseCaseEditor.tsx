"use client";

import { useTranslations } from "next-intl";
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
  const t = useTranslations("useCaseEditor");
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
    <form className="card stack" onSubmit={submit} aria-label={t("label")}>
      <div className="row">
        <label className="grow">{t("title")}<input value={draft.title} onChange={(e) => set({ title: e.target.value })} /></label>
        <label>{t("slug")}<input value={draft.slug} onChange={(e) => set({ slug: e.target.value })} placeholder={t("slugPlaceholder")} /></label>
        <label className="w-24">{t("order")}<input type="number" value={draft.sortOrder} onChange={(e) => set({ sortOrder: e.target.value })} /></label>
        <label><input type="checkbox" checked={draft.isPublished} onChange={(e) => set({ isPublished: e.target.checked })} /> {t("published")}</label>
      </div>
      <label>{t("summary")}<textarea rows={2} value={draft.summary} onChange={(e) => set({ summary: e.target.value })} /></label>
      <label>{t("outcomes")}<textarea rows={4} value={draft.outcomes} onChange={(e) => set({ outcomes: e.target.value })} /></label>
      <label>{t("service")}<textarea rows={2} value={draft.service} onChange={(e) => set({ service: e.target.value })} /></label>

      {draft.tiers.map((tier, ti) => (
        <fieldset key={ti} className="card">
          <legend>{t("tier", { number: ti + 1 })}</legend>
          <div className="row">
            <label className="grow">{t("tierLabel")}<input value={tier.label} onChange={(e) => setTier(ti, { label: e.target.value })} /></label>
            <label className="w-24">{t("from")}<input type="number" min={1} value={tier.minUsers} onChange={(e) => setTier(ti, { minUsers: e.target.value })} /></label>
            <label className="w-24">{t("to")}<input type="number" min={1} value={tier.maxUsers} placeholder={t("unlimited")} onChange={(e) => setTier(ti, { maxUsers: e.target.value })} /></label>
            <button type="button" onClick={() => set({ tiers: draft.tiers.filter((_, i) => i !== ti) })}>{t("removeTier")}</button>
          </div>
          {tier.items.map((item, ii) => (
            <div key={ii} className="row">
              <label>{t("type")}
                <select value={item.role} onChange={(e) => setItem(ti, ii, { role: e.target.value as UseCaseItemRole })}>
                  <option value="Base">{t("baseLicense")}</option>
                  <option value="AddOn">{t("addOn")}</option>
                </select>
              </label>
              <label className="grow">{t("displayName")}<input value={item.licenseName} onChange={(e) => setItem(ti, ii, { licenseName: e.target.value })} /></label>
              <label className="grow">{t("why")}<input value={item.why} onChange={(e) => setItem(ti, ii, { why: e.target.value })} /></label>
              <label>{t("catalogItem")}
                <select value={item.catalogItemId} onChange={(e) => setItem(ti, ii, { catalogItemId: e.target.value })}>
                  <option value="">{t("unlinked")}</option>
                  {catalog.map((c) => <option key={c.id} value={c.id}>{c.name} ({c.sku})</option>)}
                </select>
              </label>
              <label>{t("pcProduct")}<input value={item.partnerCenterProductId} onChange={(e) => setItem(ti, ii, { partnerCenterProductId: e.target.value })} placeholder="CFQ7TTC0…" /></label>
              <label className="w-24">{t("pcSku")}<input value={item.partnerCenterSkuId} onChange={(e) => setItem(ti, ii, { partnerCenterSkuId: e.target.value })} placeholder="0001" /></label>
              <button type="button" aria-label={t("removeLicenseLabel", { license: ii + 1, tier: ti + 1 })} onClick={() => setTier(ti, { items: tier.items.filter((_, i) => i !== ii) })}>{t("remove")}</button>
            </div>
          ))}
          <div className="actions">
            <button type="button" onClick={() => setTier(ti, { items: [...tier.items, emptyItem("Base")] })}>{t("addBase")}</button>
            <button type="button" onClick={() => setTier(ti, { items: [...tier.items, emptyItem("AddOn")] })}>{t("addAddOn")}</button>
          </div>
        </fieldset>
      ))}
      <div className="actions">
        <button type="button" onClick={() => set({ tiers: [...draft.tiers, emptyTier(t("anySize"))] })}>{t("addTier")}</button>
      </div>

      {submitted && errors.length > 0 && (
        <ul className="alert" role="alert">{errors.map((e) => {
          const text = t(`errors.${e.key}`, "tier" in e ? { tier: e.tier } : {});
          return <li key={text}>{text}</li>;
        })}</ul>
      )}
      <div className="actions">
        <button className="primary" type="submit" disabled={saving}>{saving ? t("saving") : t("save")}</button>
        <button type="button" onClick={onCancel}>{t("cancel")}</button>
      </div>
    </form>
  );
}
