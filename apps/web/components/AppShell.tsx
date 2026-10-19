"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";
import { roleLabel } from "../lib/format";
import { navigationFor } from "../lib/navigation";
import { useSession } from "../lib/session";
import { usePortalConfig } from "./Providers";

export function AppShell({ children }: { children: ReactNode }) {
  const { me, organizationId, setOrganizationId, signOut } = useSession();
  const config = usePortalConfig();
  const pathname = usePathname();
  const current = me.organizations.find((o) => o.id === organizationId);

  return (
    <>
      <a className="skip-link" href="#main">Saltar al contenido</a>
      <header className="shell-header">
        <Link className="brand" href="/portal">{config.brand.name}</Link>
        <nav className="shell-nav" aria-label="Principal">
          <ul>
            {navigationFor(me).map((item) => (
              <li key={item.href}>
                <Link href={item.href} aria-current={pathname === item.href ? "page" : undefined}>{item.label}</Link>
              </li>
            ))}
          </ul>
        </nav>
        <div className="shell-user">
          {me.organizations.length > 1 && (
            <label>
              Organización
              <select value={organizationId ?? ""} onChange={(e) => setOrganizationId(e.target.value)}>
                {me.organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
              </select>
            </label>
          )}
          {me.organizations.length === 1 && current && <span>{current.name}</span>}
          {current && <span className="badge">{roleLabel[current.role]}</span>}
          {me.isPartnerStaff && <span className="badge">Partner: {me.partnerRoles.join(", ")}</span>}
          <span className="muted">{me.name}</span>
          <button onClick={signOut}>Cerrar sesión</button>
        </div>
      </header>
      <main id="main" className="content">{children}</main>
    </>
  );
}
