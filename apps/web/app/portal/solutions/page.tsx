"use client";

import Link from "next/link";
import { useState } from "react";
import { notifyCartChanged } from "../../../components/AppShell";
import { QuoteButton } from "../../../components/QuoteButton";
import { ensureDraft } from "../../../lib/api";
import { formatUsd } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import type { CatalogItem } from "../../../lib/types";
import { matchLicense, quoteDetails, tierFor, useCases, type LicenseRef, type UseCase } from "../../../lib/useCases";
import { errorMessage, useLoader } from "../../../lib/useLoader";

export default function SolutionsPage() {
  const { api, organizationId } = useSession();
  const items = useLoader(organizationId ? () => api.allCatalog(organizationId) : null, [api, organizationId]);
  const [selected, setSelected] = useState<UseCase | null>(null);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Soluciones por caso de uso</h1>
          <p className="muted">Elige lo que quieres lograr y te decimos qué licencias necesitas según el tamaño de tu empresa. Si quieres ayuda para implementarlo, solicita una cotización de servicios profesionales.</p>
        </div>
      </div>

      {!selected ? (
        <div className="usecase-grid">
          {useCases.map((u) => (
            <button key={u.id} className="usecase-card" onClick={() => setSelected(u)}>
              <span className="usecase-icon" aria-hidden="true">{u.icon}</span>
              <strong>{u.title}</strong>
              <span className="muted small">{u.summary}</span>
              <span className="link-text">Ver recomendación →</span>
            </button>
          ))}
        </div>
      ) : (
        <UseCaseDetail useCase={selected} items={items.data ?? []} loading={items.loading} onBack={() => setSelected(null)} />
      )}
      {items.error && <p className="alert" role="alert">{items.error}</p>}
    </>
  );
}

function UseCaseDetail({ useCase, items, loading, onBack }: { useCase: UseCase; items: CatalogItem[]; loading: boolean; onBack: () => void }) {
  const [users, setUsers] = useState(50);
  const [toast, setToast] = useState<{ ok: boolean; text: string } | null>(null);
  const tier = tierFor(useCase, users);
  const multiTier = useCase.tiers.length > 1;

  return (
    <section className="usecase-detail">
      <button className="link" onClick={onBack}>← Todos los casos de uso</button>
      <div className="usecase-head">
        <span className="usecase-icon big" aria-hidden="true">{useCase.icon}</span>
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
              <input type="range" min="1" max="1000" value={users} onChange={(e) => setUsers(Number(e.target.value))} aria-label="Usuarios" style={{ flex: 1 }} />
              <input type="number" min="1" value={users} onChange={(e) => setUsers(Math.max(1, Number(e.target.value) || 1))} aria-label="Número de usuarios" style={{ width: "6rem" }} />
            </div>
            {multiTier && (
              <div className="segmented" role="group" aria-label="Tamaño">
                {useCase.tiers.map((t) => (
                  <button key={t.label} type="button" aria-pressed={t === tier} onClick={() => setUsers(t.minUsers === 1 ? Math.min(users, t.maxUsers ?? users) : Math.max(users, t.minUsers))}>{t.label}</button>
                ))}
              </div>
            )}
          </div>

          <div aria-live="polite">{toast && <p className={toast.ok ? "notice" : "alert"}>{toast.text} {toast.ok && <Link href="/portal/cart">Ver carrito →</Link>}</p>}</div>

          <h3>Licencia base {tier.base.length > 1 && <span className="muted small">(elige una)</span>}</h3>
          <div className="rec-list">
            {tier.base.map((l, i) => <Recommendation key={l.name} license={l} items={items} loading={loading} users={users} primary={i === 0} onResult={setToast} />)}
          </div>
          {tier.addOns.length > 0 && (
            <>
              <h3>Complementos recomendados</h3>
              <div className="rec-list">
                {tier.addOns.map((l) => <Recommendation key={l.name} license={l} items={items} loading={loading} users={users} onResult={setToast} />)}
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
            key={`${useCase.id}-${tier.label}`}
            subject={`Implementación: ${useCase.title}`}
            source={`use-case:${useCase.id}`}
            users={users}
            details={quoteDetails(useCase, tier, users, "")}
          />
        </aside>
      </div>
    </section>
  );
}

function Recommendation({ license, items, loading, users, primary = false, onResult }: {
  license: LicenseRef; items: CatalogItem[]; loading: boolean; users: number; primary?: boolean; onResult: (t: { ok: boolean; text: string }) => void;
}) {
  const { api, organizationId } = useSession();
  const [busy, setBusy] = useState(false);
  const item = matchLicense(items, license.name);
  const quantity = item ? Math.min(item.maxQuantity, Math.max(item.minQuantity, users)) : users;

  async function add() {
    if (!item) return;
    setBusy(true);
    try {
      const draft = await ensureDraft(api, organizationId!);
      await api.addItem(draft, item.id, quantity);
      notifyCartChanged();
      onResult({ ok: true, text: `Agregaste ${quantity} × ${item.name} al carrito.` });
    } catch (e) {
      onResult({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <article className={`rec ${primary ? "primary-rec" : ""}`}>
      <div>
        <strong>{license.name}</strong>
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
