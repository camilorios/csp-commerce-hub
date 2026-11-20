"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import type { Api } from "../../lib/api";
import type { SyncStatus } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";

const tone: Record<SyncStatus, string> = { Pending: "warn", Running: "warn", Succeeded: "ok", CompletedWithErrors: "warn", Failed: "bad" };

/**
 * CATALOG-SYNC-01: when the catalog was last synced from Partner Center, with what result (updated, new drafts, retired,
 * errors), what it left to review and a button to sync it now. The sync is the same one the Partner Center console runs.
 * CATALOG-SYNC-02: also the term/billing-cycle combinations new drafts are limited to, and how many offers the last run
 * skipped and how many of its own drafts it cleaned up for not being allowed.
 */
export function CatalogSyncPanel({ api, onSynced }: { api: Api; onSynced?: () => void }) {
  const status = useLoader(() => api.catalogSyncStatus(), [api]);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const t = useTranslations("catalogAdmin.sync");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const s = status.data;
  const last = s?.lastRun ?? null;
  const allowed = (s?.allowedDraftTermCycles ?? []).map((combination) => {
    const [term = "", cycle = ""] = combination.split("/");
    return t("termCycle", { term, cycle });
  });

  async function syncNow() {
    setBusy(true);
    setMessage(null);
    try {
      await api.startSync("Catalog");
      setMessage({ ok: true, text: t("started") });
      status.reload();
      onSynced?.();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card" aria-labelledby="catalog-sync-title">
      <h2 id="catalog-sync-title" className="mt-0">{t("title")}</h2>
      <p className="muted small">{t("lead")}</p>
      {status.error && <p className="alert" role="alert">{status.error}</p>}
      {s && (
        <>
          {last ? (
            <>
              <p className="small">
                {t("last", { time: format.dateTime(last.completedAt ?? last.startedAt ?? last.createdAt) })}{" "}
                <span className={`badge ${tone[last.status]}`}>{t(`statusValue.${last.status}`)}</span>
              </p>
              <dl className="money">
                <div><dt>{t("updated")}</dt><dd>{last.itemsUpdated}</dd></div>
                <div><dt>{t("created")}</dt><dd>{last.itemsCreated}</dd></div>
                <div><dt>{t("retired")}</dt><dd>{last.itemsRetired}</dd></div>
                <div><dt>{t("skipped")}</dt><dd>{last.itemsSkipped ?? 0}</dd></div>
                <div><dt>{t("cleaned")}</dt><dd>{last.itemsCleaned ?? 0}</dd></div>
                <div><dt>{t("failed")}</dt><dd>{last.itemsFailed}</dd></div>
              </dl>
              {last.error && <p className="alert small"><strong>{t("errors")}:</strong> {last.error}</p>}
            </>
          ) : (
            <p className="muted small">{t("never")}</p>
          )}
          {s.unavailableItems > 0 && <p className="notice small">{t("unavailable", { count: s.unavailableItems })}</p>}
          {allowed.length > 0 && (
            <p className="small">
              {t("allowedTerms", { terms: format.list(allowed) })}
              <br />
              <span className="muted">{t("allowedTermsHint")}</span>
            </p>
          )}
          <p className="muted small">
            {s.enabled ? t("scheduleEvery", { hours: Math.round(s.intervalMinutes / 60) }) : t("scheduleOff")}
            {s.enabled && s.nextRunAt && <> · {t("next", { time: format.dateTime(s.nextRunAt) })}</>}
          </p>
        </>
      )}
      <div className="actions">
        <button className="primary" disabled={busy} onClick={syncNow}>{t("syncNow")}</button>
        <button disabled={busy} onClick={status.reload}>{t("refresh")}</button>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}
