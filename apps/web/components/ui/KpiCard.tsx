import Link from "next/link";
import type { ReactNode } from "react";
import styles from "./KpiCard.module.css";

export type KpiTone = "default" | "warn" | "err" | "ok";

/**
 * CSPHUB-UI-02: one indicator. The label always says its period ("Pendientes · hoy"), the value uses tabular figures,
 * the delta is plain text (never only a color or an arrow) and the definition of the number goes in the title tooltip.
 */
export function KpiCard({ label, period, value, delta, definition, href, tone = "default", footnote }: {
  label: string; period?: string; value: ReactNode; delta?: string; definition?: string; href?: string; tone?: KpiTone; footnote?: ReactNode;
}) {
  const body = (
    <>
      <span className={styles.label}>{label}{period && <span className={styles.period}> · {period}</span>}</span>{" "}
      <span className={styles.value}>{value}</span>{" "}
      {delta && <span className={styles.delta}>{delta}</span>}{" "}
      {footnote && <span className={styles.footnote}>{footnote}</span>}
    </>
  );
  const className = `${styles.card} ${styles[tone]}`;
  return href
    ? <Link href={href} className={`${className} ${styles.link}`} title={definition}>{body}</Link>
    : <div className={className} title={definition}>{body}</div>;
}

/** Row of KPI cards that wraps on narrow screens. */
export function KpiGrid({ children, label }: { children: ReactNode; label?: string }) {
  return <section className={styles.grid} aria-label={label}>{children}</section>;
}
