import type { OrderStatus, OrganizationRole } from "./types";

// Guatemala locale and time zone; the platform operates in USD.
const LOCALE = "es-GT";
const usd = new Intl.NumberFormat(LOCALE, { style: "currency", currency: "USD", minimumFractionDigits: 2 });
const date = new Intl.DateTimeFormat(LOCALE, { dateStyle: "medium", timeZone: "America/Guatemala" });

export const formatUsd = (value: number) => usd.format(value);
/** Optional local-currency amount (only when the platform is configured with one). */
export function formatLocal(value: number | null | undefined, currency: string | null | undefined): string {
  if (value == null || !currency) return "—";
  return new Intl.NumberFormat(LOCALE, { style: "currency", currency }).format(value);
}
export const formatDate = (iso: string | null | undefined) => (iso ? date.format(new Date(iso)) : "—");

export const orderStatusLabel: Record<OrderStatus, string> = {
  Draft: "Borrador",
  PendingCustomerApproval: "Pendiente de aprobación del cliente",
  PendingPartnerReview: "En revisión del partner",
  Approved: "Aprobado",
  Rejected: "Rechazado",
  Cancelled: "Cancelado",
  Provisioning: "Aprovisionando en Microsoft",
  Provisioned: "Aprovisionado",
  ProvisioningFailed: "Aprovisionamiento con errores",
};

export const lineKindLabel = {
  NewSubscription: "Nueva suscripción",
  QuantityChange: "Cambio de cantidad",
  Cancellation: "Cancelación",
} as const;

export const roleLabel: Record<OrganizationRole, string> = {
  CustomerAdmin: "Administrador",
  CustomerUser: "Usuario",
};

export function termLabel(term: string | null, cycle: string | null): string {
  const t = term === "P1M" ? "Mensual" : term === "P1Y" ? "Anual" : term === "P3Y" ? "Trienal" : term ?? "";
  const c = cycle === "monthly" ? "pago mensual" : cycle === "annual" ? "pago anual" : "";
  return [t, c].filter(Boolean).join(" · ");
}
