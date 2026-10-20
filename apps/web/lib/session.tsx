"use client";

import { InteractionRequiredAuthError } from "@azure/msal-browser";
import { useMsal } from "@azure/msal-react";
import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from "react";
import { usePortalConfig } from "../components/Providers";
import { createApi, type Api } from "./api";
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
  const { instance } = useMsal();
  const config = usePortalConfig();
  const [me, setMe] = useState<Me | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [organizationId, setOrg] = useState<string | null>(null);
  const [profileVersion, setProfileVersion] = useState(0);

  const api = useMemo(() => createApi(config.apiBaseUrl, async () => {
    const account = instance.getActiveAccount();
    if (!account) throw new Error("No hay una sesión activa.");
    const request = { scopes: [config.entra.apiScope], account };
    try {
      return (await instance.acquireTokenSilent(request)).accessToken;
    } catch (e) {
      if (e instanceof InteractionRequiredAuthError) {
        await instance.acquireTokenRedirect(request);
      }
      throw e;
    }
  }), [instance, config]);

  useEffect(() => {
    let cancelled = false;
    api.me().then((profile) => {
      if (cancelled) return;
      setMe(profile);
      const stored = readStoredOrg();
      const valid = profile.organizations.find((o) => o.id === stored) ?? profile.organizations[0];
      setOrg(valid?.id ?? null);
    }, () => !cancelled && setError("No se pudo cargar tu perfil. Verifica que tu cuenta tenga acceso al portal."));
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

  const signOut = useCallback(() => {
    void instance.logoutRedirect({ account: instance.getActiveAccount() ?? undefined });
  }, [instance]);

  if (!me) return <>{fallback(error)}</>;
  return (
    <SessionContext.Provider value={{ api, me, organizationId, setOrganizationId, refreshMe, signOut }}>
      {children}
    </SessionContext.Provider>
  );
}
