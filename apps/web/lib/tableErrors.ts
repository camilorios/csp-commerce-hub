"use client";

import { useTranslations } from "next-intl";
import { useCallback } from "react";
import type { TableError } from "../components/ui/DataTable";
import { ApiError } from "./api";
import { useErrorMessage } from "./i18n";

/**
 * CSPHUB-UI-03: turns a failed load into a table error with its cause and next step: no permission → "Solicitar
 * acceso" (when the page has somewhere to ask), anything else → "Reintentar". Never a bare "not found".
 */
export function useTableError() {
  const t = useTranslations("ui.table");
  const describe = useErrorMessage();
  return useCallback((error: unknown, retry?: () => void, requestAccessHref?: string): TableError | null => {
    if (error == null || error === "") return null;
    const retryAction = retry ? { label: t("retry"), onClick: retry } : undefined;
    if (typeof error === "string") return { cause: error, action: retryAction };
    if (error instanceof ApiError) {
      if (error.status === 403) return { cause: t("errors.forbidden"), action: requestAccessHref ? { label: t("requestAccess"), href: requestAccessHref } : retryAction };
      if (error.status === 404) return { cause: t("errors.notFound"), action: retryAction };
      if (error.status === 401) return { cause: t("errors.sessionExpired"), action: retryAction };
    } else if (error instanceof TypeError) {
      return { cause: t("errors.network"), action: retryAction };
    }
    return { cause: describe(error), action: retryAction };
  }, [t, describe]);
}
