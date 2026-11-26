"use client";

import { useQuery } from "@tanstack/react-query";
import { Building2, CornerDownLeft, FileText, Package, Search, Compass } from "lucide-react";
import { usePathname, useRouter } from "next/navigation";
import { useTranslations } from "next-intl";
import { useCallback, useEffect, useId, useMemo, useRef, useState, type KeyboardEvent as ReactKeyboardEvent } from "react";
import { isConsolePath, navigationFor } from "../../lib/navigation";
import { isPartnerManager } from "../../lib/permissions";
import { paletteResults, type PaletteGroup, type PaletteItem } from "../../lib/palette";
import { useSession } from "../../lib/session";
import styles from "./CommandPalette.module.css";

/** Event that opens the palette from a button (the top bar's «Buscar · Ctrl K»). */
export const OPEN_PALETTE_EVENT = "cspch:open-palette";
export const openCommandPalette = () => window.dispatchEvent(new Event(OPEN_PALETTE_EVENT));

const groupIcons = { navigation: Compass, customers: Building2, orders: FileText, subscriptions: Package } as const;

/** True for Ctrl K (Windows, Linux) and Cmd K (macOS). */
export const isPaletteShortcut = (e: Pick<KeyboardEvent, "key" | "ctrlKey" | "metaKey" | "altKey" | "shiftKey">) =>
  (e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.key.toLowerCase() === "k";

/**
 * CSPHUB-UI Fase 2: global search with Ctrl K / Cmd K. A modal dialog (focus trapped, Esc closes and returns focus to
 * where it was) with a combobox whose options are announced through aria-activedescendant and moved with the arrows.
 * It searches only existing read endpoints: customers (the organizations API for partner managers, the user's own
 * companies otherwise), orders and subscriptions of the selected company, the partner's review queue, and the sections
 * the user can open.
 */
export function CommandPalette() {
  const [open, setOpen] = useState(false);
  const returnFocus = useRef<HTMLElement | null>(null);

  const show = useCallback(() => {
    returnFocus.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    setOpen(true);
  }, []);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (isPaletteShortcut(e)) {
        e.preventDefault();
        show();
      }
    };
    window.addEventListener("keydown", onKey);
    window.addEventListener(OPEN_PALETTE_EVENT, show);
    return () => {
      window.removeEventListener("keydown", onKey);
      window.removeEventListener(OPEN_PALETTE_EVENT, show);
    };
  }, [show]);

  const close = useCallback(() => {
    setOpen(false);
    const target = returnFocus.current;
    // After the dialog unmounts, so the focus lands on the trigger (or wherever it was).
    setTimeout(() => target?.focus(), 0);
  }, []);

  return open ? <PaletteDialog onClose={close} /> : null;
}

function PaletteDialog({ onClose }: { onClose: () => void }) {
  const { api, me, organizationId, setOrganizationId } = useSession();
  const t = useTranslations("palette");
  const nav = useTranslations("nav");
  const router = useRouter();
  const pathname = usePathname();
  const ids = { title: useId(), list: useId(), hint: useId() };
  const dialogRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const [query, setQuery] = useState("");
  const [debounced, setDebounced] = useState("");
  const [active, setActive] = useState(0);
  const manager = isPartnerManager(me);
  const inConsole = isConsolePath(pathname);

  useEffect(() => {
    inputRef.current?.focus();
  }, []);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(query.trim()), 200);
    return () => clearTimeout(timer);
  }, [query]);

  // Existing read endpoints only. Customers: the organizations API (partner managers) once two letters are typed.
  const orgs = useQuery({
    queryKey: ["paletteOrgs", debounced], queryFn: () => api.organizations(debounced),
    enabled: manager && debounced.length >= 2, staleTime: 30_000, retry: false,
  });
  const orders = useQuery({
    queryKey: ["paletteOrders", organizationId], queryFn: () => api.orders(organizationId!),
    enabled: !!organizationId && debounced.length >= 2, staleTime: 30_000, retry: false,
  });
  const subscriptions = useQuery({
    queryKey: ["paletteSubscriptions", organizationId], queryFn: () => api.subscriptions(organizationId!),
    enabled: !!organizationId && debounced.length >= 2, staleTime: 60_000, retry: false,
  });
  const queue = useQuery({
    queryKey: ["paletteQueue"], queryFn: () => api.partnerQueue(),
    enabled: manager && debounced.length >= 2, staleTime: 30_000, retry: false,
  });

  const groups: PaletteGroup[] = useMemo(() => paletteResults({
    query: debounced,
    sections: navigationFor(me).map((i) => ({ href: i.href, label: nav(i.label), console: isConsolePath(i.href) })),
    preferConsole: inConsole,
    partnerCustomers: manager ? orgs.data?.items ?? [] : null,
    ownCompanies: me.organizations,
    orders: orders.data ?? [],
    queue: queue.data ?? [],
    subscriptions: subscriptions.data ?? [],
    labels: { companyHint: t("companyHint"), customerHint: t("customerHint"), queueHint: t("queueHint"), sectionConsole: t("sectionConsole"), sectionPortal: t("sectionPortal") },
  }), [debounced, me, nav, inConsole, manager, orgs.data, orders.data, queue.data, subscriptions.data, t]);

  const flat = groups.flatMap((g) => g.items);
  const current = flat[Math.min(active, flat.length - 1)] ?? null;
  const loading = debounced.length >= 2 && (orgs.isFetching || orders.isFetching || subscriptions.isFetching || queue.isFetching);
  const typing = query.trim() !== debounced;

  useEffect(() => {
    // A new query starts at the first result.
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setActive(0);
  }, [debounced]);

  const optionId = (item: PaletteItem) => `${ids.list}-${item.key}`;
  const activeId = current ? optionId(current) : undefined;

  useEffect(() => {
    if (activeId) document.getElementById(activeId)?.scrollIntoView?.({ block: "nearest" });
  }, [activeId]);

  function choose(item: PaletteItem) {
    if (item.organizationId && item.organizationId !== organizationId) setOrganizationId(item.organizationId);
    onClose();
    router.push(item.href);
  }

  function onKeyDown(e: ReactKeyboardEvent<HTMLDivElement>) {
    if (e.key === "Escape") {
      e.preventDefault();
      onClose();
      return;
    }
    if (e.key === "Tab") {
      // Focus trap: the dialog's focusable elements cycle among themselves.
      const focusable = [...(dialogRef.current?.querySelectorAll<HTMLElement>("input, button, [href], [tabindex]:not([tabindex='-1'])") ?? [])]
        .filter((el) => !el.hasAttribute("disabled"));
      if (focusable.length === 0) return;
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      if (e.shiftKey && document.activeElement === first) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
      return;
    }
    if (flat.length === 0) return;
    if (e.key === "ArrowDown") { e.preventDefault(); setActive((a) => (a + 1) % flat.length); }
    else if (e.key === "ArrowUp") { e.preventDefault(); setActive((a) => (a - 1 + flat.length) % flat.length); }
    else if (e.key === "Home" && e.ctrlKey) { e.preventDefault(); setActive(0); }
    else if (e.key === "End" && e.ctrlKey) { e.preventDefault(); setActive(flat.length - 1); }
    else if (e.key === "Enter" && current) { e.preventDefault(); choose(current); }
  }

  const status = typing || loading ? t("searching")
    : flat.length === 0 ? (debounced.length > 0 ? t("noResults", { query: debounced }) : t("emptyHint"))
      : t("resultCount", { count: flat.length });

  return (
    <div className={styles.overlay} onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div ref={dialogRef} role="dialog" aria-modal={true} aria-labelledby={ids.title} className={styles.dialog} onKeyDown={onKeyDown} data-testid="command-palette">
        <h2 id={ids.title} className="sr-only">{t("title")}</h2>
        <div className={styles.inputRow}>
          <Search size={18} aria-hidden="true" className={styles.searchIcon} />
          <input ref={inputRef} className={styles.input} type="text" role="combobox" aria-expanded={flat.length > 0} aria-controls={ids.list}
            aria-autocomplete="list" aria-activedescendant={current ? optionId(current) : undefined} aria-describedby={ids.hint}
            aria-label={t("inputLabel")} placeholder={manager ? t("placeholderPartner") : t("placeholder")} value={query}
            onChange={(e) => setQuery(e.target.value)} autoComplete="off" spellCheck={false} />
          <button type="button" className={styles.esc} onClick={onClose}>{t("close")}<span className="sr-only"> {t("closeKey")}</span></button>
        </div>
        <div id={ids.list} role="listbox" aria-label={t("results")} className={styles.list}>
          {groups.map((g) => {
            const Icon = groupIcons[g.kind];
            return (
              <div key={g.kind} role="group" aria-labelledby={`${ids.list}-${g.kind}`} className={styles.group}>
                <p id={`${ids.list}-${g.kind}`} className={styles.groupLabel} role="presentation">{t(`group.${g.kind}`)}</p>
                {g.items.map((item) => {
                  const selected = current?.key === item.key;
                  return (
                    <div key={item.key} id={optionId(item)} role="option" aria-selected={selected} className={styles.option}
                      onMouseMove={() => setActive(flat.indexOf(item))} onClick={() => choose(item)}>
                      <Icon size={16} aria-hidden="true" className={styles.optionIcon} />
                      <span className={styles.optionText}>
                        <span className={styles.optionLabel}>{item.label}</span>
                        {item.hint && <span className={styles.optionHint}>{item.hint}</span>}
                      </span>
                      {selected && <CornerDownLeft size={14} aria-hidden="true" className={styles.enter} />}
                    </div>
                  );
                })}
              </div>
            );
          })}
        </div>
        <p id={ids.hint} className={styles.footer} role="status" aria-live="polite">
          <span>{status}</span>
          <span className={styles.keys} aria-hidden="true">{t("keysHint")}</span>
        </p>
      </div>
    </div>
  );
}
