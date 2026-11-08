import { parse, TYPE, type MessageFormatElement } from "@formatjs/icu-messageformat-parser";
import { describe, expect, it } from "vitest";
import { languages } from "./config";
import { catalogs } from "./messages";

type Tree = { [key: string]: string | Tree };

function flatten(tree: Tree, prefix = ""): Map<string, string> {
  const out = new Map<string, string>();
  for (const [key, value] of Object.entries(tree)) {
    const path = prefix ? `${prefix}.${key}` : key;
    if (typeof value === "string") out.set(path, value);
    else for (const [k, v] of flatten(value, path)) out.set(k, v);
  }
  return out;
}

/** Argument names a message uses ({name}, {n, plural, …}, <tag>…</tag>), including those nested in plural/select. */
function argumentsOf(elements: MessageFormatElement[], found = new Set<string>()): Set<string> {
  for (const el of elements) {
    if (el.type === TYPE.literal || el.type === TYPE.pound) continue;
    found.add(el.value);
    if (el.type === TYPE.plural || el.type === TYPE.select) for (const option of Object.values(el.options)) argumentsOf(option.value, found);
    if (el.type === TYPE.tag) argumentsOf(el.children, found);
  }
  return found;
}

const flat = Object.fromEntries(languages.map((l) => [l, flatten(catalogs[l] as unknown as Tree)])) as Record<(typeof languages)[number], Map<string, string>>;

describe("message catalogs (Diagnóstico UX-12)", () => {
  it("es and en have exactly the same keys", () => {
    const es = [...flat.es.keys()].sort();
    const en = [...flat.en.keys()].sort();
    expect(en.filter((k) => !flat.es.has(k)), "keys only in en.json").toEqual([]);
    expect(es.filter((k) => !flat.en.has(k)), "keys missing from en.json").toEqual([]);
  });

  it.each(languages)("every %s message is valid ICU and not empty", (language) => {
    for (const [key, message] of flat[language]) {
      expect(message.trim(), `${language}:${key}`).not.toBe("");
      expect(() => parse(message), `${language}:${key}`).not.toThrow();
    }
  });

  it("translations use the same placeholders as Spanish", () => {
    for (const [key, es] of flat.es) {
      const expected = [...argumentsOf(parse(es))].sort();
      expect([...argumentsOf(parse(flat.en.get(key) ?? ""))].sort(), key).toEqual(expected);
    }
  });
});
