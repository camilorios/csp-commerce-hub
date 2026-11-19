"use client";

import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { AccessDeniedPanel } from "../components/AccessDeniedPanel";
import { usePortalConfig } from "../components/Providers";
import { accessViewFromError, type AccessView } from "./accessErrors";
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

/**
 * Loads the signed-in user's profile and memberships and exposes an authenticated API client. When the profile cannot be
 * loaded (ACCESS-AUTO-02) the access screen says why (`errorScreen`), never the old generic «No se pudo cargar tu perfil».
 */
export function SessionProvider({ children, fallback, errorScreen }: {
  children: ReactNode;
  /** While the profile loads. */
  fallback: ReactNode;
  /** Frames the access screen (e.g. the sign-in card layout); the screen itself is {@link AccessDeniedPanel}. */
  errorScreen?: (panel: ReactNode) => ReactNode;
}) {
  const auth = usePortalAuth();
  const { getToken, identity = null } = auth;
  const config = usePortalConfig();
  const [me, setMe] = useState<Me | null>(null);
  const [error, setError] = useState<AccessView | null>(null);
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
    }, (e: unknown) => {
      if (cancelled) return;
      console.error("Loading the profile failed", e);
      setError(accessViewFromError(e, identity));
    });
    return () => { cancelled = true; };
    // The identity only decorates the error screen; it must not reload the profile.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, profileVersion]);

  const refreshMe = useCallback(() => {
    setError(null);
    setProfileVersion((v) => v + 1);
  }, []);

  const setOrganizationId = useCallback((id: string) => {
    setOrg(id);
    try {
      window.localStorage.setItem(ORG_KEY, id);
    } catch {
      // Storage unavailable (private mode); selection still works for this page view.
    }
  }, []);

  const signOut = auth.signOut;

  if (!me && error) {
    const panel = <AccessDeniedPanel view={error} brand={config.brand.name} supportEmail={config.brand.supportEmail} onSignOut={signOut} onRetry={refreshMe} />;
    return <>{errorScreen ? errorScreen(panel) : panel}</>;
  }
  if (!me) return <>{fallback}</>;
  return (
    <SessionContext.Provider value={{ api, me, organizationId, setOrganizationId, refreshMe, signOut }}>
      {children}
    </SessionContext.Provider>
  );
}
