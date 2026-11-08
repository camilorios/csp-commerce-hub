"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";
import { customerNavigation, isConsolePath, partnerNavigation } from "../lib/navigation";
import { LogOut, ShoppingCart, User } from "lucide-react";
import { useCartCount } from "../lib/queries";
import { Menu } from "./ui/Menu";
import { useSession } from "../lib/session";
import { usePortalConfig } from "./Providers";

export function CartBadge() {
  const count = useCartCount();
  return (
    // The accessible name starts with the visible text ("Carrito 2") and the rest is visually hidden, so voice control
    // users can say what they see (WCAG 2.5.3, axe label-content-name-mismatch, Diagnóstico 4.6).
    <Link href="/portal/cart" className="cart-link">
      <ShoppingCart size={20} aria-hidden="true" />
      Carrito{" "}
      {count > 0 && <span className="count">{count}</span>}{" "}
      <span className="sr-only">{count === 0 ? "vacío" : count === 1 ? "producto" : "productos"}</span>
    </Link>
  );
}

export function AppShell({ children }: { children: ReactNode }) {
  const { me, organizationId, setOrganizationId, signOut } = useSession();
  const config = usePortalConfig();
  const pathname = usePathname();
  const inConsole = isConsolePath(pathname);
  const customerNav = customerNavigation(me);
  const partnerNav = partnerNavigation(me);
  const current = me.organizations.find((o) => o.id === organizationId);
  const hasBoth = customerNav.length > 0 && partnerNav.length > 0;

  return (
    <>
      <a className="skip-link" href="#main">Saltar al contenido</a>
      <header className="topbar">
        <div className="topbar-row">
          <Link className="brand" href={inConsole ? "/portal/admin" : "/portal"}>
            <span className="brand-mark" aria-hidden="true" />
            {config.brand.name}
            <span className="area-tag">{inConsole ? "Consola del partner" : "Portal de autoservicio"}</span>
          </Link>
          <div className="topbar-actions">
            {hasBoth && (
              <div className="area-switch" role="group" aria-label="Cambiar de área">
                <Link href="/portal" aria-current={!inConsole ? "page" : undefined}>Portal cliente</Link>
                <Link href="/portal/admin" aria-current={inConsole ? "page" : undefined}>Consola partner</Link>
              </div>
            )}
            {!inConsole && current && <CartBadge />}
            <Menu label={<><User size={16} aria-hidden="true" /> {me.name ?? "Mi cuenta"}</>}>
              <div className="user-menu-panel">
                {me.organizations.length > 1 && (
                  <label>
                    Organización
                    <select value={organizationId ?? ""} onChange={(e) => setOrganizationId(e.target.value)}>
                      {me.organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
                    </select>
                  </label>
                )}
                {current && <p className="muted">Cliente: <strong>{current.name}</strong><br />Rol: {current.role === "CustomerAdmin" ? "Administrador" : "Usuario"}</p>}
                {me.isPartnerStaff && <p className="muted">Equipo del partner: {me.partnerRoles.join(", ")}</p>}
                <button onClick={signOut}><LogOut size={16} aria-hidden="true" /> Cerrar sesión</button>
              </div>
            </Menu>
          </div>
        </div>
        {!inConsole && customerNav.length > 0 && (
          <nav className="tabs" aria-label="Portal de autoservicio">
            {customerNav.map((item) => (
              <Link key={item.href} href={item.href} aria-current={pathname === item.href ? "page" : undefined}>{item.label}</Link>
            ))}
          </nav>
        )}
      </header>
      {inConsole ? (
        <div className="console">
          <nav className="sidebar" aria-label="Consola del partner">
            {partnerNav.map((item) => (
              <Link key={item.href} href={item.href} aria-current={pathname === item.href ? "page" : undefined}>
                <strong>{item.label}</strong>
                {item.description && <span>{item.description}</span>}
              </Link>
            ))}
          </nav>
          <main id="main" className="content">{children}</main>
        </div>
      ) : (
        <main id="main" className="content">{children}</main>
      )}
    </>
  );
}
