"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import type { createApi } from "../../lib/api";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import type { PlanTagTask } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";

type Api = Pick<ReturnType<typeof createApi>, "planTagTasks" | "completePlanTagTask">;

/**
 * PLAN-TAGS-01: «Etiquetas de plan en Partner Center». The plan is the Hub's plus the customer's «M365 = …»/«Azure = …» tags;
 * what the Hub cannot write itself (no documented API) or found on a sync shows here, and the operator marks it done.
 */
export function PlanTagTasksPanel({ api }: { api: Api }) {
  const [showDone, setShowDone] = useState(false);
  const tasks = useLoader(() => api.planTagTasks(!showDone), [api, showDone]);
  const [busy, setBusy] = useState<string | null>(null);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const t = useTranslations("planTags");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const errorMessage = useErrorMessage();

  async function complete(task: PlanTagTask) {
    setBusy(task.id);
    setMessage(null);
    try {
      await api.completePlanTagTask(task);
      setMessage({ ok: true, text: t("doneMessage") });
      tasks.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(null);
    }
  }

  return (
    <section className="card mt-6" aria-labelledby="plan-tags-title">
      <h2 id="plan-tags-title" className="mt-0">
        {t("title")}
        {tasks.data && tasks.data.openCount > 0 && <> <span className="badge warn">{t("openCount", { count: tasks.data.openCount })}</span></>}
      </h2>
      <p className="muted small">{t("lead")}</p>
      {tasks.data && !tasks.data.writesEnabled && <p className="muted small">{t("manual")}</p>}
      <label className="small">
        <input type="checkbox" checked={showDone} onChange={(e) => setShowDone(e.target.checked)} /> {t("showDone")}
      </label>
      {tasks.error && <p className="alert" role="alert">{tasks.error}</p>}
      {tasks.data?.items.length === 0 && <p className="muted">{t("none")}</p>}
      {tasks.data && tasks.data.items.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("colCustomer")}</th><th scope="col">{t("colKind")}</th><th scope="col">{t("colLine")}</th>
                <th scope="col">{t("colTag")}</th><th scope="col">{t("colDetail")}</th><th scope="col">{t("colDate")}</th>
                <th scope="col"><span className="sr-only">{t("colActions")}</span></th>
              </tr>
            </thead>
            <tbody>
              {tasks.data.items.map((task) => (
                <tr key={task.id}>
                  <td>{task.organizationName}</td>
                  <td>{t(`kind.${task.kind}`)}</td>
                  <td>{lineNames(task.serviceLine ?? "Microsoft365")}</td>
                  <td>
                    <code>{task.tag}</code>
                    {task.replacesTag && <div className="muted small">{t("replaces", { tag: task.replacesTag })}</div>}
                  </td>
                  <td className="small">{task.detail}</td>
                  <td>{format.date(task.createdAt)}</td>
                  <td>
                    {task.status === "Open" ? (
                      <button disabled={busy === task.id} onClick={() => void complete(task)}>
                        {task.kind === "AssignTag" || task.kind === "RemoveTag" ? t("markDone") : t("acknowledge")}
                      </button>
                    ) : (
                      <span className="muted small">{t("doneOn", { date: format.date(task.completedAt ?? task.createdAt) })}</span>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}
