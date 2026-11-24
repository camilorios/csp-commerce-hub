"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import { useTranslations } from "next-intl";
import { useEffect, useId, useRef, useState, type ReactNode } from "react";
import { customerNavigation, isConsolePath, partnerNavigation } from "../lib/navigation";
import { ChevronDown, LogOut, ShoppingCart, User } from "lucide-react";
import { useCartCount } from "../lib/queries";
import { useLabels } from "../lib/i18n";
import { LanguageSwitcher } from "./LanguageSwitcher";
import { Menu } from "./ui/Menu";
import { SupportChat } from "./support/SupportChat";
import { useSession } from "../lib/session";
import { usePortalConfig } from "./Providers";
import { Wordmark } from "./Wordmark";
import { ConsoleShell } from "./shell/ConsoleShell";

export function CartBadge() {
  const count = useCartCount();
  const t = useTranslations("shell");
  return (
    // The accessible name starts with the visible text ("Carrito 2") and the rest is visually hidden, so voice control
    // users can say what they see (WCAG 2.5.3, axe label-content-name-mismatch, Diagnóstico 4.6).
    <Link href="/portal/cart" className="cart-link">
      <ShoppingCart size={20} aria-hidden="true" />
      <span className="cart-text">{t("cart")}</span>{" "}
      {count > 0 && <span className="count">{count}</span>}{" "}
      <span className="sr-only">{t("cartState", { count })}</span>
    </Link>
  );
}

/**
 * The portal's frame. CSPHUB-UI-05/06: with PORTAL_UI_SHELL=v2 the console uses ConsoleShell (and the self-service
 * portal its own shell); v1 keeps the blue header with tabs below.
 */
export function AppShell({ children }: { children: ReactNode }) {
  const config = usePortalConfig();
  const pathname = usePathname();
  if (config.uiShell === "v2" && isConsolePath(pathname)) return <ConsoleShell>{children}</ConsoleShell>;
  return <AppShellV1>{children}</AppShellV1>;
}

function AppShellV1({ children }: { children: ReactNode }) {
  const { me, organizationId, setOrganizationId, signOut } = useSession();
  const config = usePortalConfig();
  const t = useTranslations("shell");
  const nav = useTranslations("nav");
  const labels = useLabels();
  const pathname = usePathname();
  const inConsole = isConsolePath(pathname);
  const customerNav = customerNavigation(me);
  const partnerNav = partnerNavigation(me);
  const current = me.organizations.find((o) => o.id === organizationId);
  const hasBoth = customerNav.length > 0 && partnerNav.length > 0;
  // Console sections on small screens: one compact disclosure instead of a row of tabs (brand refresh).
  const [sectionsOpen, setSectionsOpen] = useState(false);
  const sectionsId = useId();
  const currentSection = [...partnerNav].sort((a, b) => b.href.length - a.href.length)
    .find((item) => pathname === item.href || pathname.startsWith(`${item.href}/`)) ?? partnerNav[0];
  // Customer tabs scroll sideways on phones: keep the current one in view.
  const tabs = useRef<HTMLElement>(null);
  useEffect(() => {
    const nav = tabs.current;
    const active = nav?.querySelector<HTMLElement>("[aria-current='page']");
    if (!nav || !active || nav.scrollWidth <= nav.clientWidth) return;
    nav.scrollLeft = Math.max(0, active.offsetLeft - (nav.clientWidth - active.offsetWidth) / 2);
  }, [pathname]);

  return (
    <>
      <a className="skip-link" href="#main">{t("skipToContent")}</a>
      <header className="topbar">
        <div className="topbar-row">
          <Link className="brand" href={inConsole ? "/portal/admin" : "/portal"}>
            <Wordmark brand={config.brand} />
            <span className="area-tag">{inConsole ? t("partnerConsole") : t("selfService")}</span>
          </Link>
          <div className="topbar-actions">
            {hasBoth && (
              <div className="area-switch" role="group" aria-label={t("switchArea")}>
                {/* PROV-RETRY-01: partner roles only apply in the console, so its header no longer offers the customer portal. */}
                {!inConsole && <Link href="/portal" aria-current="page">{t("customerPortal")}</Link>}
                <Link href="/portal/admin" aria-current={inConsole ? "page" : undefined}>{t("partnerConsoleShort")}</Link>
              </div>
            )}
            <LanguageSwitcher />
            {!inConsole && current && <CartBadge />}
            <Menu label={<><User size={16} aria-hidden="true" /> <span className="menu-name">{me.name ?? t("myAccount")}</span></>}>
              <div className="user-menu-panel">
                {me.organizations.length > 1 && (
                  <label>
                    {t("organization")}
                    <select value={organizationId ?? ""} onChange={(e) => setOrganizationId(e.target.value)}>
                      {me.organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
                    </select>
                  </label>
                )}
                {current && <p className="muted">{t("customer")} <strong>{current.name}</strong><br />{t("role", { role: labels.role(current.role) })}</p>}
                {me.isPartnerStaff && <p className="muted">{t("partnerTeam", { roles: me.partnerRoles.join(", ") })}</p>}
                <button onClick={signOut}><LogOut size={16} aria-hidden="true" /> {t("signOut")}</button>
              </div>
            </Menu>
          </div>
        </div>
        {!inConsole && customerNav.length > 0 && (
          <nav className="tabs" aria-label={t("selfService")} ref={tabs}>
            {customerNav.map((item) => (
              <Link key={item.href} href={item.href} aria-current={pathname === item.href ? "page" : undefined}>{nav(item.label)}</Link>
            ))}
          </nav>
        )}
      </header>
      {inConsole ? (
        <div className="console">
          <nav className="sidebar" aria-label={t("partnerConsole")} data-open={sectionsOpen}>
            {currentSection && (
              <button type="button" className="sidebar-toggle" aria-expanded={sectionsOpen} aria-controls={sectionsId}
                onClick={() => setSectionsOpen(!sectionsOpen)}>
                <span><span className="eyebrow">{t("consoleSections")}</span> <strong>{nav(currentSection.label)}</strong></span>
                <ChevronDown size={18} aria-hidden="true" />
              </button>
            )}
            <div className="sidebar-list" id={sectionsId}>
              {partnerNav.map((item) => (
                <Link key={item.href} href={item.href} aria-current={pathname === item.href ? "page" : undefined}
                  onClick={() => setSectionsOpen(false)}>
                  <strong>{nav(item.label)}</strong>
                  {item.description && <span>{nav(item.description)}</span>}
                </Link>
              ))}
            </div>
          </nav>
          <main id="main" className="content">{children}</main>
        </div>
      ) : (
        <main id="main" className="content">{children}</main>
      )}
      {!inConsole && current && <SupportChat />}
    </>
  );
}
