"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import { useSession } from "../../lib/session";
import type { BillingImportRun } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";
import { ConfirmDialog } from "../ui/ConfirmDialog";
import styles from "./AutoImportPanel.module.css";

type Message = { ok: boolean; text: string } | null;

const runBadge: Record<BillingImportRun["status"], string> = {
  Running: "warn",
  Succeeded: "ok",
  NoNewInvoices: "",
  CompletedWithErrors: "warn",
  Failed: "bad",
};

/**
 * Monthly import from Partner Center (Graph billed reconciliation v2): schedule, run log and manual relaunch.
 * ADMIN-AUTOIMPORT-01: Finance turns the schedule on or off here (stored in the database, prevails over the
 * deployment's Billing:AutoImport:Enabled). It needs Graph (Billing:Enabled): without it the switch is disabled and says why.
 */
export function AutoImportPanel({ onImported }: { onImported: () => void }) {
  const { api } = useSession();
  const status = useLoader(() => api.billingImportRuns(), [api]);
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const [confirming, setConfirming] = useState<boolean | null>(null);
  const [saving, setSaving] = useState(false);
  const t = useTranslations("billing.auto");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const s = status.data;
  const on = !!s && s.enabled && s.graphEnabled;

  async function start() {
    setMessage(null);
    setBusy(true);
    try {
      await api.startBillingImport();
      setMessage({ ok: true, text: t("started") });
      status.reload();
      onImported();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  async function save(enabled: boolean) {
    if (!s) return;
    setMessage(null);
    setSaving(true);
    try {
      await api.updateBillingImportSchedule({
        enabled,
        // PUT replaces the console settings: keep a day saved from the console, leave the configured one alone.
        dayOfMonth: s.dayOfMonthSource === "Console" ? s.dayOfMonth : null,
        concurrencyStamp: s.settingsConcurrencyStamp ?? null,
      });
      setMessage({ ok: true, text: enabled ? t("switch.savedOn") : t("switch.savedOff") });
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setSaving(false);
      setConfirming(null);
      status.reload();
    }
  }

  return (
    <section className="card mt-6" aria-labelledby="auto-import-title">
      <h3 id="auto-import-title" className="mt-0">{t("title")}</h3>
      {status.error && <p className="alert" role="alert">{status.error}</p>}
      {s && (
        <>
          <div className={styles.switchRow}>
            <button
              type="button"
              role="switch"
              aria-checked={on}
              aria-describedby="auto-import-switch-help"
              className={styles.switch}
              disabled={!s.graphEnabled || saving}
              onClick={() => setConfirming(!on)}
            >
              <span className={styles.track} aria-hidden="true"><span className={styles.thumb} /></span>
              <span className={styles.label}>{t("switch.label")}</span>
            </button>
            <span className={`badge ${on ? "ok" : "warn"}`}>{on ? t("on") : t("off")}</span>
          </div>
          <p id="auto-import-switch-help" className="muted small">
            {!s.graphEnabled
              ? t("switch.needsGraph")
              : s.enabledSource === "Console"
                ? t("switch.fromConsole", { date: format.dateTime(s.settingsUpdatedAt) })
                : t("switch.fromConfiguration", { value: s.configurationEnabled ? "on" : "off" })}
          </p>
          {/* Without Graph the switch's own explanation already says what to do. */}
          {s.graphEnabled && (
            <p>{on ? t("schedule", { day: s.dayOfMonth, hour: s.hourUtc, publish: s.publishStatements ? "yes" : "no" }) : t("disabled")}</p>
          )}
          {s.nextAttemptAt && <p className="muted small">{t("next", { date: format.date(s.nextAttemptAt) })}</p>}
        </>
      )}
      <div className="actions">
        <button onClick={start} disabled={busy || !s?.graphEnabled}>{busy ? t("starting") : t("runNow")}</button>
        <button onClick={() => { status.reload(); onImported(); }}>{t("refresh")}</button>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {s && (
        <ConfirmDialog
          title={confirming ? t("switch.confirmOnTitle") : t("switch.confirmOffTitle")}
          open={confirming !== null}
          confirmLabel={confirming ? t("switch.confirmOn") : t("switch.confirmOff")}
          danger={confirming === false}
          busy={saving}
          onConfirm={() => confirming !== null && save(confirming)}
          onClose={() => setConfirming(null)}
        >
          <p>
            {confirming
              ? t("switch.confirmOnBody", { day: s.dayOfMonth, hour: s.hourUtc, publish: s.publishStatements ? "yes" : "no" })
              : t("switch.confirmOffBody")}
          </p>
        </ConfirmDialog>
      )}
      {s && s.runs.length > 0 && (
        <div className="table-wrap mt-3">
          <table>
            <caption className="sr-only">{t("runsCaption")}</caption>
            <thead>
              <tr><th scope="col">{t("colStarted")}</th><th scope="col">{t("colTrigger")}</th><th scope="col">{t("colPeriod")}</th><th scope="col">{t("colStatus")}</th><th scope="col" className="num">{t("colImported")}</th><th scope="col">{t("colDetails")}</th></tr>
            </thead>
            <tbody>
              {s.runs.map((r) => (
                <tr key={r.id}>
                  <td>{format.date(r.startedAt)}</td>
                  <td>{t(`trigger.${r.trigger}`)}</td>
                  <td>{r.period}</td>
                  <td><span className={`badge ${runBadge[r.status]}`}>{t(`status.${r.status}`)}</span></td>
                  <td className="num">{r.invoicesImported}</td>
                  <td>
                    {r.details && <div className="small pre-line">{r.details}</div>}
                    {r.error && <div className="alert small">{r.error}</div>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
