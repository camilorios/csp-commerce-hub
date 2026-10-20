import type { Me } from "./types";
import { isFinance, isPartnerManager } from "./permissions";

export interface NavItem {
  href: string;
  label: string;
}

/** Navigation reflects what the caller can use; the API still enforces authorization. */
export function navigationFor(me: Me): NavItem[] {
  const items: NavItem[] = [{ href: "/portal", label: "Inicio" }];
  if (me.organizations.length > 0) {
    items.push(
      { href: "/portal/catalog", label: "Catálogo" },
      { href: "/portal/orders", label: "Pedidos" },
      { href: "/portal/subscriptions", label: "Suscripciones" },
      { href: "/portal/statements", label: "Estados de cuenta" },
    );
  }
  if (isFinance(me)) {
    items.push({ href: "/portal/admin/billing", label: "Facturación" });
  }
  if (isPartnerManager(me)) {
    items.push(
      { href: "/portal/approvals", label: "Aprobaciones" },
      { href: "/portal/admin/organizations", label: "Organizaciones" },
      { href: "/portal/admin/catalog", label: "Catálogo (admin)" },
      { href: "/portal/admin/sync", label: "Partner Center" },
    );
  }
  return items;
}
