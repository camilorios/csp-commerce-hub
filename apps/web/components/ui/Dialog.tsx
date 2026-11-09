"use client";

import { X } from "lucide-react";
import { useTranslations } from "next-intl";
import { useEffect, useRef, type ReactNode } from "react";

/**
 * Modal built on the native <dialog> (Diagnóstico A11Y-01): showModal() traps focus and makes the page inert, Escape
 * closes it and focus returns to the opener. When `dirty`, closing (button, Escape or backdrop) asks to discard first.
 */
export function Dialog({ title, open, onClose, dirty = false, variant = "drawer", wide = false, children }: {
  title: string; open: boolean; onClose: () => void; dirty?: boolean; variant?: "drawer" | "center"; wide?: boolean; children: ReactNode;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  const opener = useRef<Element | null>(null);
  const t = useTranslations("common");

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    if (open && !dialog.open) {
      opener.current = document.activeElement;
      dialog.showModal?.();
      if (!dialog.showModal) dialog.setAttribute("open", "");
    } else if (!open && dialog.open) {
      dialog.close?.();
      if (!dialog.close) dialog.removeAttribute("open");
      (opener.current as HTMLElement | null)?.focus?.();
    }
  }, [open]);

  function requestClose() {
    if (dirty && !window.confirm(t("discardChanges"))) return;
    onClose();
  }

  return (
    <dialog
      ref={ref}
      className={`dialog ${variant}${wide ? " wide" : ""}`}
      aria-labelledby="dialog-title"
      onCancel={(e) => { e.preventDefault(); requestClose(); }}
      onClick={(e) => { if (e.target === ref.current) requestClose(); }}
    >
      {open && (
        <div className="dialog-body">
          <header className="dialog-head">
            <h2 id="dialog-title">{title}</h2>
            <button type="button" className="icon-button" aria-label={t("close")} onClick={requestClose}><X size={18} aria-hidden="true" /></button>
          </header>
          {children}
        </div>
      )}
    </dialog>
  );
}
