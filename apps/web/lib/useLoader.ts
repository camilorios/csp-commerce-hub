"use client";

import { useCallback, useEffect, useState } from "react";
import baseMessages from "../messages/es.json";
import { ApiError } from "./api";
import { useErrorMessage } from "./i18n";

export interface Loaded<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  reload: () => void;
}

/**
 * Message in the base language (Spanish): API errors are translated; the portal's own validation errors (plain Error)
 * keep their text. Components use `useErrorMessage()` from lib/i18n, which follows the active language.
 */
export function errorMessage(e: unknown): string {
  if (e instanceof ApiError) return e.userMessage;
  if (e instanceof Error && e.name === "Error" && e.message) return e.message;
  return baseMessages.errors.unexpected;
}

const sameDeps = (a: readonly unknown[], b: readonly unknown[]) => a.length === b.length && a.every((v, i) => Object.is(v, b[i]));

/**
 * Runs an async loader whenever its dependencies change, tracking loading and error state. Results are tagged with
 * the dependencies they were loaded for: after a dependency change (e.g. another organization) the previous data is
 * never returned, while a plain reload() keeps it visible until the new result arrives.
 */
export function useLoader<T>(load: (() => Promise<T>) | null, deps: unknown[]): Loaded<T> {
  const [result, setResult] = useState<{ deps: unknown[]; data: T | null; error: unknown } | null>(null);
  const describe = useErrorMessage();
  const [version, setVersion] = useState(0);

  useEffect(() => {
    if (!load) return;
    let cancelled = false;
    const loadedFor = deps;
    load().then(
      (value) => { if (!cancelled) setResult({ deps: loadedFor, data: value, error: null }); },
      (e) => { if (!cancelled) setResult({ deps: loadedFor, data: null, error: e ?? new Error() }); },
    );
    return () => { cancelled = true; };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- callers pass explicit deps
  }, [...deps, version]);

  const reload = useCallback(() => setVersion((v) => v + 1), []);
  const current = result && sameDeps(result.deps, deps) ? result : null;
  return {
    data: current?.data ?? null,
    // Translated when shown, so a language change also applies to an error already on screen.
    error: current?.error != null ? describe(current.error) : null,
    loading: load !== null && current === null,
    reload,
  };
}
