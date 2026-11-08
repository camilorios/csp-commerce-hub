import { expect, test } from "@playwright/test";
import { expectAccessible } from "./fixtures";

// Diagnóstico UX-12: Spanish by default, English on request (selector or Accept-Language), with <html lang> following
// the choice and the page still passing axe.

test("la portada cambia a inglés con el selector, lo recuerda y pasa axe", async ({ page }) => {
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("lang", "es");
  await expect(page.getByRole("heading", { level: 1, name: "Tus licencias Microsoft, en autoservicio" })).toBeVisible();

  await page.getByRole("group", { name: "Idioma" }).getByRole("button", { name: "EN English" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.getByRole("heading", { level: 1, name: "Your Microsoft licenses, self-service" })).toBeVisible();
  await expect(page.getByRole("button", { name: "EN English" })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByLabel("Test user")).toBeEnabled();
  await expectAccessible(page, "portada en inglés");

  // The choice is a cookie read by the server: it survives a reload, before any client code runs.
  await page.reload();
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.getByRole("heading", { level: 1, name: "Your Microsoft licenses, self-service" })).toBeVisible();

  await page.getByRole("group", { name: "Language" }).getByRole("button", { name: "ES Español" }).click();
  await expect(page.locator("html")).toHaveAttribute("lang", "es");
  await expect(page.getByRole("heading", { level: 1, name: "Tus licencias Microsoft, en autoservicio" })).toBeVisible();
});

test("un navegador en inglés recibe el portal en inglés sin elegirlo", async ({ browser }) => {
  const context = await browser.newContext({ locale: "en-US" });
  const page = await context.newPage();
  await page.goto("/");
  await expect(page.locator("html")).toHaveAttribute("lang", "en");
  await expect(page.getByText("Development mode: simulated sign-in")).toBeVisible();
  await context.close();
});
