"use client";

import { EventType, PublicClientApplication, type AuthenticationResult } from "@azure/msal-browser";
import { MsalProvider } from "@azure/msal-react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { useLocale, useTranslations } from "next-intl";
import { useRouter } from "next/navigation";
import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";
import { DevAuthProvider, MsalAuthBridge, usePortalAuth } from "../lib/auth";
import { isAuthConfigured, isSimulatedAuth, type PortalConfig } from "../lib/config";
import { configureFormatting } from "../lib/format";
import { DevModeBanner } from "./DevSignIn";
import { ToastProvider } from "./ui/Toast";

const ConfigContext = createContext<PortalConfig | null>(null);

export function usePortalConfig(): PortalConfig {
  const config = useContext(ConfigContext);
  if (!config) throw new Error("usePortalConfig must be used inside <Providers>.");
  return config;
}

type State =
  | { kind: "loading" }
  | { kind: "error"; reason: "redirectFailed" | "initFailed"; detail: unknown; retry?: boolean }
  | { kind: "unconfigured"; config: PortalConfig }
  | { kind: "ready"; config: PortalConfig; msal: PublicClientApplication }
  | { kind: "simulated"; config: PortalConfig };

/** Removes MSAL's in-progress markers and cached request state from sessionStorage. */
function clearMsalInteraction() {
  for (const key of Object.keys(sessionStorage)) {
    if (key.startsWith("msal.") && !key.includes("account") && !key.includes("token")) sessionStorage.removeItem(key);
  }
}

/** First line of an MSAL error with its code; `unknown` (already translated) when the error says nothing. */
export function describeAuthError(e: unknown, unknown = "?"): string {
  if (e && typeof e === "object") {
    const { errorCode, errorMessage, message } = e as { errorCode?: string; errorMessage?: string; message?: string };
    const text = (errorMessage || message || "").split("\n")[0].trim();
    return [errorCode, text].filter(Boolean).join(" — ") || unknown;
  }
  return String(e);
}

/** Shared data cache (Diagnóstico 4.2): queries are deduplicated across pages; only reads are retried. */
export function createQueryClient() {
  return new QueryClient({
    defaultOptions: {
      queries: { staleTime: 30_000, retry: 1, refetchOnWindowFocus: false },
      mutations: { retry: false },
    },
  });
}

// The configuration comes from the server-rendered layout (Diagnóstico 4.1): no /api/config round trip before paint.
async function bootstrap(config: PortalConfig, locale: string): Promise<State> {
  configureFormatting(locale, config.timeZone);
  if (!isAuthConfigured(config)) return { kind: "unconfigured", config };
  // Development/E2E only: the server already refused this mode on a production build (lib/config.ts).
  if (isSimulatedAuth(config)) return { kind: "simulated", config };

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
    return { kind: "error", reason: "redirectFailed", detail: e, retry: true };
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

function SimulatedAuthBanner() {
  return <DevModeBanner userLabel={usePortalAuth().userLabel} />;
}

export function Providers({ children, config }: { children: ReactNode; config: PortalConfig }) {
  const [state, setState] = useState<State>({ kind: "loading" });
  const [queryClient] = useState(createQueryClient);
  const router = useRouter();
  const t = useTranslations();
  const locale = useLocale();

  const start = useCallback(() => {
    bootstrap(config, locale).then(setState, (e) => {
      console.error("Sign-in initialization failed", e);
      setState({ kind: "error", reason: "initFailed", detail: e, retry: true });
    });
    // The language can change later without re-running the sign-in bootstrap (formatting follows it below).
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [config]);

  // Legacy formatters of lib/format.ts follow the active language too (screens move to useFormat()).
  useEffect(() => configureFormatting(locale, config.timeZone), [locale, config.timeZone]);

  useEffect(start, [start]);

  function retry() {
    clearMsalInteraction();
    setState({ kind: "loading" });
    router.replace("/portal");
    start();
  }

  return <QueryClientProvider client={queryClient}>{render()}</QueryClientProvider>;

  function render() {
  switch (state.kind) {
    case "loading":
      return (
        <div className="app-skeleton" role="status" aria-label={t("common.loadingPortal")}>
          <div className="topbar"><div className="topbar-row"><span className="brand"><span className="brand-mark" aria-hidden="true" />{config.brand.name}</span></div></div>
          <main className="content">
            <div className="skeleton skeleton-title" />
            <div className="skeleton-grid">{[0, 1, 2].map((i) => <div key={i} className="skeleton skeleton-card" />)}</div>
          </main>
        </div>
      );
    case "error":
      return (
        <main className="center">
          <p className="alert" role="alert">{t(`auth.${state.reason}`, { detail: describeAuthError(state.detail, t("errors.unknownAuth")) })}</p>
          {state.retry && <button className="primary" onClick={retry}>{t("common.retry")}</button>}
        </main>
      );
    case "unconfigured":
      return (
        <ConfigContext.Provider value={state.config}>
          <main className="center card narrow">
            <h1>{state.config.brand.name}</h1>
            <p role="alert">
              {t("auth.unconfiguredBefore")} <code>PORTAL_API_BASE_URL</code>,{" "}
              <code>PORTAL_ENTRA_CLIENT_ID</code>, <code>PORTAL_ENTRA_TENANT_ID</code> {t("auth.and")} <code>PORTAL_ENTRA_API_SCOPE</code>.
            </p>
          </main>
        </ConfigContext.Provider>
      );
    case "ready":
      return (
        <ConfigContext.Provider value={state.config}>
          <MsalProvider instance={state.msal}>
            <MsalAuthBridge apiScope={state.config.entra.apiScope}><ToastProvider>{children}</ToastProvider></MsalAuthBridge>
          </MsalProvider>
        </ConfigContext.Provider>
      );
    case "simulated":
      return (
        <ConfigContext.Provider value={state.config}>
          <DevAuthProvider>
            <SimulatedAuthBanner />
            <ToastProvider>{children}</ToastProvider>
          </DevAuthProvider>
        </ConfigContext.Provider>
      );
  }
  }
}
