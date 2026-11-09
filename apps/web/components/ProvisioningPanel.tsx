"use client";

import { useTranslations } from "next-intl";
import { useEffect, useState } from "react";
import type { Api } from "../lib/api";
import { useErrorMessage, useFormat, useLabels } from "../lib/i18n";
import { canProvision } from "../lib/permissions";
import type { Me, Order, ProvisioningStatus } from "../lib/types";
import { useLoader } from "../lib/useLoader";

const tone: Record<ProvisioningStatus, string> = {
  Pending: "warn", InProgress: "warn", Succeeded: "ok", Accepted: "ok", DryRunCompleted: "", Failed: "bad", NeedsReconciliation: "bad",
};

interface Props {
  api: Api;
  me: Me;
  order: Order;
  /** Approving this order provisions it on its own (PROV-AUTO-01). */
  automatic?: boolean;
  onOrderChange: (order: Order) => void;
}

/** While Microsoft is being provisioned, the order and its operations refresh on their own. */
export const PROVISIONING_POLL_MS = 5000;

/** Dry-run and live provisioning for platform admins, plus the operation log for everyone who can see the order. */
export function ProvisioningPanel({ api, me, order, automatic = false, onOrderChange }: Props) {
  const ops = useLoader(() => api.provisioning(order), [api, order.id, order.status]);
  const [confirm, setConfirm] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const allowed = canProvision(order, me);
  const canReconcile = me.partnerRoles.includes("PlatformAdmin");
  const t = useTranslations("provisioning");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();
  const reloadOps = ops.reload;

  useEffect(() => {
    if (order.status !== "Provisioning") return;
    const timer = setInterval(() => {
      reloadOps();
      api.order(order.organizationId, order.id).then(onOrderChange, () => {});
    }, PROVISIONING_POLL_MS);
    return () => clearInterval(timer);
  }, [api, order.id, order.organizationId, order.status, onOrderChange, reloadOps]);

  async function reconcile(operationId: string) {
    setBusy(true);
    setMessage(null);
    try {
      const op = await api.reconcileOperation(order, operationId);
      setMessage(op.status === "Succeeded"
        ? { ok: true, text: t("reconciledApplied") }
        : { ok: true, text: t("reconciledNotApplied") });
      onOrderChange(await api.order(order.organizationId, order.id));
      ops.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  async function run(dryRun: boolean) {
    setBusy(true);
    setMessage(null);
    try {
      await api.provision(order, dryRun, dryRun ? order.number : confirm.trim());
      setMessage({ ok: true, text: dryRun ? t("dryRunStarted") : t("started") });
      setConfirm("");
      onOrderChange(await api.order(order.organizationId, order.id));
      ops.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  if (!allowed && (ops.data?.length ?? 0) === 0) return null;

  return (
    <section aria-labelledby="provisioning-title">
      <h2 id="provisioning-title">{t("title")} <button onClick={ops.reload}>{t("refresh")}</button></h2>
      {allowed && (
        <div className="card mb-4">
          <p className="muted">
            {t("explanation")}
          </p>
          {automatic && <p className="notice">{t("autoNotice")}</p>}
          <div className="actions">
            <button disabled={busy || order.status !== "Approved"} onClick={() => run(true)}>{t("dryRun")}</button>
            <label>
              {t("typeToConfirm", { number: order.number })}
              <input value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="off" />
            </label>
            <button className="danger" disabled={busy || confirm.trim() !== order.number} onClick={() => run(false)}>
              {order.status === "ProvisioningFailed" ? t("retry") : t("provision")}
            </button>
          </div>
        </div>
      )}
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {ops.error && <p className="alert" role="alert">{ops.error}</p>}
      {ops.data && ops.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("line")}</th>
                <th scope="col">{t("mode")}</th>
                <th scope="col">{t("status")}</th>
                <th scope="col">{t("attempts")}</th>
                <th scope="col">{t("reference")}</th>
                <th scope="col">{t("detail")}</th>
                <th scope="col">{t("date")}</th>
              </tr>
            </thead>
            <tbody>
              {ops.data.map((op) => (
                <tr key={op.id}>
                  <td>{labels.lineKind(op.kind)}</td>
                  <td>{op.mode === "DryRun" ? t("modeDryRun") : t("modeLive")}</td>
                  <td>
                    <span className={`badge ${tone[op.status]}`}>{t(`statusLabel.${op.status}`)}</span>
                    {op.status === "NeedsReconciliation" && canReconcile && (
                      <button className="link" disabled={busy} onClick={() => reconcile(op.id)}>{t("reconcile")}</button>
                    )}
                  </td>
                  <td className="num">{op.attempts}</td>
                  <td>{op.partnerCenterOrderId ?? op.partnerCenterSubscriptionId ?? "—"}</td>
                  <td>
                    {op.error ?? (op.requestPayload && (
                      <details><summary>{t("payload")}</summary><pre className="pre-wrap">{op.requestPayload}</pre></details>
                    )) ?? "—"}
                  </td>
                  <td>{format.date(op.completedAt ?? op.createdAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
