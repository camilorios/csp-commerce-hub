import { AlertTriangle, Info, XCircle } from "lucide-react";
import type { ReactNode } from "react";
import styles from "./Callout.module.css";

export type CalloutTone = "warn" | "info" | "err";

const icons = { warn: AlertTriangle, info: Info, err: XCircle } as const;

/** CSPHUB-UI-02: highlighted message with an icon (never color alone). Errors are announced as alerts. */
export function Callout({ tone = "info", title, children, action }: { tone?: CalloutTone; title?: ReactNode; children?: ReactNode; action?: ReactNode }) {
  const Icon = icons[tone];
  return (
    <div className={`${styles.callout} ${styles[tone]}`} role={tone === "err" ? "alert" : "note"}>
      <Icon size={18} aria-hidden="true" className={styles.icon} />
      <div className={styles.body}>
        {title && <strong className={styles.title}>{title}</strong>}
        {children && <div>{children}</div>}
        {action && <div className={styles.action}>{action}</div>}
      </div>
    </div>
  );
}
