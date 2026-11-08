"use client";

import { useState } from "react";
import type { Api } from "../../lib/api";
import { errorMessage } from "../../lib/useLoader";

interface Props {
  api: Pick<Api, "statementPdf">;
  organizationId: string;
  statement: { id: string; number: string };
}

/** "estado-de-cuenta-EC-…pdf", same name the API sends; only safe characters from the number. */
export function statementPdfFileName(number: string): string {
  return `estado-de-cuenta-${number.replace(/[^A-Za-z0-9_-]/g, "-")}.pdf`;
}

/**
 * Downloads the server-rendered PDF of the statement (Diagnóstico UX-13). The browser print stays as an alternative
 * next to it. The file is fetched with the bearer token (a plain link would not carry it) and saved through a blob URL.
 */
export function StatementPdfButton({ api, organizationId, statement }: Props) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function download() {
    setBusy(true);
    setError(null);
    try {
      const blob = await api.statementPdf(organizationId, statement.id);
      const url = URL.createObjectURL(blob);
      const link = document.createElement("a");
      link.href = url;
      link.download = statementPdfFileName(statement.number);
      document.body.appendChild(link);
      link.click();
      link.remove();
      // Give the browser a moment to start the download before releasing the blob.
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <button className="primary" onClick={download} disabled={busy} aria-busy={busy || undefined}>
        {busy ? "Generando PDF…" : "Descargar PDF"}
      </button>
      {error && <p className="alert" role="alert">No se pudo descargar el PDF: {error}</p>}
    </>
  );
}
