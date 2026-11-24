"use client";

import { LogOut, MoreHorizontal, Search, User } from "lucide-react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useTranslations } from "next-intl";
import { useId, useState, type ReactNode } from "react";
import { useLabels } from "../../lib/i18n";
import { currentItem, customerGroups, customerNavigation, groupNavigation, MARKETPLACE_PATH, MY_CASES_PATH, partnerNavigation, type NavGroup } from "../../lib/navigation";
import { useSession } from "../../lib/session";
import { LanguageSwitcher } from "../LanguageSwitcher";
import { usePortalConfig } from "../Providers";
import { SupportChat } from "../support/SupportChat";
import { Menu } from "../ui/Menu";
import { Wordmark } from "../Wordmark";
import { CartBadge } from "./CartBadge";
import { navIcons } from "./navIcons";
import styles from "./CustomerShell.module.css";

/** The five main destinations of the bottom bar on phones (CSPHUB-UI-06); «Más» stays in the user menu there. */
const primary: { group: NavGroup; href: string; icon: keyof typeof navIcons }[] = [
  { group: "home", href: "/portal", icon: "home" },
  { group: "buy", href: MARKETPLACE_PATH, icon: "marketplace" },
  { group: "subscriptions", href: "/portal/subscriptions", icon: "subscriptions" },
  { group: "statements", href: "/portal/statements", icon: "statements" },
  { group: "help", href: MY_CASES_PATH, icon: "myCases" },
];

/** Which group a path is in: the item's group, or «Comprar» for the catalog's sub-pages (compare, product sheet). */
function groupOf(pathname: string, items: ReturnType<typeof customerNavigation>): NavGroup | undefined {
  if (pathname.startsWith(MARKETPLACE_PATH)) return "buy";
  return currentItem(items, pathname)?.group;
}

/**
 * CSPHUB-UI-06: the self-service portal's shell (PORTAL_UI_SHELL=v2). Same visual language as the console but simpler:
 * a 56 px top bar in the partner's --brand with the company selector in view, search, ES/EN, cart and user (and the
 * console link only for partner staff); a white 248 px sidebar on desktop and a fixed bottom bar of five destinations on
 * phones (≤ 768 px), where the header never grows past 56 px.
 */
export function CustomerShell({ children }: { children: ReactNode }) {
  const { me, organizationId, setOrganizationId, signOut } = useSession();
  const config = usePortalConfig();
  const t = useTranslations("customerShell");
  const shell = useTranslations("shell");
  const nav = useTranslations("nav");
  const groups = useTranslations("navGroups");
  const labels = useLabels();
  const pathname = usePathname();
  const router = useRouter();
  const [term, setTerm] = useState("");
  const orgId = useId();
  const searchId = useId();
  const items = customerNavigation(me);
  const grouped = groupNavigation(items, customerGroups);
  const current = currentItem(items, pathname);
  const currentGroup = groupOf(pathname, items);
  const org = me.organizations.find((o) => o.id === organizationId);
  const toConsole = partnerNavigation(me).length > 0;
  const secondary = items.filter((i) => !primary.some((p) => p.href === i.href));

  return (
    <div className={styles.shell}>
      <a className="skip-link" href="#main">{shell("skipToContent")}</a>
      <header className={styles.topbar} data-shell="customer">
        <Link className={styles.brand} href="/portal">
          <Wordmark brand={config.brand} />
          <span className={styles.areaTag}>{shell("selfService")}</span>
        </Link>
        {me.organizations.length > 1 ? (
          <div className={styles.org}>
            <label htmlFor={orgId} className="sr-only">{t("company")}</label>
            <select id={orgId} value={organizationId ?? ""} onChange={(e) => setOrganizationId(e.target.value)}>
              {me.organizations.map((o) => <option key={o.id} value={o.id}>{o.name}</option>)}
            </select>
          </div>
        ) : org && <span className={styles.orgName} title={t("company")}>{org.name}</span>}
        <form role="search" className={styles.search} onSubmit={(e) => { e.preventDefault(); if (term.trim()) router.push(`${MARKETPLACE_PATH}?q=${encodeURIComponent(term.trim())}`); }}>
          <label htmlFor={searchId} className="sr-only">{t("searchLabel")}</label>
          <Search size={16} aria-hidden="true" className={styles.searchIcon} />
          <input id={searchId} type="search" value={term} placeholder={t("searchPlaceholder")} onChange={(e) => setTerm(e.target.value)} />
        </form>
        <div className={styles.actions}>
          <div className={styles.lang}><LanguageSwitcher /></div>
          {org && <CartBadge className={styles.cart} />}
          <Menu label={<><User size={16} aria-hidden="true" /> <span className={styles.userName}>{me.name ?? shell("myAccount")}</span></>}>
            <div className="user-menu-panel">
              {org && <p className="muted">{shell("customer")} <strong>{org.name}</strong><br />{shell("role", { role: labels.role(org.role) })}</p>}
              <div className={styles.menuLang}><LanguageSwitcher /></div>
              {secondary.length > 0 && (
                <nav aria-label={t("more")} className={styles.more}>
                  <p className={styles.moreLabel}><MoreHorizontal size={14} aria-hidden="true" /> {t("more")}</p>
                  {secondary.map((i) => <Link key={i.href} href={i.href} aria-current={current?.href === i.href ? "page" : undefined}>{nav(i.label)}</Link>)}
                </nav>
              )}
              {toConsole && <Link href="/portal/admin">{t("toConsole")}</Link>}
              <button onClick={signOut}><LogOut size={16} aria-hidden="true" /> {shell("signOut")}</button>
            </div>
          </Menu>
        </div>
      </header>
      <div className={styles.body}>
        {items.length > 0 && (
          <nav className={styles.sidebar} aria-label={shell("selfService")}>
            {grouped.map(({ group, items: groupItems }) => (
              <div key={group} className={styles.group}>
                {groupItems.length > 1 && <p className={styles.groupLabel} id={`${orgId}-${group}`}>{groups(group)}</p>}
                <ul aria-labelledby={groupItems.length > 1 ? `${orgId}-${group}` : undefined}>
                  {groupItems.map((item) => {
                    const Icon = navIcons[item.label];
                    return (
                      <li key={item.href}>
                        <Link href={item.href} className={styles.item} aria-current={current?.href === item.href ? "page" : undefined}>
                          {Icon && <Icon size={18} aria-hidden="true" />}
                          <span>{nav(item.label)}</span>
                        </Link>
                      </li>
                    );
                  })}
                </ul>
              </div>
            ))}
          </nav>
        )}
        <main id="main" className={`content ${styles.main}`}>{children}</main>
      </div>
      {items.length > 0 && (
        <nav className={styles.bottom} aria-label={t("mainDestinations")}>
          <ul>
            {primary.map((p) => {
              const Icon = navIcons[p.icon]!;
              return (
                <li key={p.group}>
                  <Link href={p.href} aria-current={currentGroup === p.group ? "page" : undefined}>
                    <Icon size={20} aria-hidden="true" />
                    <span>{groups(p.group)}</span>
                  </Link>
                </li>
              );
            })}
          </ul>
        </nav>
      )}
      {org && <SupportChat />}
    </div>
  );
}
