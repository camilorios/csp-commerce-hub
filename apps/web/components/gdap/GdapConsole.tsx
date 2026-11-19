"use client";

import { useTranslations } from "next-intl";
import { useFormat } from "../../lib/i18n";
import type { GdapOverview, GdapState, GdapStatus } from "../../lib/types";
import { gdapTone } from "./GdapCard";

/** GDAP-01: states in the order the console lists and filters them. */
export const GDAP_STATES: GdapState[] = ["Active", "Expiring", "Pending", "Expired", "None", "Unverified"];

/** Console chip: state plus its end date (portal-soporte «ChipGdap»). */
export function GdapStateBadge({ status }: { status: GdapStatus }) {
  const t = useTranslations("gdap");
  const format = useFormat();
  const date = status.endsAt ? format.date(status.endsAt) : null;
  const detail = status.state === "Active" && status.autoExtends ? t("autoExtends")
    : status.state === "Expired" && date ? t("endedOn", { date })
    : (status.state === "Active" || status.state === "Expiring") && date ? t("endsOn", { date })
    : null;
  return (
    <span>
      <span className={`badge ${gdapTone(status.state)}`}>{t(`consoleState.${status.state}`)}</span>
      {detail && <span className="muted small"> {detail}</span>}
    </span>
  );
}

/** Last Graph reads and customers per state; each count filters the list. */
export function GdapConsoleSummary({ summary, onPick }: { summary: GdapOverview; onPick: (state: GdapState) => void }) {
  const t = useTranslations("gdap");
  const format = useFormat();
  const counts = new Map(summary.customers.map((c) => [c.state, c.count]));
  return (
    <section className="card mt-3" aria-labelledby="gdap-summary-title">
      <h2 id="gdap-summary-title" className="mt-0">{t("summaryTitle")}</h2>
      {!summary.verified && <p className="alert" role="status">{t("staleWarning")}</p>}
      <p className="muted small">
        {summary.lastReadAt ? t("lastRead", { date: format.date(summary.lastReadAt) }) : t("neverRead")} {t("readNote")}
      </p>
      {summary.lastAttemptSucceeded === false && summary.lastError && <p className="muted small">{t("lastError", { error: summary.lastError })}</p>}
      <div className="actions">
        {GDAP_STATES.filter((s) => (counts.get(s) ?? 0) > 0).map((s) => (
          <button key={s} type="button" onClick={() => onPick(s)}>
            {t(`consoleState.${s}`)}: {counts.get(s)}
          </button>
        ))}
      </div>
    </section>
  );
}
