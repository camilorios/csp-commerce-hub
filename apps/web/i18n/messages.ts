import type { Language } from "./config";
import en from "../messages/en.json";
import es from "../messages/es.json";

/** Message catalogs by language. Spanish is the source of truth; English must have exactly the same keys. */
export const catalogs: Record<Language, typeof es> = { es, en };

export type Messages = typeof es;
