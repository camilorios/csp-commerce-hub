"use client";

import { Languages } from "lucide-react";
import { useLocale, useTranslations } from "next-intl";
import { useRouter } from "next/navigation";
import { useTransition } from "react";
import { LANGUAGE_COOKIE, LANGUAGE_COOKIE_MAX_AGE, languageNames, languageOf, languages, type Language } from "../i18n/config";

/** Saves the choice for the server's next render (i18n/request.ts reads this cookie before Accept-Language). */
export function saveLanguage(language: Language) {
  const secure = window.location.protocol === "https:" ? "; secure" : "";
  document.cookie = `${LANGUAGE_COOKIE}=${language}; path=/; max-age=${LANGUAGE_COOKIE_MAX_AGE}; samesite=lax${secure}`;
}

/**
 * Language selector (Diagnóstico UX-12): two toggle buttons in a labelled group. Each shows its short code and is
 * named in its own language ("EN English"), so the name starts with the visible text (WCAG 2.5.3) and screen readers
 * pronounce it correctly (lang). Choosing one saves the cookie and re-renders the server tree with the new messages,
 * keeping the page, the session and client state.
 */
export function LanguageSwitcher() {
  const t = useTranslations("language");
  const current = languageOf(useLocale());
  const router = useRouter();
  const [pending, startTransition] = useTransition();

  function choose(language: Language) {
    if (language === current) return;
    saveLanguage(language);
    startTransition(() => router.refresh());
  }

  return (
    <div className="language-switch" role="group" aria-label={t("label")} aria-busy={pending || undefined}>
      <Languages size={16} aria-hidden="true" />
      {languages.map((language) => (
        <button
          key={language}
          type="button"
          lang={language}
          aria-pressed={language === current}
          title={t("switchTo", { language: languageNames[language] })}
          onClick={() => choose(language)}
        >
          {language.toUpperCase()}{" "}<span className="sr-only">{languageNames[language]}</span>
        </button>
      ))}
    </div>
  );
}
