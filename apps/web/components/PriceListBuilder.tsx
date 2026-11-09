"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage, useFormat, useLabels } from "../lib/i18n";
import { useMemo, useState } from "react";
import { buildItemFromOffer, matchOffer, recommendedCategories, suggestSku } from "../lib/catalogAdmin";
import { useSession } from "../lib/session";
import type { Category, PriceListOffer, ProductOffer } from "../lib/types";
import { useLoader } from "../lib/useLoader";

type Pricing = "erp" | "margin";
const rowKey = (o: PriceListOffer) => [o.productId, o.skuId, o.termDuration, o.billingCycle, o.segment].join("|");
type RowState = { state: "creating" | "created" | "error"; error?: string };

/**
 * Builds the catalog from the Partner Center NCE price list: upload the file once, pick the best-selling licenses
 * (preselected) and create them with the real partner cost and either Microsoft's ERP price or cost + margin.
 */
export function PriceListBuilder({ categories, onChanged, onCategoriesChanged }: {
  categories: Category[]; onChanged: (text: string) => void; onCategoriesChanged?: () => void;
}) {
  const { api } = useSession();
  const summary = useLoader(() => api.priceListSummary(), [api]);
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const offers = useLoader(summary.data ? () => api.priceListOffers(query) : null, [api, summary.data, query]);
  const [selected, setSelected] = useState<Set<string> | null>(null);
  const [pricing, setPricing] = useState<Pricing>("erp");
  const [margin, setMargin] = useState("15");
  const [fallbackCategory, setFallbackCategory] = useState("");
  const [status, setStatus] = useState<Record<string, RowState>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const t = useTranslations("priceList");
  const priceText = useTranslations("price");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();

  const bySlug = useMemo(() => new Map(categories.map((c) => [c.slug, c])), [categories]);
  const rows = offers.data ?? [];
  // Default selection: recommended annual-commitment, monthly-billed offers that are not in the catalog yet.
  const chosen = selected ?? new Set(rows.filter((o) => o.isRecommended && !o.catalogItemId && o.termDuration === "P1Y" && o.billingCycle === "monthly").map(rowKey));
  const categoryFor = (o: PriceListOffer) => (o.suggestedCategorySlug ? bySlug.get(o.suggestedCategorySlug) : undefined) ?? categories.find((c) => c.id === fallbackCategory);
  const priceFor = (o: PriceListOffer) =>
    pricing === "erp" && o.erpPriceUsd !== null ? o.erpPriceUsd : Math.round(o.costUsd * (1 + (Number(margin) || 0) / 100) * 100) / 100;

  function toggle(o: PriceListOffer) {
    const next = new Set(chosen);
    if (next.has(rowKey(o))) next.delete(rowKey(o));
    else next.add(rowKey(o));
    setSelected(next);
  }

  async function upload(file: File) {
    setBusy(true);
    setError(null);
    try {
      const s = await api.uploadPriceList(file);
      onChanged(t("uploaded", { rows: s.rows, products: s.products, market: s.market, currency: s.currency }));
      summary.reload();
      setSelected(null);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function applyCosts() {
    setBusy(true);
    setError(null);
    try {
      const r = await api.applyPriceListCosts();
      onChanged(t("costsUpdated", { updated: r.updated, unchanged: r.unchanged, missing: r.notInPriceList }) +
        (r.belowCost > 0 ? t("belowCostWarning", { count: r.belowCost }) : ""));
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function create() {
    setBusy(true);
    setError(null);
    const offersByProduct = new Map<string, ProductOffer[]>();
    const selectedRows = rows.filter((r) => chosen.has(rowKey(r)) && !r.catalogItemId);
    // Suggested categories that do not exist yet (e.g. a fresh database) are created from the recommended set.
    const known = new Map(bySlug);
    for (const slug of new Set(selectedRows.map((r) => r.suggestedCategorySlug).filter((s): s is string => !!s && !known.has(s)))) {
      const template = recommendedCategories.find((c) => c.slug === slug);
      if (!template) continue;
      try {
        known.set(slug, await api.createCategory(template.name, template.slug, recommendedCategories.indexOf(template), template.group));
      } catch (e) {
        setError(t("categoryFailed", { name: template.name, error: errorMessage(e) }));
      }
    }
    const resolveCategory = (o: PriceListOffer) =>
      (o.suggestedCategorySlug ? known.get(o.suggestedCategorySlug) : undefined) ?? categories.find((c) => c.id === fallbackCategory);
    let created = 0;
    for (const o of selectedRows) {
      const key = rowKey(o);
      const category = resolveCategory(o);
      setStatus((s) => ({ ...s, [key]: { state: "creating" } }));
      try {
        if (!category) throw new Error(t("noCategory"));
        if (!offersByProduct.has(o.productId)) offersByProduct.set(o.productId, await api.productOffers(o.productId));
        const offer = matchOffer(offersByProduct.get(o.productId)!, o.skuId, o.termDuration, o.billingCycle);
        if (!offer) throw new Error(t("offerUnavailable"));
        const item = buildItemFromOffer(o.productId, null, offer, {
          categoryId: category.id, name: o.skuTitle, sku: suggestSku(o.productId, offer), costUsd: String(o.costUsd), marginPercent: margin, publish: false,
        });
        await api.createItem({ ...item, fixedListPriceUsd: pricing === "erp" && o.erpPriceUsd !== null ? o.erpPriceUsd : null });
        setStatus((s) => ({ ...s, [key]: { state: "created" } }));
        created++;
      } catch (e) {
        setStatus((s) => ({ ...s, [key]: { state: "error", error: errorMessage(e) } }));
      }
    }
    setBusy(false);
    if (created > 0) {
      onCategoriesChanged?.();
      onChanged(t("created", { count: created }));
      offers.reload();
      setSelected(null);
    }
  }

  const pending = rows.filter((r) => chosen.has(rowKey(r)) && !r.catalogItemId).length;

  return (
    <div className="stack">
      <div className="pricelist-status">
        {summary.data ? (
          <p>
            <span className="badge ok">{t("loaded")}</span>{" "}
            {t("summary", { rows: summary.data.rows, products: summary.data.products, market: summary.data.market, currency: summary.data.currency, date: format.date(summary.data.importedAt) })}
          </p>
        ) : summary.loading ? <p className="muted">{t("checking")}</p> : <p><span className="badge warn">{t("none")}</span></p>}
        <ol className="muted small">
          <li>{t.rich("howtoDownload", { strong: (chunks) => <strong>{chunks}</strong> })}</li>
          <li>{t("howtoUpload")}</li>
        </ol>
        <div className="actions">
          <label className="button">
            {busy ? t("processing") : summary.data ? t("uploadNew") : t("upload")}
            <input type="file" accept=".csv,.zip" className="sr-only" disabled={busy} onChange={(e) => { const f = e.target.files?.[0]; if (f) void upload(f); e.target.value = ""; }} />
          </label>
          {summary.data && <button disabled={busy} onClick={applyCosts}>{t("applyCosts")}</button>}
        </div>
        <p className="muted small">{t("whyFile")}</p>
      </div>

      {error && <p className="alert" role="alert">{error}</p>}

      {summary.data && (
        <>
          <div className="page-head">
            <div>
              <h3>{query ? t("resultsFor", { query }) : t("bestSellers")}</h3>
              <p className="muted small">{query ? t("pickToAdd") : t("preselected")}</p>
            </div>
            <form className="actions" role="search" onSubmit={(e) => { e.preventDefault(); setQuery(search.trim()); setSelected(null); }}>
              <input type="search" aria-label={t("searchLabel")} placeholder={t("searchPlaceholder")} value={search} onChange={(e) => setSearch(e.target.value)} />
              <button type="submit">{t("search")}</button>
              {query && <button type="button" className="link" onClick={() => { setQuery(""); setSearch(""); setSelected(null); }}>{t("seeRecommended")}</button>}
            </form>
          </div>

          <div className="actions">
            <div className="segmented" role="radiogroup" aria-label={t("customerPrice")}>
              <button type="button" aria-pressed={pricing === "erp"} onClick={() => setPricing("erp")}>{t("erp")}</button>
              <button type="button" aria-pressed={pricing === "margin"} onClick={() => setPricing("margin")}>{t("costPlusMargin")}</button>
            </div>
            {pricing === "margin" && <label>{t("marginPercent")}<input type="number" min="0" max="300" step="0.5" value={margin} onChange={(e) => setMargin(e.target.value)} className="w-24" /></label>}
            <label>
              {t("fallbackCategory")}
              <select value={fallbackCategory} onChange={(e) => setFallbackCategory(e.target.value)}>
                <option value="">—</option>
                {categories.map((c) => <option key={c.id} value={c.id}>{c.group === "AddOn" ? `${priceText("addOn")} · ${c.name}` : c.name}</option>)}
              </select>
            </label>
          </div>

          {offers.loading && <p className="muted" role="status">{t("loading")}</p>}
          {offers.error && <p className="alert">{offers.error}</p>}
          {offers.data?.length === 0 && <p className="muted">{query ? t("noResults") : t("noRecommended")}</p>}
          {rows.length > 0 && (
            <div className="table-wrap">
              <table className="table-compact">
                <thead>
                  <tr>
                    <th scope="col"><span className="sr-only">{t("select")}</span></th><th scope="col">{t("license")}</th><th scope="col">{t("term")}</th><th scope="col">{t("category")}</th>
                    <th scope="col" className="num">{t("yourCost")}</th><th scope="col" className="num">{t("erpColumn")}</th><th scope="col" className="num">{t("customerPriceColumn")}</th><th scope="col" className="num">{t("margin")}</th><th scope="col">{t("status")}</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((o) => {
                    const key = rowKey(o);
                    const price = priceFor(o);
                    const st = status[key];
                    return (
                      <tr key={key} className={o.catalogItemId ? "muted" : ""}>
                        <td><input type="checkbox" aria-label={t("selectItem", { name: o.skuTitle })} disabled={!!o.catalogItemId || busy} checked={!o.catalogItemId && chosen.has(key)} onChange={() => toggle(o)} /></td>
                        <td><strong>{o.skuTitle}</strong>{o.segment && o.segment !== "Commercial" && <span className="muted small"> · {o.segment}</span>}</td>
                        <td className="nowrap">{labels.termAndCycleShort(o.termDuration, o.billingCycle)}</td>
                        <td>{categoryFor(o)?.name ?? <span className="muted small">—</span>}{o.isAddOn && <span className="tag">{priceText("addOn")}</span>}</td>
                        <td className="num">{format.usd(o.costUsd)}</td>
                        <td className="num">{o.erpPriceUsd !== null ? format.usd(o.erpPriceUsd) : "—"}</td>
                        <td className="num"><strong>{format.usd(price)}</strong></td>
                        <td className="num">{o.costUsd > 0 ? t("percent", { value: Math.round(((price - o.costUsd) / o.costUsd) * 1000) / 10 }) : "—"}</td>
                        <td>
                          {o.catalogItemId ? <span className="badge ok">{t("inCatalog")}</span>
                            : st?.state === "creating" ? <span className="muted small">{t("creating")}</span>
                            : st?.state === "created" ? <span className="badge ok">{t("createdBadge")}</span>
                            : st?.state === "error" ? <span className="badge bad" title={st.error}>{t("error")}</span> : null}
                          {st?.error && <div className="alert small">{st.error}</div>}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )}
          <div className="actions">
            <button className="primary" disabled={busy || pending === 0} onClick={create}>
              {busy ? t("creating") : t("addPending", { count: pending })}
            </button>
          </div>
        </>
      )}
    </div>
  );
}
