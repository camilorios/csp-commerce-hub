"use client";

import Link from "next/link";
import { UseCaseIcon } from "./UseCaseIcon";
import { useState } from "react";
import { QuoteButton } from "../QuoteButton";
import { formatUsd } from "../../lib/format";
import { useAddToCart } from "../../lib/queries";
import type { CatalogItem, UseCase, UseCaseItem } from "../../lib/types";
import { quoteDetails, resolveItem, tierFor } from "../../lib/useCases";
import { errorMessage } from "../../lib/useLoader";

export function UseCaseDetail({ useCase, items, loading }: { useCase: UseCase; items: CatalogItem[]; loading: boolean }) {
  const [users, setUsers] = useState(50);
  const [toast, setToast] = useState<{ ok: boolean; text: string } | null>(null);
  const tier = tierFor(useCase, users);
  const multiTier = useCase.tiers.length > 1;

  return (
    <section className="usecase-detail">
      <Link href="/portal/solutions">← Todos los casos de uso</Link>
      <div className="usecase-head">
        <span className="usecase-icon big" aria-hidden="true"><UseCaseIcon id={useCase.slug} size={36} /></span>
        <div>
          <h2>{useCase.title}</h2>
          <p className="muted">{useCase.summary}</p>
        </div>
      </div>

      <div className="usecase-layout">
        <div className="stack">
          <div className="card">
            <h3>¿Cuántos usuarios tiene tu empresa?</h3>
            <div className="actions">
              <input type="range" min="1" max="1000" value={users} onChange={(e) => setUsers(Number(e.target.value))} aria-label="Usuarios" className="grow" />
              <input type="number" min="1" value={users} onChange={(e) => setUsers(Math.max(1, Number(e.target.value) || 1))} aria-label="Número de usuarios" className="w-24" />
            </div>
            {multiTier && (
              <div className="segmented" role="group" aria-label="Tamaño">
                {useCase.tiers.map((t) => (
                  <button key={t.id} type="button" aria-pressed={t === tier} onClick={() => setUsers(t.minUsers === 1 ? Math.min(users, t.maxUsers ?? users) : Math.max(users, t.minUsers))}>{t.label}</button>
                ))}
              </div>
            )}
          </div>

          <div aria-live="polite">{toast && <p className={toast.ok ? "notice" : "alert"}>{toast.text} {toast.ok && <Link href="/portal/cart">Ver carrito →</Link>}</p>}</div>

          <h3>Licencia base {tier.base.length > 1 && <span className="muted small">(elige una)</span>}</h3>
          <div className="rec-list">
            {tier.base.map((l, i) => <Recommendation key={l.id} license={l} items={items} loading={loading} users={users} primary={i === 0} onResult={setToast} />)}
          </div>
          {tier.addOns.length > 0 && (
            <>
              <h3>Complementos recomendados</h3>
              <div className="rec-list">
                {tier.addOns.map((l) => <Recommendation key={l.id} license={l} items={items} loading={loading} users={users} onResult={setToast} />)}
              </div>
            </>
          )}
        </div>

        <aside className="card usecase-aside">
          <h3>Lo que obtienes</h3>
          <ul className="highlights">{useCase.outcomes.map((o) => <li key={o}>{o}</li>)}</ul>
          <h3>Servicio profesional</h3>
          <p className="muted small">{useCase.service}</p>
          <QuoteButton
            key={`${useCase.slug}-${tier.id}`}
            subject={`Implementación: ${useCase.title}`}
            source={`use-case:${useCase.slug}`}
            users={users}
            details={quoteDetails(useCase, tier, users, "")}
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

  async function add() {
    if (!item) return;
    try {
      await addToCart.mutateAsync({ itemId: item.id, quantity });
      onResult({ ok: true, text: `Agregaste ${quantity} × ${item.name} al carrito.` });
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
            <span><strong>{formatUsd(item.price.unitPriceUsd)}</strong> <span className="muted small">por usuario / mes</span></span>
            <span className="muted small">{quantity} × = {formatUsd(item.price.unitPriceUsd * quantity)} / mes</span>
            <button className={primary ? "primary" : ""} disabled={busy} onClick={add}>{busy ? "Agregando…" : `Agregar ${quantity}`}</button>
          </>
        ) : (
          <span className="muted small">{loading ? "Buscando precio…" : "No está en tu catálogo: inclúyelo en la cotización."}</span>
        )}
      </div>
    </article>
  );
}
