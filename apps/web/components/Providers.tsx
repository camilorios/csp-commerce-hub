"use client";

import { EventType, PublicClientApplication, type AuthenticationResult } from "@azure/msal-browser";
import { MsalProvider } from "@azure/msal-react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { useTranslations } from "next-intl";
import { useRouter } from "next/navigation";
import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";
import { DevAuthProvider, MsalAuthBridge, usePortalAuth } from "../lib/auth";
import { adminConsentReturn, simulatedRedirectError } from "../lib/authErrors";
import { isAuthConfigured, isSimulatedAuth, type PortalConfig } from "../lib/config";
import { DevModeBanner } from "./DevSignIn";
import { ConsentGranted, SignInError } from "./SignInError";
import { ToastProvider } from "./ui/Toast";
import { Wordmark } from "./Wordmark";

const ConfigContext = createContext<PortalConfig | null>(null);

export function usePortalConfig(): PortalConfig {
  const config = useContext(ConfigContext);
  if (!config) throw new Error("usePortalConfig must be used inside <Providers>.");
  return config;
}

type State =
  | { kind: "loading" }
  | { kind: "error"; reason: "redirectFailed" | "initFailed"; detail: unknown; occurredAt: string; retry?: boolean }
  | { kind: "unconfigured"; config: PortalConfig }
  | { kind: "ready"; config: PortalConfig; msal: PublicClientApplication }
  /** ACCESS-AUTO-02: back from the admin consent link; a fresh sign-in picks the consent up. */
  | { kind: "consented"; config: PortalConfig; tenant?: string; signIn: () => void }
  | { kind: "simulated"; config: PortalConfig };

/** Removes MSAL's in-progress markers and cached request state from sessionStorage. */
function clearMsalInteraction() {
  for (const key of Object.keys(sessionStorage)) {
    if (key.startsWith("msal.") && !key.includes("account") && !key.includes("token")) sessionStorage.removeItem(key);
  }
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

type ErrorState = Extract<State, { kind: "error" }>;

/**
 * The sign-in error of this page load (AUTH-01). Entra's response is read once and then removed from the address, so
 * the error is kept here: a second bootstrap (React's development double effects, a language change) must show it
 * again instead of the sign-in page. "Volver a intentar" clears it.
 */
let redirectError: ErrorState | null = null;

function failRedirect(detail: unknown): ErrorState {
  history.replaceState(null, "", window.location.pathname);
  redirectError = { kind: "error", reason: "redirectFailed", detail, occurredAt: new Date().toISOString(), retry: true };
  return redirectError;
}

// The configuration comes from the server-rendered layout (Diagnóstico 4.1): no /api/config round trip before paint.
async function bootstrap(config: PortalConfig): Promise<State> {
  if (!isAuthConfigured(config)) return { kind: "unconfigured", config };
  if (redirectError) return redirectError;
  // Development/E2E only: the server already refused this mode on a production build (lib/config.ts).
  if (isSimulatedAuth(config)) {
    // An Entra error response in the address is shown like MSAL raises it, to test the error screen (AUTH-01).
    const simulated = simulatedRedirectError(window.location);
    return simulated ? failRedirect(simulated) : { kind: "simulated", config };
  }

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
    clearMsalInteraction();
    return failRedirect(e);
  }
  // ACCESS-AUTO-02: the admin consent link answers in the query string (MSAL uses the fragment).
  const consent = adminConsentReturn(window.location);
  if (consent && !consent.granted) return failRedirect({ errorCode: consent.errorCode, errorMessage: consent.errorMessage });
  if (consent?.granted) {
    history.replaceState(null, "", window.location.pathname);
    return {
      kind: "consented",
      config,
      tenant: consent.tenant,
      // A new session: the tokens cached before the consent (or before activating the role in PIM) are dropped.
      signIn: () => void msal.clearCache().catch(() => undefined)
        .then(() => msal.loginRedirect({ scopes: [config.entra.apiScope], prompt: "select_account", redirectStartPage: `${window.location.origin}/portal` })),
    };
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

  const start = useCallback(() => {
    bootstrap(config).then(setState, (e) => {
      console.error("Sign-in initialization failed", e);
      setState({ kind: "error", reason: "initFailed", detail: e, occurredAt: new Date().toISOString(), retry: true });
    });
    // The language can change later without re-running the sign-in bootstrap (formatting follows next-intl).
  }, [config]);

  useEffect(start, [start]);

  function retry() {
    redirectError = null;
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
          <div className="topbar"><div className="topbar-row"><span className="brand"><Wordmark brand={config.brand} /></span></div></div>
          <main className="content">
            <div className="skeleton skeleton-title" />
            <div className="skeleton-grid">{[0, 1, 2].map((i) => <div key={i} className="skeleton skeleton-card" />)}</div>
          </main>
        </div>
      );
    case "error":
      return (
        <SignInError
          brand={config.brand}
          clientId={config.entra.clientId}
          reason={state.reason}
          detail={state.detail}
          occurredAt={state.occurredAt}
          onRetry={state.retry ? retry : undefined}
        />
      );
    case "consented":
      return (
        <ConfigContext.Provider value={state.config}>
          <ConsentGranted brand={state.config.brand} tenant={state.tenant} onSignIn={state.signIn} />
        </ConfigContext.Provider>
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
