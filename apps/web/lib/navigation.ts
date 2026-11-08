import type { Me } from "./types";
import { isFinance, isPartnerManager } from "./permissions";

export interface NavItem {
  href: string;
  label: string;
  description?: string;
}

/** Customer self-service portal: what a customer's users see for their own organization. */
export function customerNavigation(me: Me): NavItem[] {
  if (me.organizations.length === 0) return [];
  return [
    { href: "/portal", label: "Inicio" },
    { href: "/portal/catalog", label: "Marketplace" },
    { href: "/portal/solutions", label: "Soluciones" },
    { href: "/portal/subscriptions", label: "Mis suscripciones" },
    { href: "/portal/orders", label: "Pedidos" },
    { href: "/portal/statements", label: "Facturación" },
  ];
}

/** Partner console: operations for the CSP partner's own staff. */
export function partnerNavigation(me: Me): NavItem[] {
  const items: NavItem[] = [];
  if (!me.isPartnerStaff) return items;
  items.push({ href: "/portal/admin", label: "Resumen", description: "Guía de prueba y estado general" });
  if (isPartnerManager(me)) {
    items.push(
      { href: "/portal/admin/approvals", label: "Aprobaciones", description: "Pedidos de clientes por revisar" },
      { href: "/portal/admin/quotes", label: "Cotizaciones", description: "Servicios profesionales solicitados" },
      { href: "/portal/admin/organizations", label: "Clientes y accesos", description: "Clientes CSP, usuarios y solicitudes" },
      { href: "/portal/admin/catalog", label: "Catálogo y precios", description: "Productos del marketplace" },
      { href: "/portal/admin/use-cases", label: "Soluciones", description: "Recomendaciones de licencias por caso de uso" },
      { href: "/portal/admin/sync", label: "Partner Center", description: "Sincronización con Microsoft" },
    );
  }
  if (isFinance(me)) {
    items.push({ href: "/portal/admin/billing", label: "Facturación", description: "Conciliación, rentabilidad y estados de cuenta" });
  }
  return items;
}

/** Kept for callers that need every reachable destination. */
export function navigationFor(me: Me): NavItem[] {
  return [...customerNavigation(me), ...partnerNavigation(me)];
}

export const isConsolePath = (pathname: string) => pathname.startsWith("/portal/admin");
