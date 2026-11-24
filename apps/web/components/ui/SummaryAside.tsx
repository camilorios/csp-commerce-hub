import type { ReactNode } from "react";
import styles from "./SummaryAside.module.css";

export interface SummaryRow {
  label: string;
  value: ReactNode;
}

/**
 * CSPHUB-UI-04: summary that stays in view next to a form or a product sheet (price, term, billing, total). Sticky on
 * desktop, in the normal flow on phones.
 */
export function SummaryAside({ title, rows, total, children, actions, labelId }: {
  title: string; rows: SummaryRow[]; total?: SummaryRow; children?: ReactNode; actions?: ReactNode; labelId?: string;
}) {
  return (
    <aside className={styles.aside} aria-labelledby={labelId}>
      <h2 id={labelId} className={styles.title}>{title}</h2>
      <dl className={styles.rows}>
        {rows.map((r) => (
          <div key={r.label} className={styles.row}><dt>{r.label}</dt><dd>{r.value}</dd></div>
        ))}
        {total && <div className={`${styles.row} ${styles.total}`}><dt>{total.label}</dt><dd>{total.value}</dd></div>}
      </dl>
      {children}
      {actions && <div className={styles.actions}>{actions}</div>}
    </aside>
  );
}
