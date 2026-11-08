"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage, useLabels } from "../../lib/i18n";
import { useState } from "react";
import { buildItemFromOffer, suggestSku, type ItemDraft } from "../../lib/catalogAdmin";
import { useSession } from "../../lib/session";
import type { CatalogItemAdmin, Category, PartnerCenterProduct, ProductOffer } from "../../lib/types";


export function NewItemWizard({ categories, onCreated }: { categories: Category[]; onCreated: (item: CatalogItemAdmin) => void }) {
  const { api } = useSession();
  const [search, setSearch] = useState("");
  const [products, setProducts] = useState<PartnerCenterProduct[] | null>(null);
  const [product, setProduct] = useState<PartnerCenterProduct | null>(null);
  const [offers, setOffers] = useState<ProductOffer[] | null>(null);
  const [offer, setOffer] = useState<ProductOffer | null>(null);
  const [draft, setDraft] = useState<ItemDraft>({ categoryId: "", name: "", sku: "", costUsd: "", marginPercent: "15", publish: false });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const t = useTranslations("newItem");
  const price = useTranslations("price");
  const labels = useLabels();
  const errorMessage = useErrorMessage();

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
            {t("step1")}
            <input type="search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t("searchPlaceholder")} />
          </label>
          <button type="submit" disabled={busy || search.trim().length < 2}>{t("search")}</button>
        </form>
        {products?.length === 0 && <p className="muted">{t("noResults")}</p>}
        {products && products.length > 0 && !product && (
          <div className="chips">
            {products.map((p) => <button key={`${p.productId}-${p.targetView}`} className="chip" onClick={() => chooseProduct(p)} disabled={busy}>{p.title}</button>)}
          </div>
        )}
        {product && <p>{t("product")} <strong>{product.title}</strong> <code>{product.productId}</code> <button className="link" onClick={() => { setProduct(null); setOffers(null); setOffer(null); }}>{t("change")}</button></p>}
      </li>
      {product && (
        <li>
          {busy && !offers && <p className="muted" role="status">{t("loadingOffers")}</p>}
          {offers?.length === 0 && <p className="muted">{t("noOffers")}</p>}
          {offers && offers.length > 0 && (
            <label>
              {t("step2")}
              <select value={offer ? `${offer.availabilityId}|${offer.termDuration}|${offer.billingCycle}` : ""}
                onChange={(e) => {
                  const o = offers.find((x) => `${x.availabilityId}|${x.termDuration}|${x.billingCycle}` === e.target.value);
                  if (o) chooseOffer(o);
                }}>
                <option value="">{t("select")}</option>
                {offers.map((o) => (
                  <option key={`${o.availabilityId}|${o.termDuration}|${o.billingCycle}`} value={`${o.availabilityId}|${o.termDuration}|${o.billingCycle}`}>{labels.offer(o)}</option>
                ))}
              </select>
            </label>
          )}
        </li>
      )}
      {offer && (
        <li>
          <form className="grid" onSubmit={(e) => { e.preventDefault(); void create(); }}>
            <label>{t("step3")}<input value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /></label>
            <label>
              {t("category")}
              <select value={draft.categoryId} onChange={(e) => setDraft({ ...draft, categoryId: e.target.value })}>
                <option value="">{t("select")}</option>
                {categories.map((c) => <option key={c.id} value={c.id}>{c.group === "AddOn" ? `${price("addOn")} · ${c.name}` : c.name}</option>)}
              </select>
            </label>
            <label>{t("cost")}<input type="number" min="0" step="0.01" value={draft.costUsd} onChange={(e) => setDraft({ ...draft, costUsd: e.target.value })} /></label>
            <label>{t("margin")}<input type="number" min="0" max="300" step="0.5" value={draft.marginPercent} onChange={(e) => setDraft({ ...draft, marginPercent: e.target.value })} /></label>
            <label>{t("internalSku")}<input value={draft.sku} onChange={(e) => setDraft({ ...draft, sku: e.target.value })} /></label>
            <p className="muted small">{t("draftHint", { min: offer.minimumQuantity, max: offer.maximumQuantity })}</p>
            <div><button type="submit" className="primary" disabled={busy || !canCreate}>{t("create")}</button></div>
          </form>
        </li>
      )}
      {error && <p className="alert" role="alert">{error}</p>}
    </ol>
  );
}
