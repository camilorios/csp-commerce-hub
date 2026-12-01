"use client";

import { useQuery } from "@tanstack/react-query";
import { LogOut, Menu as MenuIcon, Search, User, X } from "lucide-react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useTranslations } from "next-intl";
import { useEffect, useId, useState, type ReactNode } from "react";
import { isSimulatedAuth } from "../../lib/config";
import { useFormat } from "../../lib/i18n";
import { currentItem, customerNavigation, groupNavigation, partnerGroups, partnerNavigation, partnerOrder } from "../../lib/navigation";
import { isFinance, isPartnerManager } from "../../lib/permissions";
import { useSession } from "../../lib/session";
import type { PartnerCenterWriteMode, SyncRun } from "../../lib/types";
import { LanguageSwitcher } from "../LanguageSwitcher";
import { PaletteTrigger } from "../search/PaletteTrigger";
import { usePortalConfig } from "../Providers";
import { Menu } from "../ui/Menu";
import { Wordmark } from "../Wordmark";
import { navIcons } from "./navIcons";
import styles from "./ConsoleShell.module.css";

/** Customers by name from the existing organizations API (CSPHUB-UI-05). The global search (Ctrl K) is PaletteTrigger. */
function CustomerSearch({ id }: { id: string }) {
  const { api, me } = useSession();
  const t = useTranslations("consoleShell");
  const router = useRouter();
  const [term, setTerm] = useState("");
  const [debounced, setDebounced] = useState("");
  const listId = useId();
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(term.trim()), 250);
    return () => clearTimeout(timer);
  }, [term]);
  const enabled = isPartnerManager(me) && debounced.length >= 2;
  const results = useQuery({ queryKey: ["shellOrgSearch", debounced], queryFn: () => api.organizations(debounced), enabled, staleTime: 30_000 });
  const matches = enabled ? results.data?.items.slice(0, 6) ?? [] : [];
  if (!isPartnerManager(me)) return null;
  const go = (q: string) => {
    setTerm("");
    router.push(`/portal/admin/organizations?q=${encodeURIComponent(q)}`);
  };
  return (
    <form role="search" className={styles.search} onSubmit={(e) => { e.preventDefault(); if (term.trim()) go(term.trim()); }}>
      <label htmlFor={id} className="sr-only">{t("searchLabel")}</label>
      <Search size={16} aria-hidden="true" className={styles.searchIcon} />
      <input id={id} type="search" value={term} placeholder={t("searchPlaceholder")} autoComplete="off" aria-describedby={matches.length ? listId : undefined}
        onChange={(e) => setTerm(e.target.value)} />
      {matches.length > 0 && term.trim().length >= 2 && (
        <ul id={listId} className={styles.results} aria-label={t("searchResults")}>
          {matches.map((o) => (
            <li key={o.id}><Link href={`/portal/admin/organizations?q=${encodeURIComponent(o.name)}`} onClick={() => setTerm("")}>{o.name}</Link></li>
          ))}
        </ul>
      )}
    </form>
  );
}

/** "Última sincronización con Partner Center" from the existing sync runs API (partner managers only). */
function LastSync() {
  const { api, me } = useSession();
  const t = useTranslations("consoleShell");
  const format = useFormat();
  const manager = isPartnerManager(me);
  const runs = useQuery({ queryKey: ["shellSyncRuns"], queryFn: () => api.syncRuns(), enabled: manager, staleTime: 60_000, retry: false });
  if (!manager) return null;
  const last: SyncRun | undefined = [...(runs.data ?? [])].sort((a, b) => (b.completedAt ?? b.createdAt).localeCompare(a.completedAt ?? a.createdAt))[0];
  return (
    <p className={styles.lastSync}>
      <span className={styles.lastSyncLabel}>{t("lastSync")}</span>
      {runs.isPending ? t("lastSyncLoading") : last
        ? <Link href="/portal/admin/sync">{t("lastSyncValue", { date: format.dateTime(last.completedAt ?? last.createdAt), status: t(`syncStatus.${last.status}`) })}</Link>
        : t("lastSyncNever")}
    </p>
  );
}

/**
 * PC-MODE-BADGE-01: Partner Center write mode next to DEV (Live limited to the allowlist, simulated, or no writes), from
 * the read-only API; any partner role. Never shows tenant IDs: only how many customers are allowlisted.
 */
export function PartnerCenterModeBadge({ className, inMenu = false }: { className?: string; inMenu?: boolean }) {
  const { api, me } = useSession();
  const t = useTranslations("consoleShell.pcMode");
  const mode = useQuery({ queryKey: ["shellPartnerCenterWriteMode"], queryFn: () => api.partnerCenterWriteMode(), enabled: me.isPartnerStaff, staleTime: 5 * 60_000, retry: false });
  const m: PartnerCenterWriteMode | undefined = mode.data;
  if (!me.isPartnerStaff || !m) return null;
  const yes = (v: boolean) => (v ? "yes" : "no");
  const title = [
    t(`description.${m.mode}`, { count: m.allowlistedTenants }),
    // PROV-AUTO-03: how many of them an active self-service portal authorizes (never their IDs).
    m.mode === "Live" && m.allowActiveSelfServicePortals ? t("portals", { count: m.activePortalTenants }) : null,
    m.mode === "Live" ? t("attestation", { accepted: yes(m.attestationAccepted) }) : null,
    m.mode === "Live" ? t("autoProvision", { on: yes(m.autoProvision) }) : null,
    m.integrationEnabled ? null : t("integrationOff"),
  ].filter(Boolean).join(" ");
  return (
    <span className={`${styles.pcMode}${className ? ` ${className}` : ""}`} data-mode={m.mode} title={title} data-testid={inMenu ? "pc-write-mode-menu" : "pc-write-mode"}>
      <span className={styles.pcModeDot} aria-hidden="true" />
      <span className="sr-only">{t("label")} </span>
      <span className={styles.pcModeTag} aria-hidden="true">{t("tag")}</span>
      <span>{t(`short.${m.mode}`)}</span>
      {m.mode === "Live" && <span className={styles.pcModeDetail}>{t("allowlist", { count: m.allowlistedTenants })}</span>}
    </span>
  );
}

/**
 * CSPHUB-UI-05: the partner console shell (PORTAL_UI_SHELL=v2). Dark 56 px top bar (brand, customer search, environment
 * badge, ES/EN, user with role, switch to the customer portal), white 248 px sidebar with the role-filtered groups and
 * the last Partner Center sync; on phones the sidebar opens from a button with aria-expanded.
 */
export function ConsoleShell({ children }: { children: ReactNode }) {
  const { me, signOut, api } = useSession();
  const config = usePortalConfig();
  const t = useTranslations("consoleShell");
  const shell = useTranslations("shell");
  const nav = useTranslations("nav");
  const groups = useTranslations("navGroups");
  const pathname = usePathname();
  const [open, setOpen] = useState(false);
  const sidebarId = useId();
  const searchId = useId();
  const searchMobileId = useId();
  const items = partnerNavigation(me);
  const grouped = groupNavigation(items, partnerGroups, partnerOrder);
  const current = currentItem(items, pathname);
  const hasCustomer = customerNavigation(me).length > 0;
  const manager = isPartnerManager(me);
  // Counters: «Aprobaciones» (the existing partner queue) and BILLING-COUNT-01 «Facturación» (unresolved lines of the latest
  // ingested Microsoft invoice), each only for the roles that see the item.
  const queue = useQuery({ queryKey: ["shellPartnerQueue"], queryFn: () => api.partnerQueue(), enabled: manager, staleTime: 60_000, retry: false });
  const finance = isFinance(me);
  const differences = useQuery({ queryKey: ["shellOpenDifferences"], queryFn: () => api.openDifferences(), enabled: finance, staleTime: 60_000, retry: false });
  const counts: Partial<Record<string, { count: number | undefined; label: string }>> = {
    "/portal/admin/approvals": { count: queue.data?.length, label: t("pending") },
    "/portal/admin/billing": { count: finance ? differences.data?.unresolvedLines : undefined, label: t("openDifferences", { count: differences.data?.unresolvedLines ?? 0 }) },
  };
  const env = isSimulatedAuth(config) ? "dev" : null;

  return (
    <div className={styles.shell}>
      <a className="skip-link" href="#main">{shell("skipToContent")}</a>
      <header className={styles.topbar} data-shell="console">
        <button type="button" className={styles.menuToggle} aria-expanded={open} aria-controls={sidebarId} onClick={() => setOpen(!open)}>
          {open ? <X size={20} aria-hidden="true" /> : <MenuIcon size={20} aria-hidden="true" />}
          <span className="sr-only">{t("menu")}</span>
        </button>
        <Link className={`brand ${styles.brand}`} href="/portal/admin">
          <Wordmark brand={config.brand} />
          <span className={styles.areaTag}>{shell("partnerConsole")}</span>
        </Link>
        <div className={styles.searchDesktop}><CustomerSearch id={searchId} /></div>
        <div className={styles.actions}>
          <PaletteTrigger className={styles.paletteTrigger} />
          {env && <span className={styles.env} title={t("envDevTitle")}>{t("envDev")}</span>}
          <PartnerCenterModeBadge className={styles.pcModeTopbar} />
          <div className={styles.lang}><LanguageSwitcher /></div>
          {hasCustomer && <Link className={styles.switch} href="/portal">{shell("customerPortal")}</Link>}
          <Menu label={<><User size={16} aria-hidden="true" /> <span className={styles.userName}>{me.name ?? shell("myAccount")}</span></>}>
            <div className="user-menu-panel">
              <p className="muted"><strong>{me.name}</strong><br />{t("roles", { roles: me.partnerRoles.map((r) => t(`role.${r as "PlatformAdmin"}`)).join(", ") })}</p>
              {hasCustomer && <Link href="/portal">{t("toCustomerPortal")}</Link>}
              <button onClick={signOut}><LogOut size={16} aria-hidden="true" /> {shell("signOut")}</button>
            </div>
          </Menu>
        </div>
      </header>
      <div className={styles.body}>
        <nav id={sidebarId} className={styles.sidebar} aria-label={shell("partnerConsole")} data-open={open}>
          <div className={styles.searchMobile}>
            <CustomerSearch id={searchMobileId} />
            <PaletteTrigger className={styles.paletteTriggerMobile} onOpen={() => setOpen(false)} />
            {/* Phones: the write mode moves into the menu so the 56 px bar keeps the brand and never wraps. */}
            <p className={styles.pcModeMobile}><PartnerCenterModeBadge inMenu /></p>
          </div>
          {grouped.map(({ group, items: groupItems }) => (
            <div key={group} className={styles.group}>
              <p className={styles.groupLabel} id={`${sidebarId}-${group}`}>{groups(group)}</p>
              <ul aria-labelledby={`${sidebarId}-${group}`}>
                {groupItems.map((item) => {
                  const Icon = navIcons[item.label];
                  const counter = counts[item.href];
                  const count = counter?.count;
                  return (
                    <li key={item.href}>
                      <Link href={item.href} className={styles.item} aria-current={current?.href === item.href ? "page" : undefined}
                        title={item.description ? nav(item.description) : undefined} onClick={() => setOpen(false)}>
                        {Icon && <Icon size={18} aria-hidden="true" />}
                        <span className={styles.itemLabel}>{nav(item.label)}</span>
                        {count != null && count > 0 && <span className={styles.count}>{count}<span className="sr-only"> {counter?.label}</span></span>}
                      </Link>
                    </li>
                  );
                })}
              </ul>
            </div>
          ))}
          <div className={styles.footer}><LastSync /></div>
        </nav>
        <main id="main" className={`content console-v2 ${styles.main}`}>{children}</main>
      </div>
    </div>
  );
}
