import type { SupportCase } from "./types";

/** Views of the partner's support desk (SUPPORT-01). */
export const supportViews = ["open", "l1", "escalated", "done", "all"] as const;
export type SupportView = (typeof supportViews)[number];

export const finished = (c: Pick<SupportCase, "status">) => c.status === "Resolved" || c.status === "Closed";

/** Which cases a view shows; the API returns the open ones or all of them and the rest is narrowed here. */
export function inView(c: Pick<SupportCase, "status" | "level">, view: SupportView): boolean {
  switch (view) {
    case "open": return !finished(c);
    case "l1": return !finished(c) && c.level === "L1";
    case "escalated": return !finished(c) && c.level !== "L1";
    case "done": return finished(c);
    default: return true;
  }
}
