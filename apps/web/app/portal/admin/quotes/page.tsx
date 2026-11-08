"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { useState } from "react";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { QuoteRequest, QuoteStatus } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

const statusTone: Record<QuoteStatus, string> = { New: "warn", InProgress: "", Won: "ok", Lost: "bad" };

export default function QuotesPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const [filter, setFilter] = useState<QuoteStatus | "all">("New");
  const quotes = useLoader(manager ? () => api.quoteInbox(filter === "all" ? undefined : filter) : null, [api, filter]);
  const [error, setError] = useState<string | null>(null);
  const t = useTranslations("quotes");
  const common = useTranslations("common");
  const format = useFormat();
  const errorMessage = useErrorMessage();

  if (!manager) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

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
      <h1>{t("title")}</h1>
      <p className="muted">{t.rich("lead", { strong: (chunks) => <strong>{chunks}</strong> })}</p>
      <div className="segmented" role="group" aria-label={t("status")}>
        {(["New", "InProgress", "Won", "Lost", "all"] as const).map((s) => (
          <button key={s} aria-pressed={filter === s} onClick={() => setFilter(s)}>{s === "all" ? t("all") : t(`statusLabel.${s}`)}</button>
        ))}
      </div>
      {error && <p className="alert" role="alert">{error}</p>}
      {quotes.error && <p className="alert" role="alert">{quotes.error}</p>}
      {quotes.loading && <p className="muted" role="status">{common("loading")}</p>}
      {quotes.data?.length === 0 && <div className="empty card"><p className="muted">{t("empty")}</p></div>}
      <div className="stack">
        {quotes.data?.map((q) => (
          <article key={q.id} className="card quote-card">
            <div className="sub-head">
              <div>
                <h3>{q.subject}</h3>
                <p className="muted small">{q.organizationName} · {q.requestedByName ?? t("user")} · {format.date(q.createdAt)}{q.userCount ? t("userCount", { count: q.userCount }) : ""}</p>
              </div>
              <span className={`badge ${statusTone[q.status]}`}>{t(`statusLabel.${q.status}`)}</span>
            </div>
            {q.details && <pre className="quote-details">{q.details}</pre>}
            <div className="actions">
              {(["InProgress", "Won", "Lost"] as const).filter((s) => s !== q.status).map((s) => (
                <button key={s} onClick={() => setStatus(q, s)}>{t(`mark.${s}`)}</button>
              ))}
            </div>
          </article>
        ))}
      </div>
    </>
  );
}
