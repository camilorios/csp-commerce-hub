import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative } from "node:path";
import { describe, expect, it } from "vitest";

/**
 * CSPHUB-UI-02: component styles live in CSS Modules and read only design tokens (var(--…)); raw colors belong in
 * app/styles/tokens.css with their contrast ratio.
 */
const ROOT = join(__dirname, "..", "..");
function modules(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (name === "node_modules" || name.startsWith(".")) return [];
    if (statSync(path).isDirectory()) return modules(path);
    return name.endsWith(".module.css") ? [path] : [];
  });
}

const RAW_COLOR = /#[0-9a-f]{3,8}\b|\b(rgba?|hsla?)\(|(?<![-\w])(white|black|red|blue|green|gray|grey)(?![-\w])/i;

describe("CSS Modules use tokens only (CSPHUB-UI-02)", () => {
  const files = [...modules(join(ROOT, "components")), ...modules(join(ROOT, "app"))];

  it("finds the component modules", () => {
    expect(files.length).toBeGreaterThan(0);
  });

  it.each(files.map((f) => [relative(ROOT, f), f]))("%s has no raw colors", (_, file) => {
    const css = readFileSync(file, "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
    const offending = css.split("\n").filter((line) => RAW_COLOR.test(line.replace(/var\(--[\w-]+\)/g, "")));
    expect(offending).toEqual([]);
  });
});
