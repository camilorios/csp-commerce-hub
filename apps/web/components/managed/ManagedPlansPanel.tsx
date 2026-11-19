"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import type { createApi } from "../../lib/api";
import { useErrorMessage, useFormat } from "../../lib/i18n";
import { canConfirmPlan, canEndPlan, enrollmentState, percentText } from "../../lib/managedServices";
import type { ManagedPlanEnrollment } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";
import { ConfirmDialog } from "../ui/ConfirmDialog";

type Api = Pick<ReturnType<typeof createApi>, "managedPlans" | "endManagedPlan" | "confirmManagedPlan">;

/**
 * MANAGED-02: the customer's managed-services plans in the partner's console (customer record), with "Finalizar" and
 * "Confirmar". Every action asks for confirmation and explains when it takes effect (D1) and what it charges.
 */
export function ManagedPlansPanel({ api, organizationId, organizationName }: { api: Api; organizationId: string; organizationName: string }) {
  const plans = useLoader(() => api.managedPlans(organizationId), [api, organizationId]);
  const [action, setAction] = useState<{ kind: "end" | "confirm"; plan: ManagedPlanEnrollment } | null>(null);
  const [endsOn, setEndsOn] = useState("");
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const t = useTranslations("managedPlans");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const chooseDate = plans.data?.endMode === "ChosenDate";

  async function run() {
    if (!action) return;
    setBusy(true);
    setMessage(null);
    try {
      if (action.kind === "end") {
        const ended = await api.endManagedPlan(action.plan, chooseDate ? endsOn : undefined, reason.trim());
        setMessage({ ok: true, text: ended.status === "Ended" ? t("endedNow") : t("endedOn", { date: format.date(ended.endsAt) }) });
      } else {
        await api.confirmManagedPlan(action.plan);
        setMessage({ ok: true, text: t("confirmed") });
      }
      plans.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
      setAction(null);
      setEndsOn("");
      setReason("");
    }
  }

  return (
    <section className="card mt-6" aria-labelledby="managed-plans-title">
      <h2 id="managed-plans-title" className="mt-0">{t("title", { name: organizationName })}</h2>
      <p className="muted small">{t("lead")}</p>
      {plans.error && <p className="alert" role="alert">{plans.error}</p>}
      {plans.data?.items.length === 0 && <p className="muted">{t("none")}</p>}
      {plans.data && plans.data.items.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("colLine")}</th><th scope="col">{t("colPlan")}</th><th scope="col">{t("colPercent")}</th>
                <th scope="col">{t("colState")}</th><th scope="col">{t("colPeriod")}</th><th scope="col"><span className="sr-only">{t("colActions")}</span></th>
              </tr>
            </thead>
            <tbody>
              {plans.data.items.map((p) => (
                <tr key={p.id}>
                  <td>{lineNames(p.serviceLine ?? "Microsoft365")}</td>
                  <td><strong>{p.planName}</strong>{p.origin === "Backfill" && <div className="muted small">{t("backfill")}</div>}{p.origin === "PartnerCenterTag" && <div className="muted small">{t("fromTag")}</div>}</td>
                  <td>{t("percentOf", { percent: percentText(p.percentOfStatement), line: lineNames(p.percentBase ?? p.serviceLine ?? "Microsoft365") })}</td>
                  <td>{t(`state.${enrollmentState(p)}`)}</td>
                  <td>{t("period", { from: format.date(p.startsAt), to: p.endsAt ? format.date(p.endsAt) : t("open") })}{p.endReason && <div className="muted small">{p.endReason}</div>}</td>
                  <td>
                    <div className="actions">
                      {canConfirmPlan(p) && <button disabled={busy} onClick={() => setAction({ kind: "confirm", plan: p })}>{t("confirm")}</button>}
                      {canEndPlan(p) && <button className="danger" disabled={busy} onClick={() => setAction({ kind: "end", plan: p })}>{t("end")}</button>}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {action && plans.data && (
        <ConfirmDialog
          title={action.kind === "end" ? t("endTitle", { plan: action.plan.planName }) : t("confirmTitle", { plan: action.plan.planName })}
          open
          danger={action.kind === "end"}
          confirmLabel={action.kind === "end" ? t("endConfirm") : t("confirmConfirm")}
          busy={busy || (action.kind === "end" && action.plan.status === "Active" && chooseDate && !endsOn)}
          onClose={() => { setAction(null); setEndsOn(""); setReason(""); }}
          onConfirm={() => void run()}
        >
          {action.kind === "end" ? (
            <>
              <p className="mt-0">
                {action.plan.status !== "Active"
                  ? t("endPendingText")
                  : chooseDate ? t("endChosenText") : t("endMonthText", { date: format.date(plans.data.endOfCurrentMonth) })}
              </p>
              <p>{plans.data.newPlanStart === "NextPeriod" ? t("nextPlanNextPeriod") : t("nextPlanSamePeriod")}</p>
              {action.plan.status === "Active" && chooseDate && (
                <label>
                  {t("endsOn")}
                  <input type="date" value={endsOn} onChange={(e) => setEndsOn(e.target.value)} />
                </label>
              )}
              <label>
                {t("reason")}
                <input value={reason} maxLength={500} onChange={(e) => setReason(e.target.value)} />
              </label>
            </>
          ) : (
            <p className="mt-0">{t("confirmText", { percent: percentText(action.plan.percentOfStatement), line: lineNames(action.plan.percentBase ?? action.plan.serviceLine ?? "Microsoft365") })}</p>
          )}
        </ConfirmDialog>
      )}
    </section>
  );
}
