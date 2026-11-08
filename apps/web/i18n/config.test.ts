import { describe, expect, it } from "vitest";
import { formattingLocale, languageOf, matchAcceptLanguage, negotiateLanguage } from "./config";

describe("language negotiation (Diagnóstico UX-12)", () => {
  it("prefers the saved choice, then the browser, then PORTAL_LOCALE, then Spanish", () => {
    expect(negotiateLanguage({ cookie: "en", acceptLanguage: "es-GT,es;q=0.9", configuredLocale: "es-GT" })).toBe("en");
    expect(negotiateLanguage({ cookie: "fr", acceptLanguage: "en-US,en;q=0.9", configuredLocale: "es-GT" })).toBe("en");
    expect(negotiateLanguage({ cookie: null, acceptLanguage: "de-DE", configuredLocale: "en-US" })).toBe("en");
    expect(negotiateLanguage({ cookie: null, acceptLanguage: null, configuredLocale: "es-GT" })).toBe("es");
    expect(negotiateLanguage({})).toBe("es");
  });

  it("reads Accept-Language by q-value and ignores unsupported or refused languages", () => {
    expect(matchAcceptLanguage("fr-FR, en;q=0.5, es;q=0.8")).toBe("es");
    expect(matchAcceptLanguage("en-GB;q=0.9, es-MX")).toBe("es");
    expect(matchAcceptLanguage("es;q=0, en;q=0.1")).toBe("en");
    expect(matchAcceptLanguage("*")).toBeNull();
    expect(matchAcceptLanguage("")).toBeNull();
  });

  it("keeps PORTAL_LOCALE's region for numbers and dates", () => {
    expect(formattingLocale("es", "es-GT")).toBe("es-GT");
    expect(formattingLocale("en", "es-GT")).toBe("en-GT");
    expect(formattingLocale("en", "es")).toBe("en");
    expect(languageOf("en-GT")).toBe("en");
    expect(languageOf("pt-BR")).toBe("es");
  });
});
