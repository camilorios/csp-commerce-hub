import { describe, expect, it } from "vitest";
import { ADMIN, OTHER_ORG, USER, customerAdmin, customerUser, finance, operator, order } from "../test/fixtures";
import { availableActions, canProvision, canRetryProvisioning } from "./permissions";

describe("availableActions mirrors the API workflow", () => {
  it("lets members edit and submit drafts; only creator or admin may cancel", () => {
    expect(availableActions(order(), customerUser)).toEqual(["edit", "submit", "cancel"]);
    expect(availableActions(order({ createdBy: ADMIN }), customerUser)).toEqual(["edit", "submit"]);
    expect(availableActions(order({ createdBy: ADMIN }), customerAdmin)).toEqual(["edit", "submit", "cancel"]);
  });

  it("does not offer submit for an empty draft", () => {
    expect(availableActions(order({ lines: [] }), customerAdmin)).toEqual(["edit", "cancel"]);
  });

  it("enforces segregation of duties at customer approval", () => {
    const pending = order({ status: "PendingCustomerApproval", submittedBy: USER });
    expect(availableActions(pending, customerAdmin)).toEqual(["approveAsCustomer", "reject", "cancel"]);
    expect(availableActions({ ...pending, submittedBy: ADMIN, createdBy: ADMIN }, customerAdmin)).toEqual(["reject", "cancel"]);
    expect(availableActions(pending, customerUser)).toEqual(["cancel"]);
  });

  it("reserves partner review for partner managers", () => {
    const review = order({ status: "PendingPartnerReview", submittedBy: ADMIN, createdBy: ADMIN });
    expect(availableActions(review, operator)).toEqual(["approveAsPartner", "reject"]);
    expect(availableActions(review, finance)).toEqual([]);
    expect(availableActions(review, customerAdmin)).toEqual(["cancel"]);
  });

  it("reserves provisioning to platform admins on approved or failed orders", () => {
    const admin = { ...operator, partnerRoles: ["PlatformAdmin" as const] };
    expect(canProvision(order({ status: "Approved" }), admin)).toBe(true);
    expect(canProvision(order({ status: "ProvisioningFailed" }), admin)).toBe(true);
    expect(canProvision(order({ status: "Provisioned" }), admin)).toBe(false);
    expect(canProvision(order({ status: "Approved" }), operator)).toBe(false);
    expect(canProvision(order({ status: "Approved" }), customerAdmin)).toBe(false);
  });

  it("lets the order's customer admin retry only a failed provisioning (PROV-RETRY-01)", () => {
    const admin = { ...operator, partnerRoles: ["PlatformAdmin" as const] };
    expect(canRetryProvisioning(order({ status: "ProvisioningFailed" }), customerAdmin)).toBe(true);
    expect(canRetryProvisioning(order({ status: "ProvisioningFailed" }), admin)).toBe(true);
    expect(canRetryProvisioning(order({ status: "ProvisioningFailed", organizationId: OTHER_ORG }), customerAdmin)).toBe(false);
    expect(canRetryProvisioning(order({ status: "ProvisioningFailed" }), customerUser)).toBe(false);
    expect(canRetryProvisioning(order({ status: "ProvisioningFailed" }), operator)).toBe(false);
    for (const status of ["Approved", "Provisioning", "Provisioned"] as const) {
      expect(canRetryProvisioning(order({ status }), customerAdmin)).toBe(false);
    }
    // Dry runs and the first provisioning stay with platform admins.
    expect(canProvision(order({ status: "ProvisioningFailed" }), customerAdmin)).toBe(false);
  });

  it("offers nothing on closed orders or to non-members", () => {
    for (const status of ["Approved", "Rejected", "Cancelled"] as const) {
      expect(availableActions(order({ status }), customerAdmin)).toEqual([]);
    }
    expect(availableActions(order({ organizationId: OTHER_ORG }), customerAdmin)).toEqual([]);
  });
});
