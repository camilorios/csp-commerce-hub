"use client";

import { useState } from "react";
import type { Api } from "../lib/api";
import { formatDate, lineKindLabel } from "../lib/format";
import { canProvision } from "../lib/permissions";
import type { Me, Order, ProvisioningStatus } from "../lib/types";
import { errorMessage, useLoader } from "../lib/useLoader";

const statusLabel: Record<ProvisioningStatus, string> = {
  Pending: "Pendiente",
  InProgress: "En curso",
  Succeeded: "Completado",
  Accepted: "Aceptado (asíncrono)",
  DryRunCompleted: "Simulado",
  Failed: "Fallido",
  NeedsReconciliation: "Requiere conciliación",
};

const tone: Record<ProvisioningStatus, string> = {
  Pending: "warn", InProgress: "warn", Succeeded: "ok", Accepted: "ok", DryRunCompleted: "", Failed: "bad", NeedsReconciliation: "bad",
};

interface Props {
  api: Api;
  me: Me;
  order: Order;
  onOrderChange: (order: Order) => void;
}

/** Dry-run and live provisioning for platform admins, plus the operation log for everyone who can see the order. */
export function ProvisioningPanel({ api, me, order, onOrderChange }: Props) {
  const ops = useLoader(() => api.provisioning(order), [api, order.id, order.status]);
  const [confirm, setConfirm] = useState("");
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<{ ok: boolean; text: string } | null>(null);
  const allowed = canProvision(order, me);
  const canReconcile = me.partnerRoles.includes("PlatformAdmin");

  async function reconcile(operationId: string) {
    setBusy(true);
    setMessage(null);
    try {
      const op = await api.reconcileOperation(order, operationId);
      setMessage(op.status === "Succeeded"
        ? { ok: true, text: "Conciliado: el cambio sí se aplicó en Microsoft." }
        : { ok: true, text: "Conciliado: el cambio no se aplicó. Puedes aprovisionar de nuevo." });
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
      setMessage({ ok: true, text: dryRun ? "Simulación iniciada. Actualiza para ver el resultado." : "Aprovisionamiento iniciado en Microsoft." });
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
      <h2 id="provisioning-title">Aprovisionamiento en Microsoft <button onClick={ops.reload}>Actualizar</button></h2>
      {allowed && (
        <div className="card" style={{ marginBottom: "1rem" }}>
          <p className="muted">
            La simulación valida las reglas NCE y registra exactamente lo que se enviaría, sin tocar Microsoft.
            El aprovisionamiento real solo funciona si está habilitado para este cliente.
          </p>
          <div className="actions">
            <button disabled={busy || order.status !== "Approved"} onClick={() => run(true)}>Simular (sin cambios)</button>
            <label>
              Escribe {order.number} para confirmar
              <input value={confirm} onChange={(e) => setConfirm(e.target.value)} autoComplete="off" />
            </label>
            <button className="danger" disabled={busy || confirm.trim() !== order.number} onClick={() => run(false)}>
              Aprovisionar en Microsoft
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
                <th scope="col">Línea</th>
                <th scope="col">Modo</th>
                <th scope="col">Estado</th>
                <th scope="col">Intentos</th>
                <th scope="col">Referencia Microsoft</th>
                <th scope="col">Detalle</th>
                <th scope="col">Fecha</th>
              </tr>
            </thead>
            <tbody>
              {ops.data.map((op) => (
                <tr key={op.id}>
                  <td>{lineKindLabel[op.kind]}</td>
                  <td>{op.mode === "DryRun" ? "Simulación" : "Real"}</td>
                  <td>
                    <span className={`badge ${tone[op.status]}`}>{statusLabel[op.status]}</span>
                    {op.status === "NeedsReconciliation" && canReconcile && (
                      <button className="link" disabled={busy} onClick={() => reconcile(op.id)}>Conciliar con Microsoft</button>
                    )}
                  </td>
                  <td className="num">{op.attempts}</td>
                  <td>{op.partnerCenterOrderId ?? op.partnerCenterSubscriptionId ?? "—"}</td>
                  <td>
                    {op.error ?? (op.requestPayload && (
                      <details><summary>Payload</summary><pre style={{ whiteSpace: "pre-wrap", maxWidth: "40rem" }}>{op.requestPayload}</pre></details>
                    )) ?? "—"}
                  </td>
                  <td>{formatDate(op.completedAt ?? op.createdAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}
