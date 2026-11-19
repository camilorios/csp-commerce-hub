"use client";

import { InteractionRequiredAuthError, InteractionStatus } from "@azure/msal-browser";
import { useIsAuthenticated, useMsal } from "@azure/msal-react";
import { useTranslations } from "next-intl";
import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from "react";
import type { SignedInIdentity } from "./accessErrors";

/**
 * What the pages need from sign-in, independent of how it happens: Microsoft Entra ID through MSAL, or the simulated
 * sign-in of local development and E2E tests (PORTAL_AUTH_MODE=dev|test, Diagnóstico 8 and 4.6).
 */
export interface PortalAuth {
  simulated: boolean;
  signedIn: boolean;
  /** A sign-in or sign-out redirect is under way. */
  inProgress: boolean;
  /** Display name of the simulated user; null with MSAL (the profile comes from /me). */
  userLabel: string | null;
  signIn: () => void;
  signOut: () => void;
  getToken: () => Promise<string>;
  /**
   * ACCESS-AUTO-02: tenant and object ID of the signed-in account, as the browser knows them (MSAL), so the access screen
   * can show them even when the API did not answer. Null with the simulated sign-in or before signing in.
   */
  identity?: SignedInIdentity | null;
}

const AuthContext = createContext<PortalAuth | null>(null);

export function usePortalAuth(): PortalAuth {
  const auth = useContext(AuthContext);
  if (!auth) throw new Error("usePortalAuth must be used inside an auth provider.");
  return auth;
}

/** Test helper: provides a fixed auth state. */
export function AuthTestProvider({ value, children }: { value: PortalAuth; children: ReactNode }) {
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

/** Microsoft Entra ID: must be rendered inside MsalProvider. */
export function MsalAuthBridge({ apiScope, children }: { apiScope: string; children: ReactNode }) {
  const { instance, inProgress } = useMsal();
  const signedIn = useIsAuthenticated();
  const t = useTranslations("errors");

  const getToken = useCallback(async () => {
    const account = instance.getActiveAccount();
    if (!account) throw new Error(t("noActiveSession"));
    const request = { scopes: [apiScope], account };
    try {
      return (await instance.acquireTokenSilent(request)).accessToken;
    } catch (e) {
      if (e instanceof InteractionRequiredAuthError) {
        await instance.acquireTokenRedirect(request);
      }
      throw e;
    }
  }, [instance, apiScope, t]);

  const active = instance.getActiveAccount();
  const tenantId = active?.tenantId ?? null;
  const objectId = (active?.idTokenClaims?.oid as string | undefined) ?? active?.localAccountId ?? null;
  const value = useMemo<PortalAuth>(() => ({
    simulated: false,
    signedIn,
    inProgress: inProgress !== InteractionStatus.None,
    userLabel: null,
    signIn: () => void instance.loginRedirect({ scopes: [apiScope] }),
    signOut: () => void instance.logoutRedirect({ account: instance.getActiveAccount() ?? undefined }),
    getToken,
    identity: tenantId || objectId ? { tenantId, objectId } : null,
  }), [signedIn, inProgress, instance, apiScope, getToken, tenantId, objectId]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export const DEV_USER_KEY = "cspch.devUser";
export const DEV_SIGN_IN_ID = "dev-user";

export interface DevUser {
  key: string;
  name: string;
  email: string;
  description: string;
  isPartner: boolean;
}

/** Bearer token understood by the API's Auth:Mode=Dev handler. */
export const devToken = (userKey: string) => `dev.${userKey}`;

function readDevUser(): { key: string; name: string } | null {
  try {
    const raw = window.sessionStorage.getItem(DEV_USER_KEY);
    return raw ? (JSON.parse(raw) as { key: string; name: string }) : null;
  } catch {
    return null;
  }
}

interface DevAuth extends PortalAuth {
  choose: (user: Pick<DevUser, "key" | "name">) => void;
}

/**
 * Simulated sign-in: the chosen user lives in sessionStorage (cleared with the tab) and every API call carries
 * "Bearer dev.<user>". Only reachable when the server allowed PORTAL_AUTH_MODE=dev|test.
 */
export function DevAuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState(readDevUser);
  const t = useTranslations("errors");

  const value = useMemo<DevAuth>(() => ({
    simulated: true,
    signedIn: user !== null,
    inProgress: false,
    userLabel: user?.name ?? null,
    // The chooser (DevSignIn) is shown wherever a sign-in is needed; this only moves focus to it.
    signIn: () => document.getElementById(DEV_SIGN_IN_ID)?.focus(),
    signOut: () => {
      try {
        window.sessionStorage.removeItem(DEV_USER_KEY);
      } catch {
        // Storage unavailable: the in-memory state is enough.
      }
      setUser(null);
      // Full reload to the landing page: drops every cached query of the previous user.
      window.location.replace(`${window.location.origin}/`);
    },
    getToken: async () => {
      if (!user) throw new Error(t("noActiveSession"));
      return devToken(user.key);
    },
    choose: (chosen) => {
      const next = { key: chosen.key, name: chosen.name };
      try {
        window.sessionStorage.setItem(DEV_USER_KEY, JSON.stringify(next));
      } catch {
        // Storage unavailable (private mode): the choice lasts for this page view.
      }
      setUser(next);
    },
  }), [user, t]);

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

/** Picks the simulated user; only meaningful inside {@link DevAuthProvider}. */
export function useDevSignIn(): ((user: Pick<DevUser, "key" | "name">) => void) | null {
  const auth = useContext(AuthContext) as DevAuth | null;
  return auth && auth.simulated && "choose" in auth ? auth.choose : null;
}
