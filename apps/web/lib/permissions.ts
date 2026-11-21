import type { Me, Order, OrganizationRole } from "./types";

export type OrderAction = "edit" | "submit" | "approveAsCustomer" | "approveAsPartner" | "reject" | "cancel";

const MANAGERS: readonly string[] = ["PlatformAdmin", "PartnerOperator"];

export function isPartnerManager(me: Me): boolean {
  return me.partnerRoles.some((r) => MANAGERS.includes(r));
}

/** Finance operations (billing, reconciliation, statements) are for platform admins and finance analysts. */
export function isFinance(me: Me): boolean {
  return me.partnerRoles.some((r) => r === "PlatformAdmin" || r === "FinanceAnalyst");
}

export function isPlatformAdmin(me: Me): boolean {
  return me.partnerRoles.includes("PlatformAdmin");
}

/** Provisioning (dry run or live) is reserved to platform admins on approved orders or failed provisioning. */
export function canProvision(order: Order, me: Me): boolean {
  return isPlatformAdmin(me) && (order.status === "Approved" || order.status === "ProvisioningFailed");
}

/**
 * PROV-RETRY-01: retrying a failed provisioning is also open to the customer admin of the order's own organization (the
 * API re-checks the membership). Dry runs, the first provisioning and reconciliation stay with platform admins.
 */
export function canRetryProvisioning(order: Order, me: Me): boolean {
  return order.status === "ProvisioningFailed" && (isPlatformAdmin(me) || roleIn(me, order.organizationId) === "CustomerAdmin");
}

export function roleIn(me: Me, organizationId: string): OrganizationRole | null {
  return me.organizations.find((o) => o.id === organizationId)?.role ?? null;
}

/**
 * Mirrors the API workflow rules (apps/api/Marketplace/OrderEndpoints.cs) so the UI only offers actions that can
 * succeed. The API remains the authority and re-checks every action.
 */
export function availableActions(order: Order, me: Me): OrderAction[] {
  const role = roleIn(me, order.organizationId);
  const canCancel = role === "CustomerAdmin" || (role !== null && order.createdBy === me.objectId);
  const actions: OrderAction[] = [];

  switch (order.status) {
    case "Draft":
      if (role) {
        actions.push("edit");
        if (order.lines.length > 0) actions.push("submit");
      }
      break;
    case "PendingCustomerApproval":
      // Segregation of duties: the submitter cannot approve their own order.
      if (role === "CustomerAdmin" && order.submittedBy !== me.objectId) actions.push("approveAsCustomer");
      if (role === "CustomerAdmin") actions.push("reject");
      break;
    case "PendingPartnerReview":
      if (isPartnerManager(me)) actions.push("approveAsPartner", "reject");
      break;
    default:
      return actions;
  }
  if (canCancel) actions.push("cancel");
  return actions;
}
