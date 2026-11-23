import { Check, Circle, X } from "lucide-react";
import { useTranslations } from "next-intl";
import { provisioningErrorKey } from "../lib/api";
import { useFormat } from "../lib/i18n";
import type { Order, ProvisioningReadiness } from "../lib/types";

/** Steps of the timeline; each is a message `timeline.<step>`. */
export type TimelineStepKey = "submitted" | "customerApproved" | "partnerReviewed" | "provisioning" | "pendingProvisioning" | "done" | "cancelled";

export interface TimelineStep {
  label: TimelineStepKey;
  state: "done" | "current" | "pending" | "failed";
  at?: string | null;
  /** Why the step stopped: the rejection (with the reason given) or a provisioning failure. */
  detail?:
    | { kind: "rejected"; reason: string }
    | { kind: "provisioningFailed" }
    /** Approved but not provisioned automatically (PROV-AUTO-01); `code` says which safeguard holds it. */
    | { kind: "pendingProvisioning"; code: string | null }
    | { kind: "provisioningAuto" };
}

/**
 * Steps of an order with dates and who acted (Diagnóstico UX-08): sent → approved by the customer → reviewed by the
 * partner → provisioning → done. A rejection or failure shows where it stopped and why; an approved order that was not
 * provisioned automatically says "Aprobado, pendiente de aprovisionamiento" and why (PROV-AUTO-01).
 */
export function orderTimeline(o: Order, readiness?: ProvisioningReadiness | null): TimelineStep[] {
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
    s === "Approved"
      // Approved and waiting: provisioning was not started automatically for this customer (PROV-AUTO-01).
      ? { label: "pendingProvisioning", state: "current", detail: { kind: "pendingProvisioning", code: readiness?.blockedCode ?? null } }
      : {
          label: "provisioning",
          state: reached(["Provisioned"]) ? "done" : s === "ProvisioningFailed" ? "failed" : s === "Provisioning" ? "current" : "pending",
          detail: s === "ProvisioningFailed"
            ? { kind: "provisioningFailed" }
            : s === "Provisioning" && readiness?.automatic ? { kind: "provisioningAuto" } : undefined,
        },
    { label: "done", state: s === "Provisioned" ? "done" : "pending" },
  ];
  if (s === "Cancelled") steps.push({ label: "cancelled", state: "failed" });
  return steps;
}

const holdReasons = ["writeDisabled", "writeDryRun", "partnerCenterDisabled", "tenantNotLinked", "tenantNotAllowed", "attestationMissing", "autoOff", "autoOrderTooOld", "autoOrderPredatesActivation"] as const;
type HoldReason = (typeof holdReasons)[number];
const isHoldReason = (key: string): key is HoldReason => (holdReasons as readonly string[]).includes(key);

interface TimelineProps {
  order: Order;
  readiness?: ProvisioningReadiness | null;
  /** Partner staff see why provisioning is held and how to retry; customers see a plain status. */
  partner?: boolean;
  /** PROV-RETRY-01: the customer admin can retry a failed provisioning themselves, so the failure says so. */
  canRetry?: boolean;
}

export function OrderTimeline({ order, readiness, partner = false, canRetry = false }: TimelineProps) {
  const t = useTranslations("timeline");
  const format = useFormat();

  function detailText(detail: NonNullable<TimelineStep["detail"]>): string {
    switch (detail.kind) {
      case "rejected": return t("rejected", { reason: detail.reason });
      case "provisioningFailed": return partner ? t("provisioningRetry") : canRetry ? t("provisioningFailedRetry") : t("provisioningFailed");
      case "provisioningAuto": return t("provisioningAuto");
      case "pendingProvisioning": {
        const key = provisioningErrorKey(detail.code);
        return partner && key && isHoldReason(key) ? t("pendingReason", { reason: t(`holdReason.${key}`) }) : t("pendingCustomer");
      }
    }
  }

  return (
    <ol className="timeline" aria-label={t("label")}>
      {orderTimeline(order, readiness).map((step) => (
        <li key={step.label} className={step.state} aria-current={step.state === "current" ? "step" : undefined}>
          <span className="timeline-dot" aria-hidden="true">
            {step.state === "done" ? <Check size={14} /> : step.state === "failed" ? <X size={14} /> : <Circle size={10} />}
          </span>
          <div>
            <strong>{t(step.label)}</strong>
            {step.at && <span className="muted small"> · {format.date(step.at)}</span>}
            {step.detail && <p className="small">{detailText(step.detail)}</p>}
          </div>
        </li>
      ))}
    </ol>
  );
}
