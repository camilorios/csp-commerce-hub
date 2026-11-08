"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { useTranslations } from "next-intl";
import { usePortalConfig } from "../components/Providers";
import { createApi, type Api } from "./api";
import { usePortalAuth } from "./auth";
import type { Me } from "./types";

const ORG_KEY = "cspch.organizationId";

interface Session {
  api: Api;
  me: Me;
  organizationId: string | null;
  setOrganizationId: (id: string) => void;
  /** Reloads memberships and roles, e.g. after adding yourself to an organization. */
  refreshMe: () => void;
  signOut: () => void;
}

const SessionContext = createContext<Session | null>(null);

export function useSession(): Session {
  const session = useContext(SessionContext);
  if (!session) throw new Error("useSession must be used inside <SessionProvider>.");
  return session;
}

function readStoredOrg(): string | null {
  try {
    return window.localStorage.getItem(ORG_KEY);
  } catch {
    return null;
  }
}

/** Loads the signed-in user's profile and memberships and exposes an authenticated API client. */
export function SessionProvider({ children, fallback }: { children: ReactNode; fallback: (error: string | null) => ReactNode }) {
  const auth = usePortalAuth();
  const { getToken } = auth;
  const config = usePortalConfig();
  const [me, setMe] = useState<Me | null>(null);
  const [error, setError] = useState<"profile" | null>(null);
  const t = useTranslations("errors");
  const [organizationId, setOrg] = useState<string | null>(null);
  const [profileVersion, setProfileVersion] = useState(0);

  const api = useMemo(() => createApi(config.apiBaseUrl, getToken), [getToken, config.apiBaseUrl]);

  useEffect(() => {
    let cancelled = false;
    api.me().then((profile) => {
      if (cancelled) return;
      setMe(profile);
      const stored = readStoredOrg();
      const valid = profile.organizations.find((o) => o.id === stored) ?? profile.organizations[0];
      setOrg(valid?.id ?? null);
    }, () => !cancelled && setError("profile"));
    return () => { cancelled = true; };
  }, [api, profileVersion]);

  const refreshMe = useCallback(() => setProfileVersion((v) => v + 1), []);

  const setOrganizationId = useCallback((id: string) => {
    setOrg(id);
    try {
      window.localStorage.setItem(ORG_KEY, id);
    } catch {
      // Storage unavailable (private mode); selection still works for this page view.
    }
  }, []);

  const signOut = auth.signOut;

  if (!me) return <>{fallback(error ? t(error) : null)}</>;
  return (
    <SessionContext.Provider value={{ api, me, organizationId, setOrganizationId, refreshMe, signOut }}>
      {children}
    </SessionContext.Provider>
  );
}
