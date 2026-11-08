"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import { useSession } from "../lib/session";
import { useErrorMessage } from "../lib/i18n";

/**
 * Opens a short form and sends a professional-services quote request to the partner. The partner follows it up
 * from the console (Cotizaciones). `details` pre-fills the summary of what the customer chose.
 */
export function QuoteButton({ subject, source, details, users, label }: {
  subject: string; source: string; details?: string; users?: number; label?: string;
}) {
  const { api, organizationId } = useSession();
  const [open, setOpen] = useState(false);
  const [count, setCount] = useState(String(users ?? ""));
  const [notes, setNotes] = useState("");
  const [state, setState] = useState<{ kind: "idle" | "sending" | "sent" } | { kind: "error"; text: string }>({ kind: "idle" });
  const t = useTranslations("quote");
  const errorMessage = useErrorMessage();

  if (!organizationId) return null;
  if (state.kind === "sent") return <p className="notice small">{t("sent")}</p>;
  if (!open) return <button className="primary block" onClick={() => { setCount(String(users ?? "")); setOpen(true); }}>{label ?? t("defaultLabel")}</button>;

  async function send() {
    setState({ kind: "sending" });
    try {
      const body = [details, notes.trim()].filter(Boolean).join("\n\n");
      await api.requestQuote(organizationId!, { subject, details: body || null, userCount: count ? Number(count) : null, source });
      setState({ kind: "sent" });
    } catch (e) {
      setState({ kind: "error", text: errorMessage(e) });
    }
  }

  return (
    <form className="quote-form" onSubmit={(e) => { e.preventDefault(); void send(); }}>
      <label>{t("users")}<input type="number" min="1" value={count} onChange={(e) => setCount(e.target.value)} /></label>
      <label>{t("comments")}<textarea rows={3} value={notes} onChange={(e) => setNotes(e.target.value)} placeholder={t("commentsPlaceholder")} /></label>
      {state.kind === "error" && <p className="alert small">{state.text}</p>}
      <div className="actions">
        <button type="submit" className="primary" disabled={state.kind === "sending"}>{state.kind === "sending" ? t("sending") : t("send")}</button>
        <button type="button" onClick={() => setOpen(false)}>{t("cancel")}</button>
      </div>
    </form>
  );
}
