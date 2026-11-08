"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { useState } from "react";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { SyncKind, SyncStatus } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

// Label and help of each kind are messages `sync.kind.<kind>`.
const kinds: SyncKind[] = ["Customers", "Subscriptions", "Products"];

const statusTone: Record<SyncStatus, string> = {
  Pending: "warn", Running: "warn", Succeeded: "ok", CompletedWithErrors: "warn", Failed: "bad",
};

export default function SyncAdminPage() {
  const { api, me } = useSession();
  const runs = useLoader(isPartnerManager(me) ? () => api.syncRuns() : null, [api]);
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
        {kinds.map((kind) => (
          <div key={kind} className="card">
            <h2 className="mt-0">{t(`kind.${kind}.label`)}</h2>
            <p className="muted">{t(`kind.${kind}.help`)}</p>
            <button className="primary" disabled={busy} onClick={() => start(kind)}>{t("sync")}</button>
          </div>
        ))}
      </div>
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
                <th scope="col">{t("status")}</th>
                <th scope="col">{t("start")}</th>
                <th scope="col" className="num">{t("read")}</th>
                <th scope="col" className="num">{t("created")}</th>
                <th scope="col" className="num">{t("updated")}</th>
                <th scope="col" className="num">{t("failed")}</th>
                <th scope="col">{t("error")}</th>
              </tr>
            </thead>
            <tbody>
              {runs.data.map((r) => (
                <tr key={r.id}>
                  <td>{r.kind}</td>
                  <td><span className={`badge ${statusTone[r.status]}`}>{r.status}</span></td>
                  <td>{format.date(r.startedAt ?? r.createdAt)}</td>
                  <td className="num">{r.itemsRead}</td>
                  <td className="num">{r.itemsCreated}</td>
                  <td className="num">{r.itemsUpdated}</td>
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
