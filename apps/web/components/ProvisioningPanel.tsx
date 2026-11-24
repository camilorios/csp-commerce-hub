"use client";

import { useTranslations } from "next-intl";
import { useEffect, useState } from "react";
import type { Api } from "../lib/api";
import { useErrorMessage, useFormat, useLabels } from "../lib/i18n";
import { canProvision, canRetryProvisioning, isPlatformAdmin } from "../lib/permissions";
import type { Me, Order, ProvisioningOperation, ProvisioningStatus } from "../lib/types";
import { useLoader } from "../lib/useLoader";

/** PROV-AVAIL-01: the API's `failureCode` and its message key in `provisioning.failure`. */
export const provisioningFailureKeys = {
  "availability-not-found": "availabilityNotFound",
  "availability-lookup-failed": "availabilityLookupFailed",
  "availability-retired": "availabilityRetired",
  "partner-center-rejected": "partnerCenterRejected",
} as const;

type FailureKey = (typeof provisioningFailureKeys)[keyof typeof provisioningFailureKeys];

function failureKey(code: string | null | undefined): FailureKey | null {
  return code && Object.hasOwn(provisioningFailureKeys, code) ? provisioningFailureKeys[code as keyof typeof provisioningFailureKeys] : null;
}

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

/**
 * PROV-AVAIL-01: a failure with a known reason is explained in the user's language; Partner Center's own code, description
 * and the cart's line errors stay one click away. Other operations keep their error text or their payload.
 */
function OperationDetail({ op }: { op: ProvisioningOperation }) {
  const t = useTranslations("provisioning");
  const key = op.status === "Failed" ? failureKey(op.failureCode) : null;
  const pc = op.partnerCenterError;
  if (!key) {
    return <>{op.error ?? (op.requestPayload && (
      <details><summary>{t("payload")}</summary><pre className="pre-wrap">{op.requestPayload}</pre></details>
    )) ?? "—"}</>;
  }
  return (
    <>
      <p className="mt-0">{t(`failure.${key}`)}</p>
      <details>
        <summary>{t("technicalDetail")}</summary>
        {pc && (pc.code || pc.httpStatus) && (
          <p className="small">
            {t("pcCode")}: {[pc.httpStatus ? `HTTP ${pc.httpStatus}` : null, pc.code].filter(Boolean).join(" · ")}
            {pc.requestId && <> · {t("pcRequest")}: <code>{pc.requestId}</code></>}
          </p>
        )}
        {pc && pc.lineErrors.length > 0 && (
          <>
            <p className="small">{t("lineErrors")}:</p>
            <ul className="small">
              {pc.lineErrors.map((l, i) => (
                <li key={i}><code>{l.errorCode ?? "—"}</code> {l.errorDescription}</li>
              ))}
            </ul>
          </>
        )}
        {op.error && <pre className="pre-wrap small">{op.error}</pre>}
      </details>
    </>
  );
}

/**
 * Dry-run and live provisioning for platform admins, the retry of a failed provisioning for the order's customer admin too
 * (PROV-RETRY-01), plus the operation log for everyone who can see the order.
 */
export function ProvisioningPanel({ api, me, order, automatic = false, onOrderChange }: Props) {
  const ops = useLoader(() => api.provisioning(order), [api, order.id, order.status]);
  const [confirm, setConfirm] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const admin = canProvision(order, me);
  // PROV-RETRY-01: a customer admin only gets the retry (typed confirmation, same cart); never the dry run.
  const allowed = admin || canRetryProvisioning(order, me);
  const canReconcile = isPlatformAdmin(me);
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
    <section id="provisioning" aria-labelledby="provisioning-title">
      <h2 id="provisioning-title">{t("title")} <button onClick={ops.reload}>{t("refresh")}</button></h2>
      {allowed && (
        <div className="card mb-4">
          <p className="muted">
            {admin ? t("explanation") : t("customerRetryExplanation")}
          </p>
          {admin && automatic && <p className="notice">{t("autoNotice")}</p>}
          <div className="actions">
            {admin && <button disabled={busy || order.status !== "Approved"} onClick={() => run(true)}>{t("dryRun")}</button>}
            <label>
              {t("typeToConfirm", { number: order.number })}
              <input value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="off" />
            </label>
            <button className="danger" disabled={busy || confirm.trim() !== order.number} onClick={() => run(false)}>
              {order.status === "ProvisioningFailed" ? t("retry") : t("provision")}
            </button>
          </div>
          {/* CSPHUB-UI-10: a disabled button says why. The typed order number is only asked here, where the purchase happens. */}
          {!busy && confirm.trim() !== order.number && <p className="muted small">{t("typeToEnable", { number: order.number })}</p>}
          {admin && !busy && order.status !== "Approved" && <p className="muted small">{t("dryRunOnlyApproved")}</p>}
          <p className="muted small">{t("windowStartsHere")}</p>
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
                    <OperationDetail op={op} />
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
