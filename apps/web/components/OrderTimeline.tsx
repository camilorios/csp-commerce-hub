import { Check, Circle, X } from "lucide-react";
import { useTranslations } from "next-intl";
import { useFormat } from "../lib/i18n";
import type { Order } from "../lib/types";

/** Steps of the timeline; each is a message `timeline.<step>`. */
export type TimelineStepKey = "submitted" | "customerApproved" | "partnerReviewed" | "provisioning" | "done" | "cancelled";

export interface TimelineStep {
  label: TimelineStepKey;
  state: "done" | "current" | "pending" | "failed";
  at?: string | null;
  /** Why the step stopped: the rejection (with the reason given) or a provisioning failure. */
  detail?: { kind: "rejected"; reason: string } | { kind: "provisioningFailed" };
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
    { label: "submitted", state: o.submittedAt ? "done" : s === "Draft" ? "current" : "pending", at: o.submittedAt },
    {
      label: "customerApproved",
      state: o.customerApprovedAt ? "done" : rejectedByCustomer ? "failed" : s === "PendingCustomerApproval" ? "current" : "pending",
      at: o.customerApprovedAt,
      detail: rejectedByCustomer ? { kind: "rejected", reason: o.rejectionReason ?? "" } : undefined,
    },
    {
      label: "partnerReviewed",
      state: s === "Rejected" && !rejectedByCustomer ? "failed" : o.partnerReviewedAt ? "done" : s === "PendingPartnerReview" ? "current" : "pending",
      at: o.partnerReviewedAt,
      detail: s === "Rejected" && !rejectedByCustomer ? { kind: "rejected", reason: o.rejectionReason ?? "" } : undefined,
    },
    {
      label: "provisioning",
      state: reached(["Provisioned"]) ? "done" : s === "ProvisioningFailed" ? "failed" : s === "Provisioning" ? "current" : "pending",
      detail: s === "ProvisioningFailed" ? { kind: "provisioningFailed" } : undefined,
    },
    { label: "done", state: s === "Provisioned" ? "done" : "pending" },
  ];
  if (s === "Cancelled") steps.push({ label: "cancelled", state: "failed" });
  return steps;
}

export function OrderTimeline({ order }: { order: Order }) {
  const t = useTranslations("timeline");
  const format = useFormat();
  return (
    <ol className="timeline" aria-label={t("label")}>
      {orderTimeline(order).map((step) => (
        <li key={step.label} className={step.state} aria-current={step.state === "current" ? "step" : undefined}>
          <span className="timeline-dot" aria-hidden="true">
            {step.state === "done" ? <Check size={14} /> : step.state === "failed" ? <X size={14} /> : <Circle size={10} />}
          </span>
          <div>
            <strong>{t(step.label)}</strong>
            {step.at && <span className="muted small"> · {format.date(step.at)}</span>}
            {step.detail && <p className="small">{step.detail.kind === "rejected" ? t("rejected", { reason: step.detail.reason }) : t("provisioningFailed")}</p>}
          </div>
        </li>
      ))}
    </ol>
  );
}
