"use client";

import { useTranslations } from "next-intl";
import { useState, type ReactNode } from "react";
import { Dialog } from "./Dialog";

/**
 * Confirmation for irreversible actions (Diagnóstico UX-06): explains the consequences and, when `acknowledge` is
 * given, requires ticking it (e.g. accepting the terms) before confirming.
 */
export function ConfirmDialog({ title, open, confirmLabel, cancelLabel, danger = false, acknowledge, busy = false, wide = false, onConfirm, onClose, children }: {
  title: string; open: boolean; confirmLabel: string; cancelLabel?: string; danger?: boolean; acknowledge?: string; busy?: boolean; wide?: boolean;
  onConfirm: () => void; onClose: () => void; children: ReactNode;
}) {
  const [accepted, setAccepted] = useState(false);
  const t = useTranslations("common");
  return (
    <Dialog title={title} open={open} onClose={() => { setAccepted(false); onClose(); }} variant="center" wide={wide}>
      <div className="confirm-body">
        {children}
        {acknowledge && (
          <label className="check">
            <input type="checkbox" checked={accepted} onChange={(e) => setAccepted(e.target.checked)} /> {acknowledge}
          </label>
        )}
        <div className="actions">
          <button className={danger ? "danger" : "primary"} disabled={busy || (!!acknowledge && !accepted)} onClick={onConfirm}>{confirmLabel}</button>
          <button type="button" onClick={() => { setAccepted(false); onClose(); }}>{cancelLabel ?? t("back")}</button>
        </div>
        {/* CSPHUB-UI-10: a disabled confirmation says why. */}
        {acknowledge && !accepted && !busy && <p className="muted small">{t("acknowledgeToContinue")}</p>}
      </div>
    </Dialog>
  );
}
