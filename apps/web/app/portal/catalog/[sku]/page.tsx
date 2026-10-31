"use client";

import { ArrowLeft } from "lucide-react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { useState } from "react";
import { QuoteButton } from "../../../../components/QuoteButton";
import { Price } from "../../../../components/PlanCard";
import { QuantityInput } from "../../../../components/ui/QuantityInput";
import { useToast } from "../../../../components/ui/Toast";
import { formatUsd } from "../../../../lib/format";
import { priceUnit } from "../../../../lib/marketplace";
import { useAddToCart, useCatalog, useCategories } from "../../../../lib/queries";
import { useSession } from "../../../../lib/session";
import { errorMessage } from "../../../../lib/useLoader";
import { groupVariants, monthlyEquivalent, savingsPercent, variantLabel } from "../../../../lib/variants";

/**
 * Product detail (Diagnóstico UX-01): full description and features, every term and billing option with its price and
 * saving, what NCE commitments mean, compatible add-ons and frequent questions.
 */
export default function ProductPage() {
  const { sku } = useParams<{ sku: string }>();
  const { organizationId } = useSession();
  const catalog = useCatalog();
  const categories = useCategories();
  const toast = useToast();
  const addToCart = useAddToCart();
  const [selectedSku, setSelectedSku] = useState(decodeURIComponent(sku));
  const [qty, setQty] = useState<number | null>(null);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;
  if (catalog.loading) return <div className="skeleton skeleton-title" role="status" aria-label="Cargando" />;
  const items = catalog.data ?? [];
  const current = items.find((i) => i.sku === decodeURIComponent(sku));
  if (!current) {
    return <p className="alert" role="alert">Este producto no está disponible para tu organización. <Link href="/portal/catalog">Volver al marketplace</Link></p>;
  }
  const group = groupVariants(items).find((g) => g.key === current.productKey)!;
  const item = group.variants.find((v) => v.sku === selectedSku) ?? current;
  const category = categories.data?.find((c) => c.id === item.categoryId);
  const addOnCategories = new Set((categories.data ?? []).filter((c) => c.group === "AddOn").map((c) => c.id));
  const addOns = category?.group === "AddOn" ? [] : groupVariants(items.filter((i) => addOnCategories.has(i.categoryId))).slice(0, 6);
  const quantity = qty ?? item.minQuantity;

  async function add() {
    try {
      await addToCart.mutateAsync({ itemId: item.id, quantity });
      toast({ ok: true, text: `Agregaste ${quantity} × ${item.name} al carrito.`, action: { href: "/portal/cart", label: "Ver carrito →" } });
    } catch (e) {
      toast({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <article className="product-detail">
      <Link href="/portal/catalog" className="back-link"><ArrowLeft size={16} aria-hidden="true" /> Marketplace</Link>
      <div className="product-detail-grid">
        <div>
          {category && <p className="eyebrow">{category.name}</p>}
          <h1>{item.name}</h1>
          {item.bestFor && <p className="lead">Ideal para: {item.bestFor}</p>}
          {item.description && <p>{item.description}</p>}
          {item.highlights.length > 0 && (
            <>
              <h2>Qué incluye</h2>
              <ul className="highlights">{item.highlights.map((h) => <li key={h}>{h}</li>)}</ul>
            </>
          )}

          <h2>Plazos y facturación</h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th scope="col">Opción</th><th scope="col" className="num">Precio</th><th scope="col" className="num">Por mes</th><th scope="col">Ahorro</th></tr></thead>
              <tbody>
                {group.variants.map((v) => {
                  const saving = savingsPercent(v, group);
                  const perMonth = monthlyEquivalent(v);
                  return (
                    <tr key={v.sku} aria-current={v.sku === item.sku ? "true" : undefined}>
                      <td><button className="link" onClick={() => setSelectedSku(v.sku)}>{variantLabel(v)}</button></td>
                      <td className="num">{v.price ? `${formatUsd(v.price.unitPriceUsd)} ${priceUnit(v)}` : "—"}</td>
                      <td className="num">{perMonth !== null ? formatUsd(perMonth) : "—"}</td>
                      <td>{saving ? <span className="badge ok">Ahorra {saving} %</span> : ""}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>

          <h2>Cómo funcionan los plazos (NCE)</h2>
          <ul className="terms-list">
            <li><strong>Mensual</strong>: sin compromiso largo; se renueva cada mes y cuesta más por licencia.</li>
            <li><strong>Anual o trienal</strong>: precio menor a cambio de mantener las licencias durante el plazo. Puedes pagar mes a mes o por adelantado.</li>
            <li><strong>Ventana de 7 días</strong>: tras comprar o renovar puedes reducir o cancelar con reembolso prorrateado durante 7 días. Después solo puedes aumentar licencias hasta el fin del plazo.</li>
            <li><strong>Aumentos</strong>: las licencias que agregues a mitad del plazo se cobran prorrateadas y vencen con la suscripción.</li>
          </ul>

          {addOns.length > 0 && (
            <>
              <h2>Complementos compatibles</h2>
              <ul className="addon-links">
                {addOns.map((g) => (
                  <li key={g.key}><Link href={`/portal/catalog/${encodeURIComponent(g.primary.sku)}`}>{g.primary.name}</Link>{g.primary.price && <span className="muted small"> desde {formatUsd(monthlyEquivalent(g.primary) ?? g.primary.price.unitPriceUsd)}/mes</span>}</li>
                ))}
              </ul>
            </>
          )}

          <h2>Preguntas frecuentes</h2>
          <details className="faq"><summary>¿Cuándo se activan las licencias?</summary><p>Cuando tu proveedor aprueba el pedido y se aprovisiona en Microsoft, normalmente en minutos.</p></details>
          <details className="faq"><summary>¿Puedo combinar planes?</summary><p>Sí. Puedes tener distintos planes para distintos usuarios y agregar complementos a cualquiera.</p></details>
          <details className="faq"><summary>¿Cómo me facturan?</summary><p>Recibes una factura mensual en USD con tus licencias y el consumo de Azure, en la sección Facturación.</p></details>
        </div>

        <aside className="card buy-box">
          <label>
            Plazo y facturación
            <select value={item.sku} onChange={(e) => setSelectedSku(e.target.value)}>
              {group.variants.map((v) => <option key={v.sku} value={v.sku}>{variantLabel(v)}</option>)}
            </select>
          </label>
          <Price usd={item.price?.unitPriceUsd ?? null} unit={priceUnit(item)} quoteOnly={item.isQuoteOnly} />
          {item.isQuoteOnly ? (
            <QuoteButton subject={`Cotización: ${item.name}`} source={`catalog:${item.sku}`} label="Solicitar cotización →" />
          ) : (
            <>
              <QuantityInput value={quantity} min={item.minQuantity} max={item.maxQuantity} label="Cantidad" onChange={setQty} />
              {item.price && qty !== null && <p className="muted small">Total: {formatUsd(item.price.unitPriceUsd * quantity)} {priceUnit(item).replace("por licencia ", "")}</p>}
              <button className="primary block" disabled={addToCart.isPending} onClick={add}>
                {addToCart.isPending ? "Agregando…" : "Agregar al carrito"}
              </button>
            </>
          )}
        </aside>
      </div>
    </article>
  );
}
