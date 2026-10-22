"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useEffect, useState, type ReactNode } from "react";
import { customerNavigation, isConsolePath, partnerNavigation } from "../lib/navigation";
import { useSession } from "../lib/session";
import { usePortalConfig } from "./Providers";

/** Broadcast after something is added to the cart so the header badge refreshes. */
export const CART_CHANGED = "cspch:cart-changed";
export const notifyCartChanged = () => window.dispatchEvent(new Event(CART_CHANGED));

function CartBadge() {
  const { api, organizationId } = useSession();
  const [count, setCount] = useState(0);

  useEffect(() => {
    if (!organizationId) return;
    let cancelled = false;
    const load = () => api.orders(organizationId, "Draft").then(
      (drafts) => { if (!cancelled) setCount(drafts[0]?.lines.length ?? 0); },
      () => { /* badge is best effort */ },
    );
    void load();
    window.addEventListener(CART_CHANGED, load);
    return () => { cancelled = true; window.removeEventListener(CART_CHANGED, load); };
  }, [api, organizationId]);

  return (
    <Link href="/portal/cart" className="cart-link" aria-label={`Carrito, ${count} productos`}>
      <svg width="20" height="20" viewBox="0 0 24 24" aria-hidden="true"><path fill="currentColor" d="M7 18a2 2 0 1 0 0 4 2 2 0 0 0 0-4Zm10 0a2 2 0 1 0 0 4 2 2 0 0 0 0-4ZM6.2 6l.6 3h12.4l-1.6 6H8.3L5.6 3H2V1h5.2l.6 3H22l-3 10H8l-.4-2" /></svg>
      Carrito{count > 0 && <span className="count">{count}</span>}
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
            <details className="user-menu">
              <summary>{me.name ?? "Mi cuenta"}</summary>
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
                <button onClick={signOut}>Cerrar sesión</button>
              </div>
            </details>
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
