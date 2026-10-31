import type { LucideIcon } from "lucide-react";
import type { ReactNode } from "react";

/** Empty list with an icon, a title and what to do next (Diagnóstico 5.2). */
export function EmptyState({ icon: Icon, title, children }: { icon: LucideIcon; title: string; children?: ReactNode }) {
  return (
    <div className="empty-state">
      <span className="empty-icon" aria-hidden="true"><Icon size={28} /></span>
      <h2>{title}</h2>
      {children && <div className="muted">{children}</div>}
    </div>
  );
}
