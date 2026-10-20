import type { OrderStatus, OrganizationRole } from "./types";

const usd = new Intl.NumberFormat("es-CO", { style: "currency", currency: "USD", minimumFractionDigits: 2 });
const cop = new Intl.NumberFormat("es-CO", { style: "currency", currency: "COP", maximumFractionDigits: 0 });
const date = new Intl.DateTimeFormat("es-CO", { dateStyle: "medium", timeZone: "America/Bogota" });

export const formatUsd = (value: number) => usd.format(value);
export const formatCop = (value: number | null | undefined) => (value == null ? "—" : cop.format(value));
export const formatDate = (iso: string | null | undefined) => (iso ? date.format(new Date(iso)) : "—");

export const orderStatusLabel: Record<OrderStatus, string> = {
  Draft: "Borrador",
  PendingCustomerApproval: "Pendiente de aprobación del cliente",
  PendingPartnerReview: "En revisión del partner",
  Approved: "Aprobado",
  Rejected: "Rechazado",
  Cancelled: "Cancelado",
};

export const roleLabel: Record<OrganizationRole, string> = {
  CustomerAdmin: "Administrador",
  CustomerUser: "Usuario",
};

export function termLabel(term: string | null, cycle: string | null): string {
  const t = term === "P1M" ? "Mensual" : term === "P1Y" ? "Anual" : term === "P3Y" ? "Trienal" : term ?? "";
  const c = cycle === "monthly" ? "pago mensual" : cycle === "annual" ? "pago anual" : "";
  return [t, c].filter(Boolean).join(" · ");
}
