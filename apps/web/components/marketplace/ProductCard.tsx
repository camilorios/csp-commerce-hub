"use client";

import { useState } from "react";
import { toneFor } from "../../lib/marketplace";
import { useAddToCart } from "../../lib/queries";
import type { Category } from "../../lib/types";
import { errorMessage } from "../../lib/useLoader";
import { savingsPercent, variantLabel, type ProductGroup } from "../../lib/variants";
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

  async function add() {
    if (qty === null) return;
    try {
      await addToCart.mutateAsync({ itemId: item.id, quantity: qty });
      toast({ ok: true, text: `Agregaste ${qty} × ${item.name} (${variantLabel(item).toLowerCase()}) al carrito.`, action: { href: "/portal/cart", label: "Ver carrito →" } });
    } catch (e) {
      toast({ ok: false, text: errorMessage(e) });
    }
  }

  const selector = group.variants.length > 1 && (
    <label className="variant-select">
      <span className="sr-only">Plazo y facturación</span>
      <select value={item.sku} onChange={(e) => setSelectedSku(e.target.value)}>
        {group.variants.map((v) => {
          const saving = savingsPercent(v, group);
          return <option key={v.sku} value={v.sku}>{variantLabel(v)}{saving ? ` — ahorra ${saving} %` : ""}</option>;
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
        <QuoteButton subject={`Cotización: ${item.name}`} source={`catalog:${item.sku}`} label="Solicitar cotización →" />
      ) : (
        <div className="buy">
          <QuantityInput value={qty ?? item.minQuantity} min={item.minQuantity} max={item.maxQuantity} label={`Cantidad de ${item.name}`} onChange={setQty} />
          <button className={variant === "addon" ? "outline" : "primary"} disabled={addToCart.isPending || qty === null} onClick={add}>
            {addToCart.isPending ? "Agregando…" : variant === "addon" ? "Agregar al plan →" : "Agregar"}
          </button>
        </div>
      )}
      {onCompare && variant !== "addon" && (
        <label className="check compare-check">
          <input type="checkbox" checked={!!comparing} onChange={onCompare} /> Comparar
        </label>
      )}
    </PlanCard>
  );
}
