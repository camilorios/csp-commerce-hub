"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { useState } from "react";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { SyncKind, SyncStatus } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

// Label and help of each kind are messages `sync.kind.<kind>`.
const kinds: SyncKind[] = ["Customers", "Subscriptions", "Products", "Catalog"];

const statusTone: Record<SyncStatus, string> = {
  Pending: "warn", Running: "warn", Succeeded: "ok", CompletedWithErrors: "warn", Failed: "bad",
};

export default function SyncAdminPage() {
  const { api, me } = useSession();
  const runs = useLoader(isPartnerManager(me) ? () => api.syncRuns() : null, [api]);
  // SYNC-ONLINE-01: the automatic sync's next run per kind (the console says whether the last run was automatic or manual).
  const schedule = useLoader(isPartnerManager(me) ? () => api.syncSchedule() : null, [api]);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const [busy, setBusy] = useState(false);
  const t = useTranslations("sync");
  const common = useTranslations("common");
  const format = useFormat();
  const errorMessage = useErrorMessage();

  if (!isPartnerManager(me)) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  async function start(kind: SyncKind) {
    setBusy(true);
    setMessage(null);
    try {
      await api.startSync(kind);
      setMessage({ ok: true, text: t("started", { kind: t(`kind.${kind}.label`).toLowerCase() }) });
      runs.reload();
      schedule.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t("lead")}</p>
      <div className="grid">
        {kinds.map((kind) => {
          const plan = schedule.data?.find((s) => s.kind === kind);
          const last = runs.data?.find((r) => r.kind === kind && r.organizationId == null);
          return (
            <div key={kind} className="card">
              <h2 className="mt-0">{t(`kind.${kind}.label`)}</h2>
              <p className="muted">{t(`kind.${kind}.help`)}</p>
              {plan && (
                <p className="small">
                  <strong>{t("scheduleTitle")}:</strong> {plan.enabled ? t("scheduleEvery", { minutes: plan.intervalMinutes }) : t("scheduleOff")}
                  {plan.enabled && plan.nextRunAt && <><br />{t("scheduleNext", { time: format.dateTime(plan.nextRunAt) })}</>}
                </p>
              )}
              {last && <p className="muted small">{t("lastRunIs", { trigger: last.trigger ?? "Manual" })}</p>}
              <button className="primary" disabled={busy} onClick={() => start(kind)}>{t("sync")}</button>
            </div>
          );
        })}
      </div>
      <p><Link href="/portal/admin/changes">{t("changesLink")}</Link></p>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      <h2>{t("recentRuns")} <button onClick={runs.reload}>{t("refresh")}</button></h2>
      {runs.error && <p className="alert" role="alert">{runs.error}</p>}
      {runs.data?.length === 0 && <p className="muted">{t("noRuns")}</p>}
      {runs.data && runs.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("type")}</th>
                <th scope="col">{t("trigger")}</th>
                <th scope="col">{t("status")}</th>
                <th scope="col">{t("start")}</th>
                <th scope="col" className="num">{t("read")}</th>
                <th scope="col" className="num">{t("created")}</th>
                <th scope="col" className="num">{t("updated")}</th>
                <th scope="col" className="num">{t("retired")}</th>
                <th scope="col" className="num">{t("failed")}</th>
                <th scope="col">{t("error")}</th>
              </tr>
            </thead>
            <tbody>
              {runs.data.map((r) => (
                <tr key={r.id}>
                  <td>{t(`kind.${r.kind}.label`)}</td>
                  <td>{t(`triggerValue.${r.trigger ?? "Manual"}`)}</td>
                  <td><span className={`badge ${statusTone[r.status]}`}>{r.status}</span></td>
                  <td>{format.date(r.startedAt ?? r.createdAt)}</td>
                  <td className="num">{r.itemsRead}</td>
                  <td className="num">{r.itemsCreated}</td>
                  <td className="num">{r.itemsUpdated}</td>
                  <td className="num">{r.itemsRetired}</td>
                  <td className="num">{r.itemsFailed}</td>
                  <td>{r.error ?? "—"}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
