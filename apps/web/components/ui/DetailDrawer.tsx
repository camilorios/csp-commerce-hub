"use client";

import { X } from "lucide-react";
import { useTranslations } from "next-intl";
import { useEffect, useId, useRef, type KeyboardEvent, type ReactNode } from "react";
import { createPortal } from "react-dom";
import styles from "./DetailDrawer.module.css";

const FOCUSABLE = "a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex='-1']), summary";

/** True when the event happens inside a modal opened from the drawer (a ConfirmDialog): that modal handles it. */
const inNestedDialog = (target: EventTarget | null, panel: HTMLElement | null) => {
  const dialog = (target as HTMLElement | null)?.closest?.("dialog[open], [role='dialog']");
  return !!dialog && dialog !== panel && !!panel?.contains(dialog);
};

/**
 * CSPHUB-UI-04: side panel for the detail of a row. Right side, 400 px on desktop and full screen on phones; a modal
 * dialog (role="dialog", aria-modal, aria-labelledby) with focus trapped inside, closed with Esc, the close button or
 * the backdrop, and focus back on the control that opened it.
 */
export function DetailDrawer({ open, onClose, title, subtitle, children, footer }: {
  open: boolean; onClose: () => void; title: ReactNode; subtitle?: ReactNode; children: ReactNode; footer?: ReactNode;
}) {
  const t = useTranslations("common");
  const titleId = useId();
  const panel = useRef<HTMLDivElement>(null);
  const opener = useRef<HTMLElement | null>(null);
  const close = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;
    opener.current = document.activeElement as HTMLElement | null;
    close.current?.focus();
    return () => { opener.current?.focus?.(); };
  }, [open]);

  if (!open || typeof document === "undefined") return null;

  function onKeyDown(e: KeyboardEvent<HTMLDivElement>) {
    if (inNestedDialog(e.target, panel.current)) return;
    if (e.key === "Escape") {
      e.stopPropagation();
      onClose();
      return;
    }
    if (e.key !== "Tab" || !panel.current) return;
    const items = [...panel.current.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((el) => !el.closest("dialog:not([open])") && !el.hasAttribute("hidden"));
    if (items.length === 0) return;
    const first = items[0];
    const last = items[items.length - 1];
    if (e.shiftKey && document.activeElement === first) {
      e.preventDefault();
      last.focus();
    } else if (!e.shiftKey && document.activeElement === last) {
      e.preventDefault();
      first.focus();
    }
  }

  return createPortal(
    <div className={styles.backdrop} onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div ref={panel} className={styles.panel} role="dialog" aria-modal={true} aria-labelledby={titleId} onKeyDown={onKeyDown}>
        <header className={styles.head}>
          <div className={styles.titles}>
            <h2 id={titleId} className={styles.title}>{title}</h2>
            {subtitle && <div className={styles.subtitle}>{subtitle}</div>}
          </div>
          <button ref={close} type="button" className={styles.close} aria-label={t("close")} onClick={onClose}><X size={18} aria-hidden="true" /></button>
        </header>
        <div className={styles.body}>{children}</div>
        {footer && <footer className={styles.footer}>{footer}</footer>}
      </div>
    </div>,
    document.body,
  );
}
