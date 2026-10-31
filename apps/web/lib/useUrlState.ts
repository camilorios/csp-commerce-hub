"use client";

import { usePathname, useRouter, useSearchParams } from "next/navigation";
import { useCallback, useEffect, useState } from "react";

/**
 * A piece of UI state kept in the URL query string (Diagnóstico 4.3), so it survives reloads and "back" and can be
 * shared as a link. Default values are left out of the URL.
 */
export function useUrlParam(key: string, defaultValue = ""): [string, (value: string) => void] {
  const params = useSearchParams();
  const router = useRouter();
  const pathname = usePathname();
  const value = params.get(key) ?? defaultValue;

  const setValue = useCallback((next: string) => {
    const query = new URLSearchParams(window.location.search);
    if (next === defaultValue || next === "") query.delete(key);
    else query.set(key, next);
    const qs = query.toString();
    router.replace(qs ? `${pathname}?${qs}` : pathname, { scroll: false });
  }, [key, defaultValue, pathname, router]);

  return [value, setValue];
}

/** Text input bound to a URL parameter, written after the user pauses typing (250 ms). */
export function useDebouncedUrlParam(key: string, delayMs = 250): [string, (value: string) => void] {
  const [committed, commit] = useUrlParam(key);
  const [text, setText] = useState(committed);
  const [lastCommitted, setLastCommitted] = useState(committed);

  // Follow external URL changes (back/forward) while not typing.
  if (committed !== lastCommitted) {
    setLastCommitted(committed);
    setText(committed);
  }

  useEffect(() => {
    if (text === committed) return;
    const timer = setTimeout(() => commit(text.trim()), delayMs);
    return () => clearTimeout(timer);
  }, [text, committed, commit, delayMs]);

  return [text, setText];
}
