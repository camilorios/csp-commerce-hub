import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, it } from "vitest";

/**
 * UX-CAT-01: the partner console uses its own density tokens (smaller type, tighter cells) only inside .console, the
 * money boxes of the catalog cards never let an amount overflow, and the price-list import table is compact.
 */
const tokens = readFileSync(join(__dirname, "tokens.css"), "utf8");
const globals = readFileSync(join(__dirname, "..", "globals.css"), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");

/** Selectors of every rule in globals.css that reads a var(--console-…) token. */
function selectorsUsing(prefix: string): string[] {
  const out: string[] = [];
  for (const [, selector, body] of globals.matchAll(/([^{}]+)\{([^{}]*)\}/g)) if (body.includes(`var(${prefix}`)) out.push(selector.trim());
  return out;
}

describe("console density (UX-CAT-01)", () => {
  it("defines the console type and cell tokens in tokens.css", () => {
    for (const name of ["--console-fs-base", "--console-fs-cell", "--console-fs-label", "--console-cell-py", "--console-cell-px", "--console-cell-py-compact", "--console-cell-px-compact"])
      expect(tokens, name).toMatch(new RegExp(`${name}:\\s*[^;]+;`));
  });

  it("applies them only inside .console or the console's catalog cards", () => {
    const selectors = [...selectorsUsing("--console-fs"), ...selectorsUsing("--console-cell")];
    expect(selectors.length).toBeGreaterThan(0);
    for (const selector of selectors)
      for (const part of selector.split(","))
        expect(part.trim(), selector).toMatch(/^\.console\b|^\.money\b/);
    // .money only exists in the console's catalog editor (admin cards).
    expect(globals).toMatch(/\.admin-card\s*\{[^}]*container:\s*admin-card\s*\/\s*inline-size/);
  });

  it("money boxes fit as many columns as their card allows and amounts never wrap", () => {
    expect(globals).toMatch(/\.money\s*\{[^}]*grid-template-columns:\s*repeat\(auto-fit,\s*minmax\(min\(100%,\s*6rem\),\s*1fr\)\)/);
    expect(globals).toMatch(/\.money dd\s*\{[^}]*white-space:\s*nowrap[^}]*font-variant-numeric:\s*tabular-nums/);
    expect(globals).toMatch(/@container admin-card/);
  });

  it("the compact import table keeps amounts and the add-on tag on one line", () => {
    expect(globals).toMatch(/\.console table\.table-compact td\.num[^{]*\{[^}]*white-space:\s*nowrap/);
    expect(globals).toMatch(/\.console table\.table-compact td \.tag\s*\{[^}]*display:\s*block[^}]*white-space:\s*nowrap/);
  });
});
