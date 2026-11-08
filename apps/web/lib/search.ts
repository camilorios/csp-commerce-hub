import Fuse, { type FuseOptionKey, type IFuseOptions } from "fuse.js";
import type { CatalogItem } from "./types";

/**
 * Tolerant marketplace search (Diagnóstico UX-09). Runs in the browser over the catalog that is already loaded:
 * accents and case are ignored ("basico" finds "Básico"), common words map to Microsoft product names ("correo" finds
 * Exchange Online, "teams" puts Microsoft Teams Essentials first) and small typos are forgiven ("copilt", "premum").
 * Every word of the query must match, so "e3 teams" narrows instead of widening.
 */

/** Lowercase, without accents or punctuation, single spaces: "Microsoft 365 Básico (sin Teams)" → "microsoft 365 basico sin teams". */
export function normalize(text: string): string {
  return text.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLowerCase().replace(/[^a-z0-9]+/g, " ").trim();
}

/**
 * Words people type → names as they appear in the Microsoft catalog. Keys and values are already normalized.
 * A synonym found in the product name ranks above a plain match of the word itself.
 */
export const SYNONYMS: Record<string, string[]> = {
  teams: ["microsoft teams essentials", "teams essentials"],
  e1: ["office 365 e1"],
  e3: ["microsoft 365 e3", "office 365 e3"],
  e5: ["microsoft 365 e5", "office 365 e5"],
  f1: ["microsoft 365 f1"],
  f3: ["microsoft 365 f3"],
  copilot: ["microsoft 365 copilot"],
  office: ["office 365", "microsoft 365 apps", "business standard"],
  word: ["microsoft 365 apps", "business standard"],
  excel: ["microsoft 365 apps", "business standard"],
  correo: ["exchange online"],
  email: ["exchange online"],
  mail: ["exchange online"],
  outlook: ["exchange online"],
  exchange: ["exchange online"],
  seguridad: ["defender", "security", "entra id"],
  security: ["defender", "entra id"],
  antivirus: ["defender"],
  telefonia: ["teams phone"],
  llamadas: ["teams phone"],
  phone: ["teams phone"],
  basico: ["business basic"],
  basic: ["business basic"],
  estandar: ["business standard"],
  standard: ["business standard"],
  premium: ["business premium"],
  powerbi: ["power bi"],
  bi: ["power bi"],
  nube: ["azure"],
  cloud: ["azure"],
};

/** Words shorter than this only match exactly (as part of a word): "e5" must never fuzzy-match "e3". */
const FUZZY_MIN_LENGTH = 4;

/** Fuse score (0 = perfect, 1 = nothing) above which a fuzzy match is discarded. */
const FUZZY_THRESHOLD = 0.34;

const fields = (i: CatalogItem) => ({
  name: normalize(i.name),
  other: normalize([i.sku, i.description ?? "", i.bestFor ?? "", ...(i.highlights ?? [])].join(" ")),
});

const keys: FuseOptionKey<CatalogItem>[] = [
  { name: "name", weight: 0.7 },
  { name: "sku", weight: 0.1 },
  { name: "bestFor", weight: 0.1 },
  { name: "highlights", weight: 0.05 },
  { name: "description", weight: 0.05 },
];

const fuseOptions: IFuseOptions<CatalogItem> = {
  keys,
  includeScore: true,
  ignoreLocation: true,
  threshold: FUZZY_THRESHOLD,
  minMatchCharLength: FUZZY_MIN_LENGTH - 1,
  // Index normalized text so accents and case never count as typos.
  getFn: (item, path) => {
    const value = Fuse.config.getFn(item, path);
    return Array.isArray(value) ? value.map((v) => normalize(String(v))) : value == null ? "" : normalize(String(value));
  },
};

// One index per loaded catalog (the array TanStack Query returns is stable until the next fetch).
const indexes = new WeakMap<CatalogItem[], { fuse: Fuse<CatalogItem>; text: Map<string, { name: string; other: string }> }>();

function indexFor(items: CatalogItem[]) {
  let index = indexes.get(items);
  if (!index) {
    index = { fuse: new Fuse(items, fuseOptions), text: new Map(items.map((i) => [i.id, fields(i)])) };
    indexes.set(items, index);
  }
  return index;
}

/** Whole-word prefix match: "e3" matches "microsoft 365 e3" but not "e30"; "micro" matches "microsoft". */
function containsWord(haystack: string, needle: string): boolean {
  return ` ${haystack}`.includes(` ${needle}`);
}

/**
 * Items that match every word of the query, best first. The score is 0 or less for exact matches in the name and
 * grows with how loose the match is; callers sort by it for "Relevancia".
 */
export function searchCatalog(items: CatalogItem[], query: string): { item: CatalogItem; score: number }[] {
  const words = normalize(query).split(" ").filter(Boolean);
  if (words.length === 0) return items.map((item) => ({ item, score: 0 }));
  const { fuse, text } = indexFor(items);

  const scores = new Map<string, number>(items.map((i) => [i.id, 0]));
  for (const word of words) {
    const fuzzy = word.length >= FUZZY_MIN_LENGTH
      ? new Map(fuse.search(word).map((r) => [r.item.id, r.score ?? 1]))
      : new Map<string, number>();
    const synonyms = SYNONYMS[word] ?? [];
    for (const [id, total] of scores) {
      const t = text.get(id)!;
      const wordScore =
        synonyms.some((s) => containsWord(t.name, s)) ? -0.1
          : containsWord(t.name, word) ? 0
            : synonyms.some((s) => containsWord(t.other, s)) || containsWord(t.other, word) ? 0.2
              : fuzzy.has(id) ? 0.3 + fuzzy.get(id)!
                : null;
      if (wordScore === null) scores.delete(id);
      else scores.set(id, total + wordScore);
    }
  }
  return items.filter((i) => scores.has(i.id)).map((item) => ({ item, score: scores.get(item.id)! }))
    .sort((a, b) => a.score - b.score);
}
