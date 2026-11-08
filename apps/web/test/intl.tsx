import { render as rtlRender, renderHook as rtlRenderHook, type RenderOptions } from "@testing-library/react";
import { NextIntlClientProvider } from "next-intl";
import type { ReactElement, ReactNode } from "react";
import type { Language } from "../i18n/config";
import { catalogs } from "../i18n/messages";

/** Formatting locale and time zone of the default configuration (PORTAL_LOCALE=es-GT, America/Guatemala). */
const locales: Record<Language, string> = { es: "es-GT", en: "en-GT" };

export function IntlWrapper({ children, language = "es" }: { children: ReactNode; language?: Language }) {
  return (
    <NextIntlClientProvider locale={locales[language]} messages={catalogs[language]} timeZone="America/Guatemala">
      {children}
    </NextIntlClientProvider>
  );
}

type Options = Omit<RenderOptions, "wrapper"> & { language?: Language; wrapper?: RenderOptions["wrapper"] };

/** Testing Library's render inside the portal's message catalogs (Spanish unless `language` says otherwise). */
export function render(ui: ReactElement, { language = "es", wrapper: Inner, ...options }: Options = {}) {
  const Wrapper = ({ children }: { children: ReactNode }) => (
    <IntlWrapper language={language}>{Inner ? <Inner>{children}</Inner> : children}</IntlWrapper>
  );
  return rtlRender(ui, { wrapper: Wrapper, ...options });
}

export function renderHook<Result, Props>(hook: (props: Props) => Result, { language = "es", wrapper: Inner, initialProps }: {
  language?: Language; wrapper?: RenderOptions["wrapper"]; initialProps?: Props;
} = {}) {
  const Wrapper = ({ children }: { children: ReactNode }) => (
    <IntlWrapper language={language}>{Inner ? <Inner>{children}</Inner> : children}</IntlWrapper>
  );
  return rtlRenderHook(hook, { wrapper: Wrapper, initialProps });
}
