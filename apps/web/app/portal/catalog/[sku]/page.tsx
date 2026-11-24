"use client";

import { useTranslations } from "next-intl";
import { ArrowLeft } from "lucide-react";
import Link from "next/link";
import { useParams } from "next/navigation";
import { useId, useState } from "react";
import { QuoteButton } from "../../../../components/QuoteButton";
import { PercentPrice } from "../../../../components/PlanCard";
import { SummaryAside } from "../../../../components/ui/SummaryAside";
import { QuantityInput } from "../../../../components/ui/QuantityInput";
import { useToast } from "../../../../components/ui/Toast";
import { useErrorMessage, useFormat, useLabels } from "../../../../lib/i18n";
import { useAddToCart, useCatalog, useCategories } from "../../../../lib/queries";
import { useSession } from "../../../../lib/session";
import { isPercentPlan, percentText } from "../../../../lib/managedServices";
import { groupVariants, monthlyEquivalent, savingsPercent } from "../../../../lib/variants";
import styles from "../catalog.module.css";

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
  const summaryId = useId();
  const t = useTranslations("product");
  const common = useTranslations("common");
  const card = useTranslations("productCard");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();
  const lines = useTranslations("managed.line");
  const managed = useTranslations("managed");

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;
  if (catalog.loading) return <div className="skeleton skeleton-title" role="status" aria-label={common("loadingShort")} />;
  const items = catalog.data ?? [];
  const current = items.find((i) => i.sku === decodeURIComponent(sku));
  if (!current) {
    return <p className="alert" role="alert">{t("unavailable")} <Link href="/portal/catalog">{t("backToMarketplace")}</Link></p>;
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
      toast({ ok: true, text: t("added", { quantity, name: item.name }), action: { href: "/portal/cart", label: card("viewCart") } });
    } catch (e) {
      toast({ ok: false, text: errorMessage(e) });
    }
  }

  // MANAGED-01: a managed-services plan is a percentage of the monthly statement of one service line, bought once.
  if (isPercentPlan(item) && item.serviceLine) {
    const line = item.serviceLine;
    const base = item.percentBase ?? line;
    return (
      <article className="product-detail">
        <Link href="/portal/catalog" className="back-link"><ArrowLeft size={16} aria-hidden="true" /> {t("marketplace")}</Link>
        <div className="product-detail-grid">
          <div>
            <p className="eyebrow">{managed("eyebrow", { line: lines(line) })}</p>
            <h1>{item.name}</h1>
            {item.bestFor && <p className="lead">{t("bestFor", { value: item.bestFor })}</p>}
            {item.description && <p>{item.description}</p>}
            {item.highlights.length > 0 && (
              <>
                <h2>{t("includes")}</h2>
                <ul className="highlights">{item.highlights.map((h) => <li key={h}>{h}</li>)}</ul>
              </>
            )}
            <h2>{managed("howTitle")}</h2>
            <ul className="terms-list">
              <li>{managed("howPercent", { percent: percentText(item.percentOfStatement!), line: lines(base) })}</li>
              <li>{managed("howFrequency")}</li>
              <li>{managed("howOnePerLine", { line: lines(line) })}</li>
            </ul>
          </div>
          <aside className="card buy-box">
            <PercentPrice percent={item.percentOfStatement!} line={base} />
            <p className="muted small">{managed("calculated")}</p>
            <button className="primary block" disabled={addToCart.isPending} onClick={async () => {
              try {
                await addToCart.mutateAsync({ itemId: item.id, quantity: 1 });
                toast({ ok: true, text: card("planAdded", { name: item.name, line: lines(line) }), action: { href: "/portal/cart", label: card("viewCart") } });
              } catch (e) {
                toast({ ok: false, text: errorMessage(e) });
              }
            }}>
              {addToCart.isPending ? card("adding") : t("addToCart")}
            </button>
          </aside>
        </div>
      </article>
    );
  }

  return (
    <article className="product-detail">
      <Link href="/portal/catalog" className="back-link"><ArrowLeft size={16} aria-hidden="true" /> {t("marketplace")}</Link>
      <div className="product-detail-grid">
        <div>
          {category && <p className="eyebrow">{category.name}</p>}
          <h1>{item.name}</h1>
          {item.bestFor && <p className="lead">{t("bestFor", { value: item.bestFor })}</p>}
          {item.description && <p>{item.description}</p>}
          {item.highlights.length > 0 && (
            <>
              <h2>{t("includes")}</h2>
              <ul className="highlights">{item.highlights.map((h) => <li key={h}>{h}</li>)}</ul>
            </>
          )}

          <h2>{t("termsAndBilling")}</h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th scope="col">{t("option")}</th><th scope="col" className="num">{t("price")}</th><th scope="col" className="num">{t("perMonth")}</th><th scope="col">{t("saving")}</th></tr></thead>
              <tbody>
                {group.variants.map((v) => {
                  const saving = savingsPercent(v, group);
                  const perMonth = monthlyEquivalent(v);
                  return (
                    <tr key={v.sku} aria-current={v.sku === item.sku ? "true" : undefined}>
                      <td><button className="link" onClick={() => setSelectedSku(v.sku)}>{labels.variant(v)}</button></td>
                      <td className="num">{v.price ? `${format.usd(v.price.unitPriceUsd)} ${labels.priceUnit(v)}` : "—"}</td>
                      <td className="num">{perMonth !== null ? format.usd(perMonth) : "—"}</td>
                      <td>{saving ? <span className="badge ok">{t("saves", { percent: saving })}</span> : ""}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>

          <h2>{t("ncTitle")}</h2>
          <ul className="terms-list">
            {(["monthly", "longTerm", "window", "increases"] as const).map((k) => (
              <li key={k}>{t.rich(`nce.${k}`, { strong: (chunks) => <strong>{chunks}</strong> })}</li>
            ))}
          </ul>

          {addOns.length > 0 && (
            <>
              <h2>{t("compatibleAddOns")}</h2>
              <ul className="addon-links">
                {addOns.map((g) => (
                  <li key={g.key}><Link href={`/portal/catalog/${encodeURIComponent(g.primary.sku)}`}>{g.primary.name}</Link>{g.primary.price && <span className="muted small"> {t("fromPerMonth", { price: format.usd(monthlyEquivalent(g.primary) ?? g.primary.price.unitPriceUsd) })}</span>}</li>
                ))}
              </ul>
            </>
          )}

          <h2>{t("faqTitle")}</h2>
          {(["activation", "combine", "billing"] as const).map((k) => (
            <details key={k} className="faq"><summary>{t(`faq.${k}.question`)}</summary><p>{t(`faq.${k}.answer`)}</p></details>
          ))}
        </div>

        {/* CSPHUB-UI-13: fixed summary with price, NCE term, billing and total, next to the product sheet. */}
        <SummaryAside
          title={t("summaryTitle")}
          labelId={summaryId}
          rows={[
            { label: t("summaryPrice"), value: item.isQuoteOnly ? t("summaryQuote") : item.price ? `${format.usd(item.price.unitPriceUsd)} ${labels.priceUnit(item)}` : "—" },
            { label: t("summaryTerm"), value: labels.commitment(item.termDuration) },
            { label: t("summaryBilling"), value: item.billingCycle ? labels.cycle(item.billingCycle) || item.billingCycle : "—" },
          ]}
          total={item.price && !item.isQuoteOnly ? { label: t("summaryTotal"), value: `${format.usd(item.price.unitPriceUsd * quantity)} ${labels.perPeriod(item.billingCycle)}` } : undefined}
          actions={item.isQuoteOnly
            ? <QuoteButton subject={card("quoteSubject", { name: item.name })} source={`catalog:${item.sku}`} label={card("requestQuote")} />
            : <button className="primary block" disabled={addToCart.isPending} onClick={add}>{addToCart.isPending ? card("adding") : t("addToCart")}</button>}
        >
          <div className={styles.buyFields} data-testid="sku-buy-box">
            <label>
              {card("termAndBilling")}
              <select value={item.sku} onChange={(e) => setSelectedSku(e.target.value)}>
                {group.variants.map((v) => <option key={v.sku} value={v.sku}>{labels.variant(v)}</option>)}
              </select>
            </label>
            {!item.isQuoteOnly && (
              <QuantityInput value={quantity} min={item.minQuantity} max={item.maxQuantity} label={t("quantity")} onChange={setQty} />
            )}
          </div>
        </SummaryAside>
      </div>
    </article>
  );
}
