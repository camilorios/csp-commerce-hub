"use client";

import { useLabels } from "../lib/i18n";
import type { OrderStatus } from "../lib/types";

const tone: Record<OrderStatus, string> = {
  Draft: "",
  PendingCustomerApproval: "warn",
  PendingPartnerReview: "warn",
  Approved: "ok",
  Rejected: "bad",
  Cancelled: "",
  Provisioning: "warn",
  Provisioned: "ok",
  ProvisioningFailed: "bad",
};

export function StatusBadge({ status }: { status: OrderStatus }) {
  const labels = useLabels();
  return <span className={`badge ${tone[status]}`}>{labels.orderStatus(status)}</span>;
}
