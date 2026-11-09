import { describe, expect, it } from "vitest";
import { labels } from "../test/intl";

describe("useLabels: short term and cycle (UX-CAT-01)", () => {
  it("abbreviates the billing cycle for tight columns, in both languages", () => {
    const es = labels("es");
    expect(es.termAndCycleShort("P1Y", "monthly")).toBe("Anual · mensual");
    expect(es.termAndCycleShort("P1Y", "annual")).toBe("Anual · anual");
    expect(es.termAndCycleShort("P1M", "monthly")).toBe("Mensual · mensual");
    const en = labels("en");
    expect(en.termAndCycleShort("P1Y", "monthly")).toBe("Annual · monthly");
    expect(en.termAndCycleShort("P1Y", "annual")).toBe("Annual · annual");
  });

  it("falls back to the full label when the term or cycle is missing or triennial", () => {
    const es = labels("es");
    expect(es.termAndCycleShort("P3Y", "triennial")).toBe(es.termAndCycle("P3Y", "triennial"));
    expect(es.termAndCycleShort("P3Y", "triennial")).toBe("Trienal");
    expect(es.termAndCycleShort(null, "monthly")).toBe("pago mensual");
    expect(es.termAndCycleShort("P1Y", null)).toBe("Anual");
    // The long form used elsewhere (cards, subscriptions) does not change.
    expect(es.termAndCycle("P1Y", "monthly")).toBe("Anual · pago mensual");
  });
});
