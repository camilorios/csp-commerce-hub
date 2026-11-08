"use client";

import { ShieldAlert } from "lucide-react";
import { useTranslations } from "next-intl";
import { adminConsentUrl, parseAuthError } from "../lib/authErrors";
import type { PortalConfig } from "../lib/config";
import { LanguageSwitcher } from "./LanguageSwitcher";
import { CopyButton } from "./ui/CopyButton";
import { Wordmark } from "./Wordmark";

export interface SignInErrorProps {
  brand: PortalConfig["brand"];
  /** Client ID of the portal app registration, for the admin consent link. */
  clientId: string;
  /** "initFailed": MSAL could not start in this browser; "redirectFailed": Entra answered the sign-in with an error. */
  reason: "redirectFailed" | "initFailed";
  /** The error MSAL raised. */
  detail: unknown;
  /** When the portal saw the error (ISO 8601), shown if Entra did not send its own timestamp. */
  occurredAt: string;
  onRetry?: () => void;
}

/**
 * Sign-in error screen (AUTH-01): a clear message by AADSTS code instead of Entra's raw English text, the admin consent
 * link when the organization has not authorized the portal yet, and the technical details folded for support.
 */
export function SignInError({ brand, clientId, reason, detail, occurredAt, onRetry }: SignInErrorProps) {
  const t = useTranslations("auth.error");
  const info = parseAuthError(detail);
  const kind = reason === "initFailed" && info.kind === "generic" ? "initFailed" : info.kind;
  const app = brand.name;
  const consentUrl = info.kind === "consentRequired" && clientId ? adminConsentUrl(clientId, info.tenantId) : null;
  const code = info.aadsts ? `AADSTS${info.aadsts}` : info.errorCode;
  const details: [label: string, value: string | undefined][] = [
    [t("code"), code && info.aadsts && info.errorCode ? `${code} (${info.errorCode})` : code],
    [t("traceId"), info.traceId],
    [t("correlationId"), info.correlationId],
    [t("time"), info.timestamp ?? occurredAt],
    [t("tenant"), info.tenantId],
  ];

  return (
    <main className="auth-page">
      <div className="auth-card sign-in-error">
        <div className="auth-head">
          <Wordmark brand={brand} />
          <LanguageSwitcher />
        </div>
        <div className="sign-in-error-head">
          <span className="sign-in-error-icon" aria-hidden="true"><ShieldAlert size={22} /></span>
          <h1 id="sign-in-error-title">{t(`title.${kind}`, { app })}</h1>
        </div>
        <p className="auth-lead" role="alert">{t(`text.${kind}`, { app })}</p>

        {consentUrl && (
          <div className="sign-in-error-consent">
            <p className="muted">{t("adminHint")}</p>
            <a className="button primary block" href={consentUrl}>{t("adminAction")}</a>
            <CopyButton value={consentUrl} label={t("copyLink")} />
          </div>
        )}

        {onRetry && (
          <button type="button" className={consentUrl ? "block" : "primary block"} onClick={onRetry}>{t("retry")}</button>
        )}

        <details className="sign-in-error-details">
          <summary>{t("details")}</summary>
          <dl>
            {details.filter(([, value]) => value).map(([label, value]) => (
              <div key={label}>
                <dt>{label}</dt>
                <dd><code>{value}</code></dd>
              </div>
            ))}
          </dl>
          {brand.supportEmail && (
            <p className="muted">
              {t("support")} <a href={`mailto:${brand.supportEmail}`}>{brand.supportEmail}</a>
            </p>
          )}
        </details>
      </div>
    </main>
  );
}
