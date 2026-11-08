"use client";

import { BadgeCheck, Layers, Receipt, ShieldCheck, ShoppingCart, Sparkles } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { DevSignIn } from "../components/DevSignIn";
import { LanguageSwitcher } from "../components/LanguageSwitcher";
import { usePortalConfig } from "../components/Providers";
import { Wordmark } from "../components/Wordmark";
import { usePortalAuth } from "../lib/auth";

const benefits = [
  { icon: ShoppingCart, key: "buy" },
  { icon: Layers, key: "adjust" },
  { icon: Receipt, key: "invoice" },
  { icon: Sparkles, key: "recommend" },
] as const;

/** Landing page: the customer's first impression (Diagnóstico 5.1-7). */
export default function Home() {
  const config = usePortalConfig();
  const auth = usePortalAuth();
  const t = useTranslations("landing");
  const authText = useTranslations("auth");
  const signedIn = auth.signedIn;

  return (
    <main className="landing">
      <section className="hero">
        <div className="hero-top">
          <span className="brand big"><Wordmark brand={config.brand} size="lg" /></span>
          <LanguageSwitcher />
        </div>
        <h1>{t("title")}</h1>
        <p className="lead">{t("lead")}</p>
        <div className="actions">
          {signedIn ? (
            <Link className="button primary" href="/portal">{t("goToPortal")}</Link>
          ) : auth.simulated ? (
            <DevSignIn />
          ) : (
            <button className="primary" onClick={auth.signIn}>
              {authText("signInWithMicrosoft")}
            </button>
          )}
        </div>
        <ul className="trust">
          <li><BadgeCheck size={18} aria-hidden="true" /> {t("trustCsp")}</li>
          <li><ShieldCheck size={18} aria-hidden="true" /> {t("trustEntra")}</li>
        </ul>
      </section>
      <section className="benefits" aria-label={t("benefitsLabel")}>
        {benefits.map(({ icon: Icon, key }) => (
          <article key={key} className="benefit">
            <span className="usecase-icon" aria-hidden="true"><Icon size={22} /></span>
            <h2>{t(`${key}Title`)}</h2>
            <p className="muted">{t(`${key}Text`)}</p>
          </article>
        ))}
      </section>
      {config.brand.supportEmail && (
        <p className="muted center-text">{t("help")} <a href={`mailto:${config.brand.supportEmail}`}>{config.brand.supportEmail}</a></p>
      )}
    </main>
  );
}
