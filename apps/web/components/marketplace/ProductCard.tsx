"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { isPercentPlan } from "../../lib/managedServices";
import { toneFor } from "../../lib/marketplace";
import { useAddToCart } from "../../lib/queries";
import type { Category } from "../../lib/types";
import { useErrorMessage, useLabels } from "../../lib/i18n";
import { savingsPercent, type ProductGroup } from "../../lib/variants";
import { PlanCard } from "../PlanCard";
import { QuoteButton } from "../QuoteButton";
import { QuantityInput } from "../ui/QuantityInput";
import { useToast } from "../ui/Toast";

/**
 * One product with its variants in a single card (Diagnóstico UX-02): a term selector shows each option's saving,
 * the title opens the product detail and "Comparar" adds it to the comparison (UX-03).
 */
export function ProductCard({ group, cats, variant, comparing, onCompare }: {
  group: ProductGroup; cats: Category[]; variant: "plan" | "featured" | "addon"; comparing?: boolean; onCompare?: () => void;
}) {
  const [selectedSku, setSelectedSku] = useState(group.primary.sku);
  const item = group.variants.find((v) => v.sku === selectedSku) ?? group.primary;
  const [qty, setQty] = useState<number | null>(item.minQuantity);
  const addToCart = useAddToCart();
  const toast = useToast();
  const index = cats.findIndex((c) => c.id === item.categoryId);
  const category = cats[index];
  const t = useTranslations("productCard");
  const lines = useTranslations("managed.line");
  const labels = useLabels();
  const errorMessage = useErrorMessage();
  const percentPlan = isPercentPlan(item);

  async function add() {
    if (qty === null) return;
    try {
      await addToCart.mutateAsync({ itemId: item.id, quantity: percentPlan ? 1 : qty });
      const text = percentPlan
        ? t("planAdded", { name: item.name, line: lines(item.serviceLine ?? "Microsoft365") })
        : t("added", { quantity: qty, name: item.name, variant: labels.variant(item).toLowerCase() });
      toast({ ok: true, text, action: { href: "/portal/cart", label: t("viewCart") } });
    } catch (e) {
      toast({ ok: false, text: errorMessage(e) });
    }
  }

  const selector = group.variants.length > 1 && (
    <label className="variant-select">
      <span className="sr-only">{t("termAndBilling")}</span>
      <select value={item.sku} onChange={(e) => setSelectedSku(e.target.value)}>
        {group.variants.map((v) => {
          const saving = savingsPercent(v, group);
          return <option key={v.sku} value={v.sku}>{labels.variant(v)}{saving ? t("saving", { percent: saving }) : ""}</option>;
        })}
      </select>
    </label>
  );

  return (
    <PlanCard
      data={{ ...item, priceUsd: item.price?.unitPriceUsd ?? null }}
      categoryName={category?.name}
      tone={toneFor(category?.slug, index)}
      variant={variant}
      href={`/portal/catalog/${encodeURIComponent(item.sku)}`}
      extra={selector}
    >
      {item.isQuoteOnly ? (
        <QuoteButton subject={t("quoteSubject", { name: item.name })} source={`catalog:${item.sku}`} label={t("requestQuote")} />
      ) : percentPlan ? (
        // MANAGED-01: one plan per service line, bought once (no quantity); the amount comes in the statement of account.
        <div className="buy">
          <button className="primary" disabled={addToCart.isPending} onClick={add}>{addToCart.isPending ? t("adding") : t("addPlan")}</button>
        </div>
      ) : (
        <div className="buy">
          <QuantityInput value={qty ?? item.minQuantity} min={item.minQuantity} max={item.maxQuantity} label={t("quantityOf", { name: item.name })} onChange={setQty} />
          <button className={variant === "addon" ? "outline" : "primary"} disabled={addToCart.isPending || qty === null} onClick={add}>
            {addToCart.isPending ? t("adding") : variant === "addon" ? t("addToPlan") : t("add")}
          </button>
        </div>
      )}
      {onCompare && variant !== "addon" && !percentPlan && (
        <label className="check compare-check">
          <input type="checkbox" checked={!!comparing} onChange={onCompare} /> {t("compare")}
        </label>
      )}
    </PlanCard>
  );
}
