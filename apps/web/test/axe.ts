import axe from "axe-core";
import { expect } from "vitest";

/**
 * CSPHUB-UI-02: axe-core (WCAG 2.x A/AA) on a rendered component in jsdom. Color contrast needs real layout and is
 * checked in the browser by the e2e (and by tokens.test.ts); page-level rules do not apply to a lone component.
 */
export async function expectNoAxeViolations(container: Element) {
  const results = await axe.run(container, {
    runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"] },
    rules: { "color-contrast": { enabled: false }, region: { enabled: false } },
  });
  expect(results.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(" ")).join(", ")}`)).toEqual([]);
}
