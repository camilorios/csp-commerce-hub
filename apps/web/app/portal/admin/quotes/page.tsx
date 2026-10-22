"use client";

import { useState } from "react";
import { formatDate } from "../../../../lib/format";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { QuoteRequest, QuoteStatus } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

const statusLabel: Record<QuoteStatus, string> = { New: "Nueva", InProgress: "En curso", Won: "Ganada", Lost: "Perdida" };
const statusTone: Record<QuoteStatus, string> = { New: "warn", InProgress: "", Won: "ok", Lost: "bad" };

export default function QuotesPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const [filter, setFilter] = useState<QuoteStatus | "all">("New");
  const quotes = useLoader(manager ? () => api.quoteInbox(filter === "all" ? undefined : filter) : null, [api, filter]);
  const [error, setError] = useState<string | null>(null);

  if (!manager) return <p className="alert" role="alert">Esta sección es solo para operadores del partner.</p>;

  async function setStatus(q: QuoteRequest, status: QuoteStatus) {
    setError(null);
    try {
      await api.setQuoteStatus(q.id, status);
      quotes.reload();
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <>
      <h1>Cotizaciones</h1>
      <p className="muted">Solicitudes de servicios profesionales que envían tus clientes desde <strong>Soluciones</strong> o desde planes a medida del marketplace.</p>
      <div className="segmented" role="group" aria-label="Estado">
        {(["New", "InProgress", "Won", "Lost", "all"] as const).map((s) => (
          <button key={s} aria-pressed={filter === s} onClick={() => setFilter(s)}>{s === "all" ? "Todas" : statusLabel[s]}</button>
        ))}
      </div>
      {error && <p className="alert" role="alert">{error}</p>}
      {quotes.error && <p className="alert" role="alert">{quotes.error}</p>}
      {quotes.loading && <p className="muted" role="status">Cargando…</p>}
      {quotes.data?.length === 0 && <div className="empty card"><p className="muted">No hay solicitudes en este estado.</p></div>}
      <div className="stack">
        {quotes.data?.map((q) => (
          <article key={q.id} className="card quote-card">
            <div className="sub-head">
              <div>
                <h3>{q.subject}</h3>
                <p className="muted small">{q.organizationName} · {q.requestedByName ?? "Usuario"} · {formatDate(q.createdAt)}{q.userCount ? ` · ${q.userCount} usuarios` : ""}</p>
              </div>
              <span className={`badge ${statusTone[q.status]}`}>{statusLabel[q.status]}</span>
            </div>
            {q.details && <pre className="quote-details">{q.details}</pre>}
            <div className="actions">
              {(["InProgress", "Won", "Lost"] as const).filter((s) => s !== q.status).map((s) => (
                <button key={s} onClick={() => setStatus(q, s)}>Marcar {statusLabel[s].toLowerCase()}</button>
              ))}
            </div>
          </article>
        ))}
      </div>
    </>
  );
}
