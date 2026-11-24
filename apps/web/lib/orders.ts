import type { OrderStatus } from "./types";

/** CSPHUB-UI-13: stages of the customer's order list; every status belongs to exactly one, so the chips add up. */
export type OrderStage = "draft" | "inReview" | "inProgress" | "done" | "closed";

const stageOf: Record<OrderStatus, OrderStage> = {
  Draft: "draft",
  PendingCustomerApproval: "inReview", PendingPartnerReview: "inReview",
  Approved: "inProgress", Provisioning: "inProgress", ProvisioningFailed: "inProgress",
  Provisioned: "done",
  Rejected: "closed", Cancelled: "closed",
};

export const orderStage = (status: OrderStatus): OrderStage => stageOf[status];
