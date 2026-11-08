/**
 * Languages of the portal (Diagnóstico UX-12). Spanish is the base language and English serves regional customers.
 * There is no locale prefix in the URL: the language comes from the user's choice (cookie), then the browser's
 * Accept-Language, then the language of PORTAL_LOCALE, and finally Spanish.
 */
export const languages = ["es", "en"] as const;
export type Language = (typeof languages)[number];

export const defaultLanguage: Language = "es";

/** Cookie written by the language selector; next-intl uses the same name by convention. */
export const LANGUAGE_COOKIE = "NEXT_LOCALE";
/** One year: the choice survives sign-out and new sessions on the same browser. */
export const LANGUAGE_COOKIE_MAX_AGE = 60 * 60 * 24 * 365;

/** Native name of each language, shown in the selector in its own language (WCAG 3.1.2 via the lang attribute). */
export const languageNames: Record<Language, string> = { es: "Español", en: "English" };

export const isLanguage = (value: string | null | undefined): value is Language =>
  !!value && (languages as readonly string[]).includes(value);

/** Primary subtag of a BCP 47 tag ("es-GT" → "es"). */
const primary = (tag: string) => tag.trim().split(/[-_]/)[0].toLowerCase();

/** Best supported language in an Accept-Language header, honoring q-values; null when none matches. */
export function matchAcceptLanguage(header: string | null | undefined): Language | null {
  if (!header) return null;
  const ranked = header.split(",")
    .map((part, index) => {
      const [tag, ...params] = part.trim().split(";");
      const q = params.map((p) => p.trim()).find((p) => p.startsWith("q="));
      const weight = q ? Number(q.slice(2)) : 1;
      return { lang: primary(tag), weight: Number.isFinite(weight) ? weight : 0, index };
    })
    .filter((r) => r.lang && r.weight > 0)
    .sort((a, b) => b.weight - a.weight || a.index - b.index);
  return ranked.map((r) => r.lang).find(isLanguage) ?? null;
}

/** Language for a request: saved choice, then the browser, then the configured regional locale, then Spanish. */
export function negotiateLanguage({ cookie, acceptLanguage, configuredLocale }: {
  cookie?: string | null; acceptLanguage?: string | null; configuredLocale?: string | null;
}): Language {
  if (isLanguage(cookie)) return cookie;
  const fromBrowser = matchAcceptLanguage(acceptLanguage);
  if (fromBrowser) return fromBrowser;
  const configured = configuredLocale ? primary(configuredLocale) : null;
  return isLanguage(configured) ? configured : defaultLanguage;
}

/**
 * Locale used for numbers, currencies and dates: the configured regional locale (PORTAL_LOCALE, es-GT by default)
 * when it is in the chosen language, otherwise the chosen language in the same region ("en" + "es-GT" → "en-GT").
 */
export function formattingLocale(language: Language, configuredLocale: string): string {
  const [lang, region] = configuredLocale.split("-");
  if (lang?.toLowerCase() === language) return configuredLocale;
  return region ? `${language}-${region.toUpperCase()}` : language;
}

/** Language part of a formatting locale ("en-GT" → "en"), for <html lang> and message lookup. */
export function languageOf(locale: string): Language {
  const lang = primary(locale);
  return isLanguage(lang) ? lang : defaultLanguage;
}
