import { describe, expect, it } from "vitest";
import { orderStage } from "./orders";

describe("order stages (CSPHUB-UI-13)", () => {
  it("puts every status in one stage", () => {
    expect(orderStage("PendingPartnerReview")).toBe("inReview");
    expect(orderStage("ProvisioningFailed")).toBe("inProgress");
    expect(orderStage("Provisioned")).toBe("done");
    expect(orderStage("Rejected")).toBe("closed");
    expect(orderStage("Draft")).toBe("draft");
  });
});
