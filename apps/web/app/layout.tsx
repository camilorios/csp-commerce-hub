import { Inter } from "next/font/google";
import { NextIntlClientProvider } from "next-intl";
import { getLocale, getMessages, getTimeZone, getTranslations } from "next-intl/server";
import { cookies } from "next/headers";
import type { ReactNode } from "react";
import { Providers } from "../components/Providers";
import { languageOf } from "../i18n/config";
import { readConfigFromEnv, UI_SHELL_COOKIE, uiShellFor } from "../lib/config";
import "./styles/tokens.css";
import "./globals.css";

// Self-hosted variable font so the portal looks the same on Windows, macOS, Linux and Android (Diagnóstico 5.2).
const inter = Inter({ subsets: ["latin"], display: "swap", variable: "--font-inter" });

// Read per request so container environment variables apply without rebuilding the image (Diagnóstico 4.1), and so
// the language follows each request's cookie and Accept-Language (Diagnóstico UX-12).
export const dynamic = "force-dynamic";

export async function generateMetadata() {
  const { brand } = readConfigFromEnv(process.env);
  const t = await getTranslations("meta");
  return { title: brand.name, description: t("description") };
}

export default async function RootLayout({ children }: { children: ReactNode }) {
  const env = readConfigFromEnv(process.env);
  const [locale, messages, timeZone, cookieStore] = await Promise.all([getLocale(), getMessages(), getTimeZone(), cookies()]);
  // CSPHUB-UI-05: PORTAL_UI_SHELL, overridable by cookie only with the simulated sign-in (local runs and E2E).
  const config = { ...env, uiShell: uiShellFor(env, cookieStore.get(UI_SHELL_COOKIE)?.value) };
  const brand = { ["--brand" as string]: config.brand.primaryColor, ["--brand-contrast" as string]: config.brand.onPrimaryColor };
  return (
    <html lang={languageOf(locale)} className={inter.variable} style={brand} data-ui-shell={config.uiShell}>
      <body>
        <NextIntlClientProvider locale={locale} messages={messages} timeZone={timeZone}>
          <Providers config={config}>{children}</Providers>
        </NextIntlClientProvider>
      </body>
    </html>
  );
}
