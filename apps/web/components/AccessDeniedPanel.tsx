"use client";

import { KeyRound, LogOut, Mail, ShieldAlert } from "lucide-react";
import { useTranslations } from "next-intl";
import type { Me } from "../lib/types";
import { CopyButton } from "./ui/CopyButton";

/**
 * ACCESS-AUTO-01: what a signed-in user without an organization sees. Access is automatic (Global Administrators of a
 * customer synced from Partner Center), so there is nothing to request: the screen says why the rule did not let the
 * user in (`me.access.reason`), how to fix it with PIM, and the IDs the provider needs to look into it.
 */
export function AccessDeniedPanel({ me, supportEmail, onSignOut }: {
  me: Me;
  supportEmail: string | null;
  onSignOut?: () => void;
}) {
  const t = useTranslations("accessDenied");
  const reason = me.access?.reason ?? "none";
  const showPim = reason === "NotGlobalAdmin";

  return (
    <div className="access-panel">
      <section className="card" aria-labelledby="access-denied">
        <h2 id="access-denied"><ShieldAlert size={20} aria-hidden="true" /> {t("title")}</h2>
        <p role="alert">{t(`reason.${reason}`)}</p>
        {showPim && (
          <>
            <h3>{t("pimTitle")}</h3>
            <p className="muted">{t("pimSteps")}</p>
          </>
        )}
        <div className="actions">
          {onSignOut && (
            <button type="button" className={showPim ? "primary" : undefined} onClick={onSignOut}>
              <LogOut size={16} aria-hidden="true" /> {t("signOut")}
            </button>
          )}
          {supportEmail && (
            <a className="button" href={`mailto:${supportEmail}?subject=${encodeURIComponent(t("mailSubject"))}`}>
              <Mail size={16} aria-hidden="true" /> {t("contact")}
            </a>
          )}
        </div>
      </section>
      <section className="card" aria-labelledby="access-details">
        <h2 id="access-details"><KeyRound size={20} aria-hidden="true" /> {t("details")}</h2>
        <dl>
          <dt>{t("userId")}</dt>
          <dd className="copy-row"><code>{me.objectId ?? "—"}</code>{me.objectId && <CopyButton value={me.objectId} label={t("copy")} />}</dd>
          {me.tenantId && (
            <>
              <dt>{t("tenantId")}</dt>
              <dd className="copy-row"><code>{me.tenantId}</code><CopyButton value={me.tenantId} label={t("copy")} /></dd>
            </>
          )}
        </dl>
      </section>
    </div>
  );
}
