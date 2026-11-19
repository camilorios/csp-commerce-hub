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

/**
 * SUPPORT-04: «Mis casos» opens the floating chat to keep writing on a case. The chat listens for this window event,
 * so the page and the chat stay independent components.
 */
export const OPEN_SUPPORT_CHAT_EVENT = "cspch:open-support-chat";

export function openSupportChat(): void {
  window.dispatchEvent(new Event(OPEN_SUPPORT_CHAT_EVENT));
}

/** Customer views of «Mis casos»: the open ones (default) or all. */
export const customerCaseViews = ["open", "all"] as const;
export type CustomerCaseView = (typeof customerCaseViews)[number];
