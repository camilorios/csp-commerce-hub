"use client";

import { useTranslations } from "next-intl";
import type { ReactNode } from "react";
import { AppShell } from "../../components/AppShell";
import { DevSignIn } from "../../components/DevSignIn";
import { LanguageSwitcher } from "../../components/LanguageSwitcher";
import { usePortalAuth } from "../../lib/auth";
import { SessionProvider } from "../../lib/session";

export default function PortalLayout({ children }: { children: ReactNode }) {
  const auth = usePortalAuth();
  const t = useTranslations("auth");

  if (!auth.signedIn) {
    if (auth.inProgress) return <p className="center muted" role="status">{t("signingIn")}</p>;
    return (
      <main className="center card narrow">
        <LanguageSwitcher />
        <h1 className="sr-only">{t("signInTitle")}</h1>
        <p>{t("mustSignIn")}</p>
        {auth.simulated
          ? <DevSignIn next={typeof window === "undefined" ? "/portal" : window.location.pathname + window.location.search} />
          : <button className="primary" onClick={auth.signIn}>{t("signInWithMicrosoft")}</button>}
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
