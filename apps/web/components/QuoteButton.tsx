"use client";

import { useState } from "react";
import { useSession } from "../lib/session";
import { errorMessage } from "../lib/useLoader";

/**
 * Opens a short form and sends a professional-services quote request to the partner. The partner follows it up
 * from the console (Cotizaciones). `details` pre-fills the summary of what the customer chose.
 */
export function QuoteButton({ subject, source, details, users, label = "Cotizar servicio profesional" }: {
  subject: string; source: string; details?: string; users?: number; label?: string;
}) {
  const { api, organizationId } = useSession();
  const [open, setOpen] = useState(false);
  const [count, setCount] = useState(String(users ?? ""));
  const [notes, setNotes] = useState("");
  const [state, setState] = useState<{ kind: "idle" | "sending" | "sent" } | { kind: "error"; text: string }>({ kind: "idle" });

  if (!organizationId) return null;
  if (state.kind === "sent") return <p className="notice small">Solicitud enviada. Tu proveedor te contactará para la propuesta.</p>;
  if (!open) return <button className="primary block" onClick={() => { setCount(String(users ?? "")); setOpen(true); }}>{label}</button>;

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
      <label>Número de usuarios<input type="number" min="1" value={count} onChange={(e) => setCount(e.target.value)} /></label>
      <label>Comentarios (opcional)<textarea rows={3} value={notes} onChange={(e) => setNotes(e.target.value)} placeholder="Plazos, sedes, sistemas actuales…" /></label>
      {state.kind === "error" && <p className="alert small">{state.text}</p>}
      <div className="actions">
        <button type="submit" className="primary" disabled={state.kind === "sending"}>{state.kind === "sending" ? "Enviando…" : "Enviar solicitud"}</button>
        <button type="button" onClick={() => setOpen(false)}>Cancelar</button>
      </div>
    </form>
  );
}
