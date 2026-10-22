"use client";

import { EventType, PublicClientApplication, type AuthenticationResult } from "@azure/msal-browser";
import { MsalProvider } from "@azure/msal-react";
import { createContext, useContext, useEffect, useState, type ReactNode } from "react";
import { isAuthConfigured, type PortalConfig } from "../lib/config";

const ConfigContext = createContext<PortalConfig | null>(null);

export function usePortalConfig(): PortalConfig {
  const config = useContext(ConfigContext);
  if (!config) throw new Error("usePortalConfig must be used inside <Providers>.");
  return config;
}

type State =
  | { kind: "loading" }
  | { kind: "error"; message: string; retry?: boolean }
  | { kind: "unconfigured"; config: PortalConfig }
  | { kind: "ready"; config: PortalConfig; msal: PublicClientApplication };

/** Removes MSAL's in-progress markers and cached request state from sessionStorage. */
function clearMsalInteraction() {
  for (const key of Object.keys(sessionStorage)) {
    if (key.startsWith("msal.") && !key.includes("account") && !key.includes("token")) sessionStorage.removeItem(key);
  }
}

export function describeAuthError(e: unknown): string {
  if (e && typeof e === "object") {
    const { errorCode, errorMessage, message } = e as { errorCode?: string; errorMessage?: string; message?: string };
    const text = (errorMessage || message || "").split("\n")[0].trim();
    return [errorCode, text].filter(Boolean).join(" — ") || "error desconocido";
  }
  return String(e);
}

async function bootstrap(): Promise<State> {
  const response = await fetch("/api/config", { cache: "no-store" });
  if (!response.ok) return { kind: "error", message: "No se pudo cargar la configuración del portal." };
  const config = (await response.json()) as PortalConfig;
  document.documentElement.style.setProperty("--brand", config.brand.primaryColor);
  document.title = config.brand.name;
  if (!isAuthConfigured(config)) return { kind: "unconfigured", config };

  const msal = new PublicClientApplication({
    auth: {
      clientId: config.entra.clientId,
      authority: `https://login.microsoftonline.com/${config.entra.tenantId}`,
      redirectUri: `${window.location.origin}/`,
      postLogoutRedirectUri: `${window.location.origin}/`,
    },
    // Tokens live in sessionStorage: cleared when the browser tab closes.
    cache: { cacheLocation: "sessionStorage" },
  });
  await msal.initialize();
  let redirect: AuthenticationResult | null = null;
  try {
    redirect = await msal.handleRedirectPromise();
  } catch (e) {
    // A failed or stale sign-in response (e.g. AADSTS error, state from another tab or an older deployment)
    // must not lock the portal: drop the response and the pending interaction so the user can sign in again.
    console.error("Sign-in redirect failed", e);
    history.replaceState(null, "", window.location.pathname);
    clearMsalInteraction();
    return { kind: "error", message: `No se pudo completar el inicio de sesión: ${describeAuthError(e)}`, retry: true };
  }
  const account = redirect?.account ?? msal.getAllAccounts()[0];
  if (account) msal.setActiveAccount(account);
  msal.addEventCallback((event) => {
    if (event.eventType === EventType.LOGIN_SUCCESS && event.payload) {
      msal.setActiveAccount((event.payload as AuthenticationResult).account);
    }
  });
  return { kind: "ready", config, msal };
}

export function Providers({ children }: { children: ReactNode }) {
  const [state, setState] = useState<State>({ kind: "loading" });

  useEffect(() => {
    bootstrap().then(setState, (e) => {
      console.error("Sign-in initialization failed", e);
      setState({ kind: "error", message: `No se pudo inicializar el inicio de sesión: ${describeAuthError(e)}`, retry: true });
    });
  }, []);

  switch (state.kind) {
    case "loading":
      return <p className="center muted" role="status">Cargando…</p>;
    case "error":
      return (
        <main className="center">
          <p className="alert" role="alert">{state.message}</p>
          {state.retry && <button className="primary" onClick={() => { clearMsalInteraction(); window.location.href = `${window.location.origin}/portal`; }}>Reintentar</button>}
        </main>
      );
    case "unconfigured":
      return (
        <ConfigContext.Provider value={state.config}>
          <main className="center card narrow">
            <h1>{state.config.brand.name}</h1>
            <p role="alert">
              El inicio de sesión con Microsoft Entra ID no está configurado. Define <code>PORTAL_API_BASE_URL</code>,{" "}
              <code>PORTAL_ENTRA_CLIENT_ID</code>, <code>PORTAL_ENTRA_TENANT_ID</code> y <code>PORTAL_ENTRA_API_SCOPE</code>.
            </p>
          </main>
        </ConfigContext.Provider>
      );
    case "ready":
      return (
        <ConfigContext.Provider value={state.config}>
          <MsalProvider instance={state.msal}>{children}</MsalProvider>
        </ConfigContext.Provider>
      );
  }
}
