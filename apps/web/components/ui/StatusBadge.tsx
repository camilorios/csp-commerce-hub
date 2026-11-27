"use client";

import { useTranslations } from "next-intl";
import type { ReactNode } from "react";
import { useLabels } from "../../lib/i18n";
import type { OrderStatus, ProvisioningStatus, SelfServicePortalState } from "../../lib/types";
import styles from "./StatusBadge.module.css";

/** The five tones every status maps to (CSPHUB-UI-02). Each one has a dot shape too, so a status never relies on color. */
export type Tone = "ok" | "warn" | "err" | "info" | "neutral";

export type SubscriptionState = "active" | "renewing" | "suspended" | "inactive" | "missing" | "syncing";
export type ReconciliationState = "match" | "quantityDiff" | "noSubscription" | "noPrice" | "adjustment";

/** One map of state → tone for orders, subscriptions, provisioning and reconciliation. */
export const statusTones = {
  order: {
    Draft: "neutral", PendingCustomerApproval: "warn", PendingPartnerReview: "warn", Approved: "info", Rejected: "err",
    Cancelled: "neutral", Provisioning: "info", Provisioned: "ok", ProvisioningFailed: "err",
  } satisfies Record<OrderStatus, Tone>,
  subscription: {
    active: "ok", renewing: "warn", suspended: "err", inactive: "neutral", missing: "err", syncing: "info",
  } satisfies Record<SubscriptionState, Tone>,
  provisioning: {
    Pending: "neutral", InProgress: "info", Succeeded: "ok", Accepted: "info", DryRunCompleted: "neutral", Failed: "err", NeedsReconciliation: "warn",
  } satisfies Record<ProvisioningStatus, Tone>,
  reconciliation: {
    match: "ok", quantityDiff: "warn", noSubscription: "err", noPrice: "err", adjustment: "info",
  } satisfies Record<ReconciliationState, Tone>,
  // PORTAL-SS-ADMIN-01: the customer's self-service portal (partner console).
  portal: {
    Active: "ok", Unused: "neutral", Suspended: "err",
  } satisfies Record<SelfServicePortalState, Tone>,
} as const;

/** A tone with its text: a dot (shape per tone) plus the label. */
export function Badge({ tone, children, title }: { tone: Tone; children: ReactNode; title?: string }) {
  return (
    <span className={`badge ${styles.badge} ${styles[tone]}`} data-tone={tone} title={title}>
      <span className={styles.dot} aria-hidden="true" />
      {children}
    </span>
  );
}

type Props =
  | { status: OrderStatus; kind?: "order" }
  | { status: SubscriptionState; kind: "subscription" }
  | { status: ProvisioningStatus; kind: "provisioning" }
  | { status: ReconciliationState; kind: "reconciliation" }
  | { status: SelfServicePortalState; kind: "portal" };

/**
 * Status badge for every domain object. `<StatusBadge status={order.status} />` keeps the API of the former
 * components/StatusBadge.tsx (orders); other domains pass `kind`.
 */
export function StatusBadge(props: Props) {
  const labels = useLabels();
  const t = useTranslations("ui.status");
  const kind = props.kind ?? "order";
  const tone = (statusTones[kind] as Record<string, Tone>)[props.status] ?? "neutral";
  let label: string;
  switch (props.kind) {
    case "subscription": label = t(`subscription.${props.status}`); break;
    case "provisioning": label = t(`provisioning.${props.status}`); break;
    case "reconciliation": label = t(`reconciliation.${props.status}`); break;
    case "portal": label = t(`portal.${props.status}`); break;
    default: label = labels.orderStatus(props.status);
  }
  return <Badge tone={tone}>{label}</Badge>;
}
