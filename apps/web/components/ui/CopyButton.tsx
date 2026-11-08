"use client";

import { Check, Copy } from "lucide-react";
import { useTranslations } from "next-intl";
import { useEffect, useState } from "react";

export const COPIED_RESET_MS = 2000;

/** Copies a value to the clipboard and confirms it ("Copiado") for two seconds, announced to screen readers. */
export function CopyButton({ value, label }: { value: string; label?: string }) {
  const [state, setState] = useState<"idle" | "copied" | "failed">("idle");
  const t = useTranslations("common");

  useEffect(() => {
    if (state === "idle") return;
    const timer = setTimeout(() => setState("idle"), COPIED_RESET_MS);
    return () => clearTimeout(timer);
  }, [state]);

  async function copy() {
    try {
      await navigator.clipboard.writeText(value);
      setState("copied");
    } catch {
      setState("failed");
    }
  }

  return (
    <>
      <button type="button" className="button" onClick={() => void copy()}>
        {state === "copied" ? <Check size={16} aria-hidden="true" /> : <Copy size={16} aria-hidden="true" />}
        {state === "copied" ? t("copied") : label ?? t("copy")}
      </button>
      <span className="sr-only" aria-live="polite">
        {state === "copied" ? t("copiedToClipboard") : ""}
      </span>
      {state === "failed" && <span className="field-error" role="alert">{t("copyFailed")}</span>}
    </>
  );
}
