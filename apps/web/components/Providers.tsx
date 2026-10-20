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
  | { kind: "error"; message: string }
  | { kind: "unconfigured"; config: PortalConfig }
  | { kind: "ready"; config: PortalConfig; msal: PublicClientApplication };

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
  const redirect = await msal.handleRedirectPromise();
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
    bootstrap().then(setState, () => setState({ kind: "error", message: "No se pudo inicializar el inicio de sesión." }));
  }, []);

  switch (state.kind) {
    case "loading":
      return <p className="center muted" role="status">Cargando…</p>;
    case "error":
      return <p className="center alert" role="alert">{state.message}</p>;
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
