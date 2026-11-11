import type { Me, Order } from "../lib/types";

export const ORG = "11111111-1111-1111-1111-111111111111";
export const OTHER_ORG = "22222222-2222-2222-2222-222222222222";
export const ADMIN = "aaaaaaaa-0000-0000-0000-000000000001";
export const USER = "aaaaaaaa-0000-0000-0000-000000000002";
export const OPERATOR = "bbbbbbbb-0000-0000-0000-000000000001";

export const customerAdmin: Me = {
  objectId: ADMIN, name: "Ana Admin", tenantId: null, isHomeTenant: false, accessRequest: null, isPartnerStaff: false, partnerRoles: [],
  organizations: [{ id: ORG, name: "Contoso", role: "CustomerAdmin" }],
};

export const customerUser: Me = {
  objectId: USER, name: "Uriel Usuario", tenantId: null, isHomeTenant: false, accessRequest: null, isPartnerStaff: false, partnerRoles: [],
  organizations: [{ id: ORG, name: "Contoso", role: "CustomerUser" }],
};

export const operator: Me = {
  objectId: OPERATOR, name: "Olga Operadora", tenantId: null, isHomeTenant: true, accessRequest: null, isPartnerStaff: true, partnerRoles: ["PartnerOperator"], organizations: [],
};

export const finance: Me = {
  objectId: "cccccccc-0000-0000-0000-000000000001", name: "Fede Finanzas", tenantId: null, isHomeTenant: true, accessRequest: null, isPartnerStaff: true, partnerRoles: ["FinanceAnalyst"], organizations: [],
};

export function order(overrides: Partial<Order> = {}): Order {
  return {
    id: "order-1", organizationId: ORG, number: "ORD-20261019-ABCDEF12", status: "Draft",
    lines: [{ id: "line-1", kind: "NewSubscription", catalogItemId: "item-1", targetSubscriptionId: null, quantity: 2, previousQuantity: null, unitPriceUsd: 7.2, lineTotalUsd: 14.4,
      itemName: "Microsoft 365 Business Basic", sku: "M365-BB", termDuration: "P1M", billingCycle: "monthly" }],
    totalUsd: 14.4, localCurrency: null, totalLocal: null, exchangeRateUsed: null, exchangeRateDate: null,
    createdAt: "2026-10-19T12:00:00Z", createdBy: USER, submittedAt: null, submittedBy: null,
    customerApprovedBy: null, partnerReviewedBy: null, rejectionReason: null, concurrencyStamp: "stamp-1",
    totalsByCycle: [{ billingCycle: "monthly", totalUsd: 14.4 }], estimatedMonthlyUsd: 14.4, customerApprovedAt: null, partnerReviewedAt: null,
    selfServiceApproved: false, selfServiceHoldCode: null,
    ...overrides,
  };
}
