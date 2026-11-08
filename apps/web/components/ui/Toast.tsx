"use client";

import { AlertTriangle, CheckCircle2, X } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from "react";

export interface ToastMessage {
  ok: boolean;
  text: string;
  action?: { href: string; label: string };
}

type Item = ToastMessage & { id: number };

const ToastContext = createContext<((t: ToastMessage) => void) | null>(null);

/** Shows a toast: success or error, optionally with a link (e.g. "Ver carrito →"). */
export function useToast() {
  const show = useContext(ToastContext);
  if (!show) throw new Error("useToast must be used inside <ToastProvider>.");
  return show;
}

export const TOAST_TIMEOUT_MS = 5000;

/**
 * Global toast queue (Diagnóstico UX-05): toasts sit in a corner instead of pushing content, close on their own after
 * 5 s (errors stay until dismissed) and have a close button; they are announced through an aria-live region.
 */
export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<Item[]>([]);
  const next = useRef(0);

  const dismiss = useCallback((id: number) => setItems((all) => all.filter((t) => t.id !== id)), []);
  const show = useCallback((t: ToastMessage) => {
    const id = ++next.current;
    setItems((all) => [...all.slice(-3), { ...t, id }]);
  }, []);

  return (
    <ToastContext.Provider value={show}>
      {children}
      <div className="toasts" role="status" aria-live="polite">
        {items.map((t) => <Toast key={t.id} item={t} onDismiss={() => dismiss(t.id)} />)}
      </div>
    </ToastContext.Provider>
  );
}

function Toast({ item, onDismiss }: { item: Item; onDismiss: () => void }) {
  const t = useTranslations("common");
  useEffect(() => {
    if (!item.ok) return;
    const timer = setTimeout(onDismiss, TOAST_TIMEOUT_MS);
    return () => clearTimeout(timer);
  }, [item.ok, onDismiss]);

  return (
    <div className={`toast ${item.ok ? "ok" : "bad"}`}>
      {item.ok ? <CheckCircle2 size={18} aria-hidden="true" /> : <AlertTriangle size={18} aria-hidden="true" />}
      <span>{item.text} {item.action && <Link href={item.action.href}>{item.action.label}</Link>}</span>
      <button type="button" className="icon-button" aria-label={t("closeNotice")} onClick={onDismiss}><X size={16} aria-hidden="true" /></button>
    </div>
  );
}
