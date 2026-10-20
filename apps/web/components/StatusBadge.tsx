import { orderStatusLabel } from "../lib/format";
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
  return <span className={`badge ${tone[status]}`}>{orderStatusLabel[status]}</span>;
}
