import type { Renewal } from "./types";

/** RENEWALS-30D-01: chips of the console's renewals list; «Se renuevan» + «Terminan» add up to «Todas». */
export const renewalFilters = ["all", "renewing", "ending"] as const;
export type RenewalFilter = (typeof renewalFilters)[number];

export function renewalFilter(r: Pick<Renewal, "autoRenewEnabled">, filter: RenewalFilter): boolean {
  if (filter === "renewing") return r.autoRenewEnabled;
  if (filter === "ending") return !r.autoRenewEnabled;
  return true;
}
