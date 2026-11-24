"use client";

import { useTranslations } from "next-intl";
import { useState } from "react";
import type { Api } from "../../lib/api";
import { useErrorMessage } from "../../lib/i18n";

interface Props {
  api: Pick<Api, "statementPdf">;
  organizationId: string;
  statement: { id: string; number: string };
  /** CSPHUB-UI-14: a link-styled button for table rows, with an accessible name that says which statement. */
  compact?: { label: string };
}

/** "estado-de-cuenta-EC-…pdf", same name the API sends; only safe characters from the number. */
export function statementPdfFileName(number: string): string {
  return `estado-de-cuenta-${number.replace(/[^A-Za-z0-9_-]/g, "-")}.pdf`;
}

/**
 * Downloads the server-rendered PDF of the statement (Diagnóstico UX-13). The browser print stays as an alternative
 * next to it. The file is fetched with the bearer token (a plain link would not carry it) and saved through a blob URL.
 */
export function StatementPdfButton({ api, organizationId, statement, compact }: Props) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const t = useTranslations("statements");
  const errorMessage = useErrorMessage();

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
      <button className={compact ? "link" : "primary"} onClick={download} disabled={busy} aria-busy={busy || undefined} aria-label={compact && !busy ? compact.label : undefined}>
        {busy ? t("generatingPdf") : t("downloadPdf")}
      </button>
      {error && <p className="alert" role="alert">{t("pdfFailed", { error })}</p>}
    </>
  );
}
