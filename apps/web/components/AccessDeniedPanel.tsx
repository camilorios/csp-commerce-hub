"use client";

import { KeyRound, LogOut, Mail, RotateCcw, ShieldAlert } from "lucide-react";
import { useTranslations } from "next-intl";
import { isTransient, type AccessView } from "../lib/accessErrors";
import { CopyButton } from "./ui/CopyButton";

/**
 * ACCESS-AUTO-01/02: what a signed-in user who cannot use the portal sees, whatever the cause: the access rule said no
 * (`/me` with `access.reason`), the API rejected the token (tenant not synced, expired…), the token could not be
 * obtained (consent still propagating) or the API failed. It says why, how to get the portal's view (Global
 * Administrator with PIM activated, or ask the organization's Global Administrator / the account executive), and always
 * leaves a way out: «Cerrar sesión», «Volver a intentar» and the IDs support needs.
 */
export function AccessDeniedPanel({ view, brand, supportEmail, onSignOut, onRetry }: {
  view: AccessView;
  /** Brand name of the provider (PORTAL_BRAND_NAME), for «tu ejecutivo de cuenta de …». */
  brand: string;
  supportEmail: string | null;
  onSignOut?: () => void;
  onRetry?: () => void;
}) {
  const t = useTranslations("accessDenied");
  const { reason } = view;
  const showPim = reason === "NotGlobalAdmin";
  const transient = isTransient(reason);
  // ACCESS-AUTO-03: AADSTS650052 is a setting of the provider: becoming Global Administrator or authorizing again does not help.
  const showHow = !transient && reason !== "AppNotFullyAuthorized";
  const details: [label: string, value: string | null | undefined][] = [
    [t("code"), view.code],
    [t("tenantId"), view.tenantId],
    [t("userId"), view.objectId],
    [t("correlationId"), view.correlationId],
  ];

  return (
    <div className="access-panel">
      <section className="card" aria-labelledby="access-denied">
        <h2 id="access-denied"><ShieldAlert size={20} aria-hidden="true" /> {t(transient ? "titleTransient" : "title")}</h2>
        <p role="alert">{t(`reason.${reason}`)}</p>
        {showPim && (
          <>
            <h3>{t("pimTitle")}</h3>
            <p className="muted">{t("pimSteps")}</p>
          </>
        )}
        {showHow && (
          <>
            <h3>{t("howTitle")}</h3>
            <ul className="muted">
              <li>{t("howGlobalAdmin")}</li>
              <li>{t("howAsk", { brand })}</li>
              <li>{t("howSignInAgain")}</li>
            </ul>
          </>
        )}
        <div className="actions">
          {onSignOut && (
            <button type="button" className={transient ? undefined : "primary"} onClick={onSignOut}>
              <LogOut size={16} aria-hidden="true" /> {t("signOut")}
            </button>
          )}
          {onRetry && (
            <button type="button" className={transient ? "primary" : undefined} onClick={onRetry}>
              <RotateCcw size={16} aria-hidden="true" /> {t("retry")}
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
          {details.filter(([, value]) => value).map(([label, value]) => (
            <div key={label}>
              <dt>{label}</dt>
              <dd className="copy-row"><code>{value}</code><CopyButton value={value!} label={t("copy")} /></dd>
            </div>
          ))}
        </dl>
        <p className="muted small">{t("detailsHint")}</p>
      </section>
    </div>
  );
}
