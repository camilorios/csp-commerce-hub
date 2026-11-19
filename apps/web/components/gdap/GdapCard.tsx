"use client";

import { ShieldCheck } from "lucide-react";
import { useTranslations } from "next-intl";
import { useFormat } from "../../lib/i18n";
import type { GdapState, GdapStatus } from "../../lib/types";

/** Badge tone per state (portal-soporte «semáforo»). */
export function gdapTone(state: GdapState): "ok" | "warn" | "bad" | "" {
  switch (state) {
    case "Active": return "ok";
    case "Expiring":
    case "Pending": return "warn";
    case "Expired": return "bad";
    default: return "";
  }
}

/**
 * GDAP-01: «Soporte Gestionado» card on the customer home. Hidden while the partner has the read turned off
 * (`enabled=false`) or while it loads. On the customer home it is a tile of «Tu servicio con nosotros» (HOME-01).
 */
export function GdapCard({ status, brand, variant = "section" }: {
  status: GdapStatus | null | undefined;
  brand: string;
  /** `tile`: a card inside «Tu servicio con nosotros» (HOME-01) instead of its own section. */
  variant?: "section" | "tile";
}) {
  const t = useTranslations("gdap");
  const format = useFormat();
  if (!status?.enabled) return null;

  const { state, endsAt, autoExtends } = status;
  const date = endsAt ? format.date(endsAt) : null;
  const details: string[] = [t(`text.${state}`, { brand })];
  if (state === "Active") {
    if (date) details.push(t("validUntil", { date }));
    details.push(autoExtends ? t("autoExtends") : t("noAutoExtend"));
  } else if (state === "Expiring" && date) {
    details.push(t("endsOn", { date }));
  } else if (state === "Expired" && date) {
    details.push(t("endedOn", { date }));
  }

  const badge = <span className={`badge ${gdapTone(state)}`}>{t(`state.${state}`)}</span>;
  const body = (
    <>
      <p className="muted small">{t("subtitle", { brand })}</p>
      <p>{details.join(" ")}</p>
      {status.checkedAt && <p className="muted small">{t("checkedAt", { date: format.date(status.checkedAt) })}</p>}
    </>
  );

  if (variant === "tile") {
    return (
      <article className="card" aria-labelledby="gdap-title">
        <h3 id="gdap-title"><ShieldCheck size={18} aria-hidden="true" /> {t("title", { brand })}</h3>
        {badge}
        {body}
      </article>
    );
  }

  return (
    <section className="card dash-section" aria-labelledby="gdap-title">
      <div className="page-head">
        <h2 id="gdap-title" className="section-title mt-0"><ShieldCheck size={18} aria-hidden="true" /> {t("title", { brand })}</h2>
        {badge}
      </div>
      {body}
    </section>
  );
}
