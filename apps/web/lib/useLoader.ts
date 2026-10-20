"use client";

import { useCallback, useEffect, useState } from "react";
import { ApiError } from "./api";

export interface Loaded<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  reload: () => void;
}

export function errorMessage(e: unknown): string {
  return e instanceof ApiError ? e.userMessage : "Ocurrió un error inesperado. Inténtalo de nuevo.";
}

/** Runs an async loader whenever its dependencies change, tracking loading and error state. */
export function useLoader<T>(load: (() => Promise<T>) | null, deps: unknown[]): Loaded<T> {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [version, setVersion] = useState(0);

  useEffect(() => {
    if (!load) return;
    let cancelled = false;
    // State is only set from the async callbacks; previous data stays visible while reloading.
    load().then(
      (value) => { if (!cancelled) { setData(value); setError(null); } },
      (e) => { if (!cancelled) setError(errorMessage(e)); },
    );
    return () => { cancelled = true; };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- callers pass explicit deps
  }, [...deps, version]);

  const reload = useCallback(() => setVersion((v) => v + 1), []);
  return { data, error, loading: load !== null && data === null && error === null, reload };
}
