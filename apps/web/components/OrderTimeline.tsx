import { Check, Circle, X } from "lucide-react";
import { formatDate } from "../lib/format";
import type { Order } from "../lib/types";

export interface TimelineStep {
  label: string;
  state: "done" | "current" | "pending" | "failed";
  at?: string | null;
  detail?: string;
}

/**
 * Steps of an order with dates and who acted (Diagnóstico UX-08): sent → approved by the customer → reviewed by the
 * partner → provisioning → done. A rejection or failure shows where it stopped and why.
 */
export function orderTimeline(o: Order): TimelineStep[] {
  const s = o.status;
  const rejectedByCustomer = s === "Rejected" && !o.customerApprovedAt;
  const reached = (status: Order["status"][]) => status.includes(s);
  const steps: TimelineStep[] = [
    { label: "Enviado", state: o.submittedAt ? "done" : s === "Draft" ? "current" : "pending", at: o.submittedAt },
    {
      label: "Aprobado por tu empresa",
      state: o.customerApprovedAt ? "done" : rejectedByCustomer ? "failed" : s === "PendingCustomerApproval" ? "current" : "pending",
      at: o.customerApprovedAt,
      detail: rejectedByCustomer ? `Rechazado: ${o.rejectionReason}` : undefined,
    },
    {
      label: "Revisado por tu proveedor",
      state: s === "Rejected" && !rejectedByCustomer ? "failed" : o.partnerReviewedAt ? "done" : s === "PendingPartnerReview" ? "current" : "pending",
      at: o.partnerReviewedAt,
      detail: s === "Rejected" && !rejectedByCustomer ? `Rechazado: ${o.rejectionReason}` : undefined,
    },
    {
      label: "Aprovisionando en Microsoft",
      state: reached(["Provisioned"]) ? "done" : s === "ProvisioningFailed" ? "failed" : s === "Provisioning" ? "current" : "pending",
      detail: s === "ProvisioningFailed" ? "Hubo un problema; tu proveedor lo está revisando." : undefined,
    },
    { label: "Listo", state: s === "Provisioned" ? "done" : "pending" },
  ];
  if (s === "Cancelled") steps.push({ label: "Cancelado", state: "failed" });
  return steps;
}

export function OrderTimeline({ order }: { order: Order }) {
  return (
    <ol className="timeline" aria-label="Estado del pedido">
      {orderTimeline(order).map((step) => (
        <li key={step.label} className={step.state} aria-current={step.state === "current" ? "step" : undefined}>
          <span className="timeline-dot" aria-hidden="true">
            {step.state === "done" ? <Check size={14} /> : step.state === "failed" ? <X size={14} /> : <Circle size={10} />}
          </span>
          <div>
            <strong>{step.label}</strong>
            {step.at && <span className="muted small"> · {formatDate(step.at)}</span>}
            {step.detail && <p className="small">{step.detail}</p>}
          </div>
        </li>
      ))}
    </ol>
  );
}
