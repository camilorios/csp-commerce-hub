"use client";

import { useFormatter, useTranslations, type NumberFormatOptions } from "next-intl";
import { useCallback, useMemo } from "react";
import type { CatalogItem, CatalogItemKind, OrderLineKind, OrderStatus, OrganizationRole, ProductOffer } from "./types";
import { ApiError, apiErrorKey, orderErrorKey, provisioningErrorKey } from "./api";

/**
 * Formatting and shared labels in the active language (Diagnóstico UX-12). Numbers, currencies and dates go through
 * next-intl's formatter, so they follow the formatting locale (PORTAL_LOCALE's region in the chosen language) and the
 * configured time zone. Amounts use the currency of the data they come from; USD when the data has none.
 */
export function useFormat() {
  const format = useFormatter();
  return useMemo(() => {
    const money = (value: number, currency: string = "USD") => format.number(value, { style: "currency", currency });
    return {
      money,
      usd: (value: number) => money(value, "USD"),
      /** Optional local-currency amount (only when the platform is configured with one). */
      local: (value: number | null | undefined, currency: string | null | undefined) =>
        value == null || !currency ? "—" : money(value, currency),
      number: (value: number, options?: NumberFormatOptions) => format.number(value, options),
      percent: (fraction: number) => format.number(fraction, { style: "percent", maximumFractionDigits: 1 }),
      date: (iso: string | Date | null | undefined) => (iso ? format.dateTime(new Date(iso), { dateStyle: "medium" }) : "—"),
      /** A calendar day without time ("2026-11-28", e.g. a report's cut-off date), never shifted by the time zone. */
      day: (isoDate: string | null | undefined) =>
        (isoDate ? format.dateTime(new Date(`${isoDate.slice(0, 10)}T00:00:00Z`), { dateStyle: "medium", timeZone: "UTC" }) : "—"),
      dateTime: (iso: string | Date | null | undefined) =>
        iso ? format.dateTime(new Date(iso), { dateStyle: "medium", timeStyle: "short" }) : "—",
      /** "Septiembre 2026" / "September 2026" for a billing period (UTC, the period's own calendar month). */
      month: (iso: string) => {
        const text = format.dateTime(new Date(iso), { month: "long", year: "numeric", timeZone: "UTC" });
        return text.charAt(0).toUpperCase() + text.slice(1);
      },
      list: (items: string[]) => format.list(items, { type: "conjunction" }),
    };
  }, [format]);
}

export type Format = ReturnType<typeof useFormat>;

const terms = ["P1M", "P1Y", "P3Y"] as const;
const cycles = ["monthly", "annual", "triennial"] as const;
const known = <T extends string>(list: readonly T[], value: string | null | undefined): value is T =>
  !!value && (list as readonly string[]).includes(value);

/** Labels of the domain's enumerations (order status, roles, terms, billing cycles, product kinds). */
export function useLabels() {
  const t = useTranslations("labels");
  return useMemo(() => {
    const term = (value: string | null | undefined) => (known(terms, value) ? t(`term.${value}`) : value ?? "");
    const cycle = (value: string | null | undefined) => (known(cycles, value) ? t(`cycle.${value}`) : "");
    /** "Mensual · pago mensual" from a subscription's term and billing cycle (either may be missing). */
    const termAndCycle = (termDuration: string | null, billingCycle: string | null) => {
      const parts = [termDuration ? term(termDuration) : "", billingCycle && billingCycle !== "triennial" ? cycle(billingCycle) : ""].filter(Boolean);
      return parts.length === 2 ? t("termAndCycle", { term: parts[0], cycle: parts[1] }) : parts.join("");
    };
    return {
      orderStatus: (s: OrderStatus) => t(`orderStatus.${s}`),
      lineKind: (k: OrderLineKind) => t(`lineKind.${k}`),
      role: (r: OrganizationRole) => t(`role.${r}`),
      kind: (k: CatalogItemKind) => t(`kind.${k}`),
      term,
      cycle,
      termAndCycle,
      /** Short form for tight columns: "Anual · mensual" ("Annual · monthly"); otherwise as termAndCycle. */
      termAndCycleShort: (termDuration: string | null, billingCycle: string | null) =>
        termDuration && (billingCycle === "monthly" || billingCycle === "annual")
          ? t("termAndCycleShort", { term: term(termDuration), cycle: billingCycle })
          : termAndCycle(termDuration, billingCycle),
      /** Variant of a product: "Mensual", "Anual · pago mensual" (a monthly term or no cycle shows only the term). */
      variant: (i: Pick<CatalogItem, "termDuration" | "billingCycle">) => {
        const name = known(terms, i.termDuration) ? t(`term.${i.termDuration}`) : t("term.none");
        if (i.termDuration === "P1M" || !i.billingCycle || i.billingCycle === "none") return name;
        return t("termAndCycle", { term: name, cycle: known(cycles, i.billingCycle) ? t(`cycle.${i.billingCycle}`) : i.billingCycle });
      },
      /** "por licencia / mes", "por licencia / año" (Azure plans are not per license). */
      priceUnit: (i: Pick<CatalogItem, "billingCycle" | "kind">) =>
        t("priceUnit", { perLicense: i.kind === "AzurePlan" ? "no" : "yes", cycle: i.billingCycle ?? "monthly" }),
      /** "/ mes", "/ año": the billing period alone, e.g. after a total. */
      perPeriod: (billingCycle: string | null) => t("priceUnit", { perLicense: "no", cycle: billingCycle ?? "monthly" }),
      /** Partner Center offer: "Microsoft 365 Business Basic · anual · pago mensual · prueba". */
      offer: (o: ProductOffer) => {
        const offerTerm = known(terms, o.termDuration) ? t(`offerTerm.${o.termDuration}`) : o.termDuration ?? t("offerTerm.none");
        const offerCycle = o.billingCycle ? (known(cycles, o.billingCycle) ? t(`cycle.${o.billingCycle}`) : o.billingCycle) : "";
        return [o.skuTitle ?? o.skuId, offerTerm, offerCycle, o.isTrial ? t("trial") : ""].filter(Boolean).join(" · ");
      },
      commitment: (termDuration: string | null) => t(known(terms, termDuration) ? `commitment.${termDuration}` : "commitment.none"),
    };
  }, [t]);
}

export type Labels = ReturnType<typeof useLabels>;

/**
 * User-facing message for an error in the active language: API validation details and conflict titles come from the
 * server as they are; other API errors get a generic message; the portal's own validation errors (plain Error, already
 * translated where they were thrown) keep their text.
 */
export function useErrorMessage(): (e: unknown) => string {
  const t = useTranslations("errors");
  return useCallback((e: unknown) => {
    if (e instanceof ApiError) {
      // Order and subscription rules with a stable code are explained in the portal's language (SUBS-NEW-01).
      const order = orderErrorKey(e.problem?.code);
      if (order) return t(`codes.${order}`);
      const details = Object.values(e.problem?.errors ?? {}).flat();
      if (details.length > 0) return details.join(" ");
      const ref = e.problem?.correlationId ?? e.correlationId;
      const withRef = (message: string) => (ref ? t("withRef", { message, ref }) : message);
      // Provisioning refusals say exactly which safeguard is missing (PROV-AUTO-01).
      const provisioning = provisioningErrorKey(e.problem?.code);
      if (provisioning) return withRef(t(`provisioning.${provisioning}`));
      if (e.status === 409 && e.problem?.title) return e.problem.title;
      const key = apiErrorKey(e.status);
      return key === "unexpected" ? withRef(t(key)) : t(key);
    }
    if (e instanceof Error && e.name === "Error" && e.message) return e.message;
    return t("unexpected");
  }, [t]);
}
