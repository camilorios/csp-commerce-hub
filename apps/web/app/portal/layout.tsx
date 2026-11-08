"use client";

import { useTranslations } from "next-intl";
import type { ReactNode } from "react";
import { AppShell } from "../../components/AppShell";
import { DevSignIn } from "../../components/DevSignIn";
import { LanguageSwitcher } from "../../components/LanguageSwitcher";
import { usePortalConfig } from "../../components/Providers";
import { Wordmark } from "../../components/Wordmark";
import { usePortalAuth } from "../../lib/auth";
import { SessionProvider } from "../../lib/session";

export default function PortalLayout({ children }: { children: ReactNode }) {
  const auth = usePortalAuth();
  const config = usePortalConfig();
  const t = useTranslations("auth");

  if (!auth.signedIn) {
    if (auth.inProgress) return <p className="center muted" role="status">{t("signingIn")}</p>;
    return (
      <main className="auth-page">
        <div className="auth-card">
          <div className="auth-head">
            <Wordmark brand={config.brand} />
            <LanguageSwitcher />
          </div>
          <h1 className="sr-only">{t("signInTitle")}</h1>
          <p className="auth-lead">{t("mustSignIn")}</p>
          {auth.simulated
            ? <DevSignIn next={typeof window === "undefined" ? "/portal" : window.location.pathname + window.location.search} />
            : <button className="primary block" onClick={auth.signIn}>{t("signInWithMicrosoft")}</button>}
        </div>
      </main>
    );
  }

  return (
    <SessionProvider fallback={(error) => error
      ? <p className="center alert" role="alert">{error}</p>
      : <p className="center muted" role="status">{t("loadingProfile")}</p>}>
      <AppShell>{children}</AppShell>
    </SessionProvider>
  );
}
