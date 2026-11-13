"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import { useState } from "react";
import { Dialog } from "../ui/Dialog";
import { BelowCostApproval, belowCostReady, noBelowCost, type BelowCostDecision } from "../BelowCostApproval";
import { PlanCard } from "../PlanCard";
import { effectiveMargin, listPrice, withPublication } from "../../lib/catalogAdmin";
import { toneFor } from "../../lib/marketplace";
import { useSession } from "../../lib/session";
import type { CatalogItemAdmin, Category, OrganizationSummary } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";
import { serviceLines, type ServiceLine } from "../../lib/managedServices";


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
    // MANAGED-01: managed services can be priced as a percentage of the monthly statement of one service line.
    percentPricing: item.pricingModel === "PercentOfStatement",
    serviceLine: (item.serviceLine ?? "Microsoft365") as ServiceLine,
    percent: item.percentOfStatement != null ? String(item.percentOfStatement) : "10",
  });
  const isService = item.kind === "ManagedService";
  const percentPricing = isService && form.percentPricing;

  const { me } = useSession();
  const isPlatformAdmin = me.partnerRoles.includes("PlatformAdmin");
  const [belowCost, setBelowCost] = useState<BelowCostDecision>(item.fixedListPriceUsd !== null && item.fixedListPriceUsd < item.costUsd
    ? { allow: true, justification: "" } : noBelowCost);
  const [audience, setAudience] = useState(item.audience);
  const [initialForm] = useState(() => JSON.stringify(form));
  const dirty = JSON.stringify(form) !== initialForm || audience !== item.audience;
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const t = useTranslations("itemEditor");
  const card = useTranslations("productCard");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const errorMessage = useErrorMessage();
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
        fixedListPriceUsd: percentPricing ? null : fixed,
        badge: form.badge.trim() || null,
        bestFor: form.bestFor.trim() || null,
        highlights,
        isFeatured: form.isFeatured,
        isQuoteOnly: isService && !percentPricing && form.isQuoteOnly,
        ...(percentPricing
          ? { pricingModel: "PercentOfStatement" as const, serviceLine: form.serviceLine, percentOfStatement: Number(form.percent),
              minQuantity: 1, maxQuantity: 1, termDuration: null }
          : { pricingModel: "PerUnit" as const, percentOfStatement: null, percentBase: null, serviceLine: isService ? item.serviceLine ?? null : null }),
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
    <Dialog title={t("title")} open onClose={onClose} dirty={dirty}>
        <div className="editor">
          <form className="editor-form" onSubmit={(e) => { e.preventDefault(); void save(); }}>
            <fieldset>
              <legend>{t("display")}</legend>
              <label>{t("name")}<input value={form.name} onChange={(e) => set("name", e.target.value)} maxLength={200} /></label>
              <label>
                {t("category")}
                <select value={form.categoryId} onChange={(e) => set("categoryId", e.target.value)}>
                  {(["Plan", "AddOn"] as const).map((g) => (
                    <optgroup key={g} label={g === "Plan" ? t("plans") : t("addOns")}>
                      {categories.filter((c) => c.group === g).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                    </optgroup>
                  ))}
                </select>
              </label>
              <div className="row">
                <label>{t("badge")}<input value={form.badge} onChange={(e) => set("badge", e.target.value)} maxLength={30} placeholder={t("badgePlaceholder")} /></label>
                <label className="check"><input type="checkbox" checked={form.isFeatured} onChange={(e) => set("isFeatured", e.target.checked)} /> {t("feature")}</label>
              </div>
              <label>{t("bestFor")}<input value={form.bestFor} onChange={(e) => set("bestFor", e.target.value)} maxLength={200} placeholder={t("bestForPlaceholder")} /></label>
              <label>{t("highlights")}<textarea rows={5} value={form.highlights} onChange={(e) => set("highlights", e.target.value)} placeholder={t("highlightsPlaceholder")} /></label>
              <label>{t("description")}<textarea rows={2} value={form.description} onChange={(e) => set("description", e.target.value)} /></label>
            </fieldset>

            <fieldset>
              <legend>{t("price")}</legend>
              {isService && (
                <div className="segmented" role="radiogroup" aria-label={t("pricingModel")}>
                  <button type="button" aria-pressed={!form.percentPricing} onClick={() => set("percentPricing", false)}>{t("perUnitPricing")}</button>
                  <button type="button" aria-pressed={form.percentPricing} onClick={() => set("percentPricing", true)}>{t("percentPricing")}</button>
                </div>
              )}
              {percentPricing ? (
                <>
                  <label>
                    {t("serviceLine")}
                    <select value={form.serviceLine} onChange={(e) => set("serviceLine", e.target.value as ServiceLine)}>
                      {serviceLines.map((l) => <option key={l} value={l}>{lineNames(l)}</option>)}
                    </select>
                  </label>
                  <label>{t("percentOfStatement")}<input type="number" min="0.5" max="100" step="0.5" value={form.percent} onChange={(e) => set("percent", e.target.value)} /></label>
                  <p className="muted small">{t("percentHint", { line: lineNames(form.serviceLine) })}</p>
                </>
              ) : (
              <>
              {isService && (
                <label className="check"><input type="checkbox" checked={form.isQuoteOnly} onChange={(e) => set("isQuoteOnly", e.target.checked)} /> {t("quoteOnly")}</label>
              )}
              <label>{isService ? t("deliveryCost") : t("partnerCost")}<input type="number" min="0" step="0.01" value={form.costUsd} onChange={(e) => set("costUsd", e.target.value)} /></label>
              <div className="segmented" role="radiogroup" aria-label={t("howToPrice")}>
                <button type="button" aria-pressed={form.pricing === "margin"} onClick={() => set("pricing", "margin")}>{t("marginOnCost")}</button>
                <button type="button" aria-pressed={form.pricing === "fixed"} onClick={() => set("pricing", "fixed")}>{t("fixedPrice")}</button>
              </div>
              {form.pricing === "margin"
                ? <label>{t("marginPercent")}<input type="number" min="0" max="300" step="0.5" value={form.marginPercent} onChange={(e) => set("marginPercent", e.target.value)} /></label>
                : <label>{t("customerPriceUsd")}<input type="number" min="0.01" step="0.01" value={form.fixedPrice} onChange={(e) => set("fixedPrice", e.target.value)} /></label>}
              <BelowCostApproval priceUsd={price} costUsd={cost} isPlatformAdmin={isPlatformAdmin} value={belowCost} onChange={setBelowCost} />
              <dl className="money">
                <div><dt>{t("customerPrice")}</dt><dd><strong>{format.usd(price)}</strong></dd></div>
                <div><dt>{t("profit")}</dt><dd>{format.usd(price - cost)}</dd></div>
                <div><dt>{t("realMargin")}</dt><dd className={margin !== null && margin < 0 ? "bad" : ""}>{margin === null ? "—" : t("percent", { value: margin })}</dd></div>
              </dl>
              </>
              )}
            </fieldset>

            <fieldset>
              <legend>{t("publication")}</legend>
              <label className="check"><input type="checkbox" checked={form.isPublished} onChange={(e) => set("isPublished", e.target.checked)} /> {t("published")}</label>
              <div className="segmented" role="radiogroup" aria-label={t("whoSees")}>
                <button type="button" aria-pressed={form.publishToAll} onClick={() => set("publishToAll", true)}>{t("allCustomers")}</button>
                <button type="button" aria-pressed={!form.publishToAll} onClick={() => set("publishToAll", false)}>{t("selectedCustomers")}</button>
              </div>
              {!form.publishToAll && <AudiencePicker audience={audience} onChange={setAudience} />}
            </fieldset>

            {error && <p className="alert" role="alert">{error}</p>}
            <div className="actions">
              <button type="submit" className="primary" disabled={busy || form.name.trim().length < 2 || (percentPricing ? !(Number(form.percent) > 0 && Number(form.percent) <= 100) : !belowCostReady(price, cost, belowCost))}>{busy ? t("saving") : t("save")}</button>
              <button type="button" onClick={onClose}>{t("cancel")}</button>
            </div>

            {!percentPricing && <CustomerPrices item={item} cost={cost} />}
          </form>

          <aside className="preview" aria-label={t("preview")}>
            <p className="eyebrow">{t("previewTitle")}</p>
            <PlanCard
              data={{ name: form.name || t("namePlaceholder"), description: form.description || null, kind: item.kind, termDuration: item.termDuration,
                billingCycle: item.billingCycle, priceUsd: price, badge: form.badge || null, bestFor: form.bestFor || null, highlights, isFeatured: form.isFeatured,
                isQuoteOnly: isService && !percentPricing && form.isQuoteOnly,
                percentOfStatement: percentPricing ? Number(form.percent) || 0 : null, percentBase: percentPricing ? form.serviceLine : null }}
              categoryName={category?.name}
              tone={tone}
              variant={category?.group === "AddOn" ? "addon" : form.isFeatured ? "featured" : "plan"}
            >
              <button className={category?.group === "AddOn" ? "outline" : "primary"} disabled>{category?.group === "AddOn" ? card("addToPlan") : card("add")}</button>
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
  const errorMessage = useErrorMessage();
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
  const t = useTranslations("itemEditor");
  return (
    <div className="stack">
      <div className="chips">
        {audience.length === 0 && <span className="muted small">{t("noAudience")}</span>}
        {audience.map((a) => (
          <span key={a.organizationId} className="chip selected">
            {a.name} <button type="button" className="link" aria-label={t("removeName", { name: a.name })} onClick={() => onChange(audience.filter((x) => x.organizationId !== a.organizationId))}>×</button>
          </span>
        ))}
      </div>
      <div className="actions">
        <label>{t("searchCustomer")}<input value={s.term} onChange={(e) => s.setTerm(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void s.find(); } }} placeholder={t("customerName")} /></label>
        <button type="button" onClick={s.find} disabled={s.term.trim().length < 2}>{t("search")}</button>
      </div>
      {s.error && <p className="alert small">{s.error}</p>}
      {s.results && (
        <div className="chips">
          {s.results.length === 0 && <span className="muted small">{t("noResults")}</span>}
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
  const t = useTranslations("itemEditor");
  const format = useFormat();
  const errorMessage = useErrorMessage();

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
      <legend>{t("customerPrices")}</legend>
      <p className="muted small">{t("customerPricesHint")}</p>
      {prices.data?.length === 0 && <p className="muted small">{t("noCustomerPrices")}</p>}
      {prices.data && prices.data.length > 0 && (
        <ul className="plain">
          {prices.data.map((p) => (
            <li key={p.organizationId} className="cart-line">
              <span><strong>{p.organizationName}</strong><br /><span className="muted small">{p.fixedUnitPriceUsd !== null ? t("fixedPrice") : t("marginValue", { value: p.marginPercent ?? 0 })}</span></span>
              <span className="cart-line-end">
                <strong>{format.usd(p.price.unitPriceUsd)}</strong>
                <button type="button" className="link" onClick={() => run(() => api.deleteCustomerPrice(p.organizationId, item.id))}>{t("remove")}</button>
              </span>
            </li>
          ))}
        </ul>
      )}
      {!org ? (
        <>
          <div className="actions">
            <label>{t("customer")}<input value={s.term} onChange={(e) => s.setTerm(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void s.find(); } }} placeholder={t("searchCustomer")} /></label>
            <button type="button" onClick={s.find} disabled={s.term.trim().length < 2}>{t("search")}</button>
          </div>
          {s.results && <div className="chips">{s.results.map((o) => <button type="button" key={o.id} className="chip" onClick={() => setOrg(o)}>{o.name}</button>)}</div>}
        </>
      ) : (
        <div className="actions">
          <span className="chip selected">{org.name} <button type="button" className="link" onClick={() => setOrg(null)} aria-label={t("changeCustomer")}>×</button></span>
          <select value={mode} onChange={(e) => setMode(e.target.value as "margin" | "fixed")} aria-label={t("priceType")}>
            <option value="margin">{t("marginOption")}</option>
            <option value="fixed">{t("fixedOption")}</option>
          </select>
          <input type="number" min="0" step="0.01" value={value} onChange={(e) => setValue(e.target.value)} aria-label={t("value")} className="w-28" />
          {value !== "" && <span className="muted small">= {format.usd(listPrice(cost, Number(value), mode === "fixed" ? Number(value) : null))}</span>}
          <BelowCostApproval priceUsd={candidate} costUsd={cost} isPlatformAdmin={isPlatformAdmin} value={belowCost} onChange={setBelowCost} />
          <button type="button" disabled={value === "" || !belowCostReady(candidate, cost, belowCost)} onClick={() => run(async () => {
            const approval = { allowBelowCost: belowCost.allow, justification: belowCost.allow ? belowCost.justification.trim() : null };
            await api.setCustomerPrice(org.id, item.id, mode === "margin"
              ? { marginPercent: Number(value), fixedUnitPriceUsd: null, ...approval }
              : { marginPercent: null, fixedUnitPriceUsd: Number(value), ...approval });
            setOrg(null); setValue(""); setBelowCost(noBelowCost);
          })}>{t("apply")}</button>
        </div>
      )}
      {error && <p className="alert small">{error}</p>}
    </fieldset>
  );
}
