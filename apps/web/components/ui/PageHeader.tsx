import Link from "next/link";
import { useTranslations } from "next-intl";
import type { ReactNode } from "react";
import styles from "./PageHeader.module.css";

export interface Crumb {
  label: string;
  href?: string;
}

/**
 * CSPHUB-UI-02: page title block of the console and the customer portal. Breadcrumbs (a nav landmark with the current
 * page marked), the only h1 of the page, an optional context line (customer, period, freshness) and an actions slot.
 */
export function PageHeader({ title, crumbs, context, actions, id }: {
  title: ReactNode; crumbs?: Crumb[]; context?: ReactNode; actions?: ReactNode; id?: string;
}) {
  const t = useTranslations("ui");
  return (
    <header className={styles.header}>
      <div className={styles.main}>
        {crumbs && crumbs.length > 0 && (
          <nav aria-label={t("breadcrumbs")} className={styles.crumbs}>
            <ol>
              {crumbs.map((c, i) => (
                <li key={`${c.label}-${i}`}>
                  {c.href && i < crumbs.length - 1
                    ? <Link href={c.href}>{c.label}</Link>
                    : <span aria-current={i === crumbs.length - 1 ? "page" : undefined}>{c.label}</span>}
                </li>
              ))}
            </ol>
          </nav>
        )}
        <h1 id={id} className={styles.title}>{title}</h1>
        {context && <div className={styles.context}>{context}</div>}
      </div>
      {actions && <div className={styles.actions}>{actions}</div>}
    </header>
  );
}
