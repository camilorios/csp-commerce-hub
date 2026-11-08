"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { UseCaseIcon } from "./UseCaseIcon";
import { useState } from "react";
import { QuoteButton } from "../QuoteButton";
import { useAddToCart } from "../../lib/queries";
import type { CatalogItem, UseCase, UseCaseItem } from "../../lib/types";
import { quoteDetails, resolveItem, tierFor } from "../../lib/useCases";
import { useErrorMessage, useFormat } from "../../lib/i18n";

export function UseCaseDetail({ useCase, items, loading }: { useCase: UseCase; items: CatalogItem[]; loading: boolean }) {
  const [users, setUsers] = useState(50);
  const [toast, setToast] = useState<{ ok: boolean; text: string } | null>(null);
  const tier = tierFor(useCase, users);
  const multiTier = useCase.tiers.length > 1;
  const t = useTranslations("solutions");
  const card = useTranslations("productCard");

  return (
    <section className="usecase-detail">
      <Link href="/portal/solutions">{t("backToAll")}</Link>
      <div className="usecase-head">
        <span className="usecase-icon big" aria-hidden="true"><UseCaseIcon id={useCase.slug} size={36} /></span>
        <div>
          <h1>{useCase.title}</h1>
          <p className="muted">{useCase.summary}</p>
        </div>
      </div>

      <div className="usecase-layout">
        <div className="stack">
          <div className="card">
            <h2>{t("howManyUsers")}</h2>
            <div className="actions">
              <input type="range" min="1" max="1000" value={users} onChange={(e) => setUsers(Number(e.target.value))} aria-label={t("users")} className="grow" />
              <input type="number" min="1" value={users} onChange={(e) => setUsers(Math.max(1, Number(e.target.value) || 1))} aria-label={t("userCount")} className="w-24" />
            </div>
            {multiTier && (
              <div className="segmented" role="group" aria-label={t("size")}>
                {useCase.tiers.map((option) => (
                  <button key={option.id} type="button" aria-pressed={option === tier} onClick={() => setUsers(option.minUsers === 1 ? Math.min(users, option.maxUsers ?? users) : Math.max(users, option.minUsers))}>{option.label}</button>
                ))}
              </div>
            )}
          </div>

          <div aria-live="polite">{toast && <p className={toast.ok ? "notice" : "alert"}>{toast.text} {toast.ok && <Link href="/portal/cart">{card("viewCart")}</Link>}</p>}</div>

          <h2>{t("baseLicense")} {tier.base.length > 1 && <span className="muted small">{t("pickOne")}</span>}</h2>
          <div className="rec-list">
            {tier.base.map((l, i) => <Recommendation key={l.id} license={l} items={items} loading={loading} users={users} primary={i === 0} onResult={setToast} />)}
          </div>
          {tier.addOns.length > 0 && (
            <>
              <h2>{t("recommendedAddOns")}</h2>
              <div className="rec-list">
                {tier.addOns.map((l) => <Recommendation key={l.id} license={l} items={items} loading={loading} users={users} onResult={setToast} />)}
              </div>
            </>
          )}
        </div>

        <aside className="card usecase-aside">
          <h2>{t("whatYouGet")}</h2>
          <ul className="highlights">{useCase.outcomes.map((o) => <li key={o}>{o}</li>)}</ul>
          <h2>{t("professionalService")}</h2>
          <p className="muted small">{useCase.service}</p>
          <QuoteButton
            key={`${useCase.slug}-${tier.id}`}
            subject={t("quoteSubject", { title: useCase.title })}
            source={`use-case:${useCase.slug}`}
            users={users}
            details={quoteDetails(useCase, tier, users, "", (key, values) => t(`quoteDetails.${key}`, values))}
          />
        </aside>
      </div>
    </section>
  );
}

function Recommendation({ license, items, loading, users, primary = false, onResult }: {
  license: UseCaseItem; items: CatalogItem[]; loading: boolean; users: number; primary?: boolean; onResult: (t: { ok: boolean; text: string }) => void;
}) {
  const addToCart = useAddToCart();
  const busy = addToCart.isPending;
  // Matched by catalog ID (the API resolves catalog item or Partner Center SKU), never by name (Diagnóstico 4.4).
  const item = resolveItem(items, license);
  const quantity = item ? Math.min(item.maxQuantity, Math.max(item.minQuantity, users)) : users;
  const t = useTranslations("solutions");
  const card = useTranslations("productCard");
  const format = useFormat();
  const errorMessage = useErrorMessage();

  async function add() {
    if (!item) return;
    try {
      await addToCart.mutateAsync({ itemId: item.id, quantity });
      onResult({ ok: true, text: t("added", { quantity, name: item.name }) });
    } catch (e) {
      onResult({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <article className={`rec ${primary ? "primary-rec" : ""}`}>
      <div>
        <strong>{license.licenseName}</strong>
        <p className="muted small">{license.why}</p>
      </div>
      <div className="rec-buy">
        {item?.price ? (
          <>
            <span><strong>{format.usd(item.price.unitPriceUsd)}</strong> <span className="muted small">{t("perUserMonth")}</span></span>
            <span className="muted small">{t("totalPerMonth", { quantity, total: format.usd(item.price.unitPriceUsd * quantity) })}</span>
            <button className={primary ? "primary" : ""} disabled={busy} onClick={add}>{busy ? card("adding") : t("addQuantity", { quantity })}</button>
          </>
        ) : (
          <span className="muted small">{loading ? t("findingPrice") : t("notInCatalog")}</span>
        )}
      </div>
    </article>
  );
}
