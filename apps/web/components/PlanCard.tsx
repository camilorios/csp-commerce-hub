"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import type { ReactNode } from "react";
import { useLabels } from "../lib/i18n";
import { splitPrice } from "../lib/marketplace";
import type { CatalogItemKind, Merchandising } from "../lib/types";

export interface PlanCardData extends Merchandising {
  name: string;
  description: string | null;
  kind: CatalogItemKind;
  termDuration: string | null;
  billingCycle: string | null;
  priceUsd: number | null;
}

export function Price({ usd, unit, quoteOnly = false }: { usd: number | null; unit: string; quoteOnly?: boolean }) {
  const t = useTranslations("price");
  if (quoteOnly) return <p className="plan-price"><strong>{t("custom")}</strong><span className="muted small">{t("perProject")}</span></p>;
  if (usd === null) return <p className="plan-price muted">{t("onRequest")}</p>;
  if (usd === 0) return <p className="plan-price"><span className="free">{t("free")}</span></p>;
  const { whole, cents } = splitPrice(usd);
  return (
    <p className="plan-price">
      <span className="sr-only">{t("spoken", { amount: usd.toFixed(2), unit })}</span>
      <span aria-hidden="true"><sup>$</sup><strong>{whole}</strong>{cents && <sup>{cents}</sup>}</span>
      <span className="muted small">{unit}</span>
    </p>
  );
}

/**
 * Marketplace card used both by customers and by the partner's catalog editor preview, so what the partner
 * edits is exactly what customers see. Variants: "plan" (standard), "featured" (most popular row), "addon".
 */
export function PlanCard({ data, categoryName, tone, variant = "plan", href, extra, children }: {
  data: PlanCardData; categoryName?: string; tone: string; variant?: "plan" | "featured" | "addon"; href?: string;
  /** Rendered between the price and the actions, e.g. the term selector. */
  extra?: ReactNode; children?: ReactNode;
}) {
  const t = useTranslations("price");
  const labels = useLabels();
  const unit = data.kind === "ManagedService" ? t("perUserMonth") : labels.priceUnit(data);
  return (
    <article className={`plan-card ${variant} ${tone}`}>
      <div className="plan-tags">
        {variant === "addon" && <span className="tag">{t("addOn")}</span>}
        {categoryName && <span className="tag tone">{categoryName}</span>}
        {data.badge && <span className="ribbon">{data.badge}</span>}
      </div>
      <h3>{href ? <Link href={href} className="plan-link">{data.name}</Link> : data.name}</h3>
      {variant === "featured" && <Price usd={data.priceUsd} unit={unit} quoteOnly={data.isQuoteOnly} />}
      {(variant === "featured" || data.kind === "ManagedService") && data.bestFor && <p className="best-for"><span className="eyebrow">{t("bestFor")}</span>{data.bestFor}</p>}
      {variant !== "addon" && data.highlights.length > 0 && (
        <ul className="highlights">
          {data.highlights.slice(0, variant === "featured" || data.kind === "ManagedService" ? 10 : 3).map((h) => <li key={h}>{h}</li>)}
        </ul>
      )}
      {variant === "plan" && data.highlights.length === 0 && data.description && <p className="product-desc">{data.description}</p>}
      {data.kind !== "ManagedService" && <p className="muted small">{labels.commitment(data.termDuration)}</p>}
      <div className="plan-bottom">
        {variant !== "featured" && <Price usd={data.priceUsd} unit={unit} quoteOnly={data.isQuoteOnly} />}
        {extra}
        {children}
      </div>
    </article>
  );
}
