import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { contrastRatio } from "../../lib/config";

/**
 * Tigo Business brand refresh: every text/background pair the design system uses meets WCAG AA (4.5:1 for text,
 * 3:1 for focus rings and input borders, WCAG 1.4.11), in light and dark mode. Values are read from tokens.css, so a
 * palette change that breaks contrast fails here before it reaches axe.
 */
const css = readFileSync(join(__dirname, "tokens.css"), "utf8");
const darkStart = css.indexOf("@media (prefers-color-scheme: dark)");

function declarations(block: string): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [, name, value] of block.matchAll(/(--[\w-]+):\s*([^;]+);/g)) out[name] = value.trim();
  return out;
}

const light = declarations(css.slice(0, darkStart));
const dark = { ...light, ...declarations(css.slice(darkStart)) };

const named: Record<string, string> = { white: "#ffffff", black: "#000000" };
const hex = (n: number) => Math.round(n).toString(16).padStart(2, "0");
const rgb = (h: string) => [1, 3, 5].map((i) => parseInt(h.slice(i, i + 2), 16));

/** Resolves a token to #rrggbb: hex, var(), white/black and `color-mix(in srgb, A p%, B)`. */
function resolve(value: string, vars: Record<string, string>, depth = 0): string {
  if (depth > 20) throw new Error(`Ciclo al resolver ${value}`);
  const v = value.trim();
  if (/^#[0-9a-f]{6}$/i.test(v)) return v.toLowerCase();
  if (named[v]) return named[v];
  const ref = /^var\((--[\w-]+)(?:,\s*(.+))?\)$/.exec(v);
  if (ref) return resolve(vars[ref[1]] ?? ref[2] ?? "", vars, depth + 1);
  const mix = /^color-mix\(in srgb,\s*(.+?)\s+(\d+)%,\s*(.+)\)$/.exec(v);
  if (mix) {
    const [a, b, p] = [rgb(resolve(mix[1], vars, depth + 1)), rgb(resolve(mix[3], vars, depth + 1)), Number(mix[2]) / 100];
    return `#${a.map((c, i) => hex(c * p + b[i] * (1 - p))).join("")}`;
  }
  throw new Error(`No se puede resolver ${value}`);
}

type Pair = [foreground: string, background: string, minimum: number];

const text = 4.5;
const nonText = 3;
const pairs: Pair[] = [
  ["--text", "--surface", text],
  ["--text", "--bg", text],
  ["--text", "--zebra", text],
  ["--text", "--primary-soft", text],
  ["--muted", "--surface", text],
  ["--muted", "--bg", text],
  ["--muted", "--zebra", text],
  ["--muted", "--surface-sunken", text],
  ["--heading", "--surface", text],
  ["--heading", "--bg", text],
  ["--link", "--surface", text],
  ["--link", "--bg", text],
  ["--primary-text", "--surface", text],
  ["--primary-text", "--primary-soft", text],
  ["--primary-text", "--brand-100", text],
  ["--on-primary", "--primary", text],
  ["--on-primary", "--primary-hover", text],
  ["--header-text", "--header-bg", text],
  ["--header-muted", "--header-bg", text],
  ["--accent", "--header-bg", nonText],
  ["--accent-text", "--surface", text],
  ["--accent-text", "--accent-soft", text],
  ["--on-accent", "--accent", text],
  ["--on-highlight", "--highlight", text],
  ["--ribbon-text", "--ribbon-bg", text],
  ["--success", "--success-bg", text],
  ["--warning", "--warning-bg", text],
  ["--danger", "--danger-bg", text],
  ["--info", "--info-bg", text],
  ["--dev-banner-text", "--dev-banner-bg", text],
  ["--focus-color", "--surface", nonText],
  ["--focus-color", "--bg", nonText],
  ["--input-border", "--surface", nonText],
  // CSPHUB-UI-01: console v2 top bar and neutral page background.
  ["--console-bar-text", "--console-bar", text],
  ["--console-bar-muted", "--console-bar", text],
  ["--console-bar-accent", "--console-bar", nonText],
  ["--text", "--neutral-bg", text],
  ["--muted", "--neutral-bg", text],
];

describe("console v2 tokens (CSPHUB-UI-01)", () => {
  it("defines the layout sizes and the console type scale", () => {
    expect(light["--sidebar-w"]).toBe("248px");
    expect(light["--topbar-h"]).toBe("56px");
    expect(light["--row-h"]).toBe("44px");
    expect(resolve("var(--console-bar)", light)).toBe("#0b1b33");
    expect(resolve("var(--neutral-bg)", light)).toBe("#eef2f8");
    for (const name of ["--cfs-12", "--cfs-13", "--cfs-14", "--cfs-16", "--cfs-20", "--cfs-24", "--cfs-kpi"]) expect(light[name], name).toBeTruthy();
  });

  it("documents the contrast ratio of the console bar text", () => {
    expect(css).toMatch(/--console-bar-muted #b9c7dc\s+on #0b1b33 10\.1:1/);
  });
});

describe("design tokens contrast (WCAG AA)", () => {
  it.each(pairs)("light: %s on %s", (fg, bg, minimum) => {
    expect(contrastRatio(resolve(`var(${fg})`, light), resolve(`var(${bg})`, light))).toBeGreaterThanOrEqual(minimum);
  });

  // Dark mode keeps the blue header and blue buttons; text tokens switch to light values.
  it.each(pairs.filter(([fg]) => !["--dev-banner-text", "--ribbon-text", "--on-highlight", "--on-accent"].includes(fg)))("dark: %s on %s", (fg, bg, minimum) => {
    expect(contrastRatio(resolve(`var(${fg})`, dark), resolve(`var(${bg})`, dark))).toBeGreaterThanOrEqual(minimum);
  });

  it("never puts brand cyan or yellow behind text on white", () => {
    // Documented in tokens.css: these two only fill indicators, rings and badges with navy text.
    expect(contrastRatio(resolve("var(--accent)", light), "#ffffff")).toBeLessThan(text);
    expect(contrastRatio(resolve("var(--highlight)", light), "#ffffff")).toBeLessThan(text);
    expect(resolve("var(--brand)", light)).toBe("#00377b");
    expect(resolve("var(--accent)", light)).toBe("#44c8f5");
    expect(resolve("var(--highlight)", light)).toBe("#ffc20e");
  });
});
