import { cookies, headers } from "next/headers";
import { getRequestConfig } from "next-intl/server";
import { readConfigFromEnv } from "../lib/config";
import { formattingLocale, LANGUAGE_COOKIE, negotiateLanguage } from "./config";
import { catalogs } from "./messages";

/**
 * next-intl without i18n routing (Diagnóstico UX-12): no middleware and no locale prefix, so `proxy.ts` and its
 * per-request CSP nonce stay as they are. The language is negotiated per request from the cookie and Accept-Language;
 * the root layout is already dynamic.
 */
export default getRequestConfig(async () => {
  const config = readConfigFromEnv(process.env);
  const [cookieStore, headerList] = await Promise.all([cookies(), headers()]);
  const language = negotiateLanguage({
    cookie: cookieStore.get(LANGUAGE_COOKIE)?.value,
    acceptLanguage: headerList.get("accept-language"),
    configuredLocale: config.locale,
  });
  return {
    // The formatting locale keeps the region (es-GT, en-GT) so currencies and dates follow PORTAL_LOCALE.
    locale: formattingLocale(language, config.locale),
    messages: catalogs[language],
    timeZone: config.timeZone,
  };
});
