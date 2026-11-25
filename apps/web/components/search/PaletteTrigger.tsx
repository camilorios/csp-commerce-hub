"use client";

import { Search } from "lucide-react";
import { useTranslations } from "next-intl";
import { openCommandPalette } from "./CommandPalette";
import styles from "./CommandPalette.module.css";

/** CSPHUB-UI Fase 2: button that opens the global search; it says its keyboard shortcut (Ctrl K, Cmd K on macOS). */
export function PaletteTrigger({ className = "", onOpen }: { className?: string; onOpen?: () => void }) {
  const t = useTranslations("palette");
  return (
    <button type="button" className={`${styles.trigger} ${className}`} aria-keyshortcuts="Control+K Meta+K" title={t("triggerTitle")}
      onClick={() => { onOpen?.(); openCommandPalette(); }}>
      <Search size={16} aria-hidden="true" />
      <span>{t("trigger")}</span>
      <kbd className={styles.kbd} aria-hidden="true">Ctrl K</kbd>
    </button>
  );
}
