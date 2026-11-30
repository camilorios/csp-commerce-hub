"use client";

import Link from "next/link";
import { useTranslations } from "next-intl";
import { useFormat } from "../../lib/i18n";
import { LICENSE_INSIGHT_CONSOLE_PATH } from "../../lib/licenseInsight";
import type { LicenseInsightState, LicenseInsightStatus as Status } from "../../lib/types";
import { Badge, type Tone } from "../ui/StatusBadge";

/** LICENSE-INSIGHT-01 (phase 3): tone of each state in «Portales de autoservicio». */
export const insightTones: Record<LicenseInsightState, Tone> = {
  Succeeded: "ok", InProgress: "info", ConsentRequired: "warn", Failed: "err", NoRuns: "neutral",
};

/** The console view of one customer's insight (`?org=<id>` opens it directly). */
export const insightConsoleHref = (organizationId: string) => `${LICENSE_INSIGHT_CONSOLE_PATH}?org=${encodeURIComponent(organizationId)}`;

/**
 * LICENSE-INSIGHT-01 (phase 3): a customer's license insight in «Portales de autoservicio» (the tab and the column of the
 * customers list): the state of its latest read, the latest successful read with its cut-off date, and a link to the
 * customer's view in the console. Renders nothing without a status (feature off, or not partner staff).
 */
export function LicenseInsightStatus({ status, organizationId, name, compact = false }: {
  status: Status | null | undefined; organizationId: string; name: string; compact?: boolean;
}) {
  const t = useTranslations("licenseInsight.status");
  const format = useFormat();
  if (!status) return null;
  const lastOk = status.lastSucceededAt
    ? t(compact ? "lastOkShort" : "lastOk", {
      date: format.date(status.lastSucceededAt),
      cutoff: status.lastSucceededReportRefreshDate ? format.day(status.lastSucceededReportRefreshDate) : t("cutoffUnknown"),
    })
    : null;
  return (
    <div data-testid="license-insight-status">
      <Badge tone={insightTones[status.state]}>{t(`state.${status.state}`)}</Badge>
      {lastOk && <div className="muted small">{lastOk}</div>}
      <div className="small">
        <Link href={insightConsoleHref(organizationId)} aria-label={t("viewLabel", { name })}>{t("view")}</Link>
      </div>
    </div>
  );
}
