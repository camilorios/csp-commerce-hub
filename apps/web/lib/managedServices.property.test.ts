import fc from "fast-check";
import { describe, expect, it } from "vitest";
import { canConfirmPlan, canEndPlan, enrollmentState, percentText } from "./managedServices";
import type { ManagedPlanEnrollment } from "./types";

/**
 * MANAGED-02 verification (docs/integrations/MANAGED-BILLING-INVARIANTS.md): property-based tests with fast-check (MIT) of
 * what the partner's console shows and offers for an enrollment, against the server's rules
 * (ManagedPlanEnrollmentEndpoints.EndAsync / ConfirmAsync, ManagedServicePlans.PercentText).
 */

type Status = ManagedPlanEnrollment["status"];
const statuses: Status[] = ["Requested", "PendingConfirmation", "Active", "Ended"];

const enrollment = fc.record({
  status: fc.constantFrom(...statuses),
  endsAt: fc.option(fc.integer({ min: Date.UTC(2025, 0, 1), max: Date.UTC(2028, 0, 1) }).map((ms) => new Date(ms).toISOString()), { nil: null }),
});
const instant = fc.integer({ min: Date.UTC(2025, 0, 1), max: Date.UTC(2028, 0, 1) }).map((ms) => new Date(ms));

/** .NET's decimal.ToString("0.##", InvariantCulture): rounded half away from zero to 2 decimals, no trailing zeros. */
function dotnetPercentText(text: string): string {
  const negative = text.startsWith("-");
  const [whole, fraction = ""] = (negative ? text.slice(1) : text).split(".");
  // BigInt() instead of literals: the project targets ES2017.
  const hundred = BigInt(100);
  let cents = BigInt(whole) * hundred + BigInt((fraction + "00").slice(0, 2));
  if (fraction.length > 2 && Number(fraction[2]) >= 5) cents += BigInt(1);
  const value = `${cents / hundred}.${(cents % hundred).toString().padStart(2, "0")}`.replace(/\.?0+$/, "");
  return negative && cents !== BigInt(0) ? `-${value}` : value;
}

describe("managed-services enrollments: console vs server rules (MANAGED-02, fast-check)", () => {
  it("I3: Confirmar is offered only for a pending plan without an end, the only one the server confirms", () => {
    fc.assert(
      fc.property(enrollment, instant, (e, now) => {
        const server = e.status === "PendingConfirmation" && e.endsAt === null;
        expect(canConfirmPlan(e)).toBe(server);
        if (canConfirmPlan(e)) {
          expect(canEndPlan(e)).toBe(true);
          expect(enrollmentState(e, now)).toBe("PendingConfirmation");
        }
      }),
      { numRuns: 2000 },
    );
  });

  it("D1: Finalizar is offered exactly when the server accepts it (active or pending, without an end date)", () => {
    fc.assert(
      fc.property(enrollment, (e) => {
        const holdsLine = e.endsAt === null && e.status !== "Ended";
        const server = holdsLine && e.status !== "Requested";
        expect(canEndPlan(e)).toBe(server);
      }),
      { numRuns: 2000 },
    );
  });

  it("I2: after its EndsAt a plan is shown as Ended, never as active; before it, as Ending", () => {
    fc.assert(
      fc.property(enrollment, instant, (e, now) => {
        const state = enrollmentState(e, now);
        if (e.status === "Ended") expect(state).toBe("Ended");
        else if (e.endsAt) expect(state).toBe(new Date(e.endsAt) < now ? "Ended" : "Ending");
        else expect(state).toBe(e.status);
      }),
      { numRuns: 2000 },
    );
  });

  it("I6: the percentage shown is the one the statement prints (same rounding as ManagedServicePlans.PercentText)", () => {
    // PercentOfStatement is numeric(9,4) in the database: up to 4 decimals.
    const percent = fc.integer({ min: 0, max: 1_000_000 }).map((tenThousandths) => {
      const text = `${Math.trunc(tenThousandths / 10_000)}.${String(tenThousandths % 10_000).padStart(4, "0")}`;
      return { text, value: Number(text) };
    });
    fc.assert(
      fc.property(percent, ({ text, value }) => {
        expect(percentText(value)).toBe(dotnetPercentText(text));
      }),
      { numRuns: 5000 },
    );
    // The counterexample fast-check found (binary rounding of value * 100), and the classic one.
    expect([percentText(70.225), percentText(1.005), percentText(15)]).toEqual(["70.23", "1.01", "15"]);
  });
});
