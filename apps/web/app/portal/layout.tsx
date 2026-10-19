"use client";

import { InteractionStatus } from "@azure/msal-browser";
import { useIsAuthenticated, useMsal } from "@azure/msal-react";
import type { ReactNode } from "react";
import { AppShell } from "../../components/AppShell";
import { usePortalConfig } from "../../components/Providers";
import { SessionProvider } from "../../lib/session";

export default function PortalLayout({ children }: { children: ReactNode }) {
  const signedIn = useIsAuthenticated();
  const { instance, inProgress } = useMsal();
  const config = usePortalConfig();

  if (!signedIn) {
    if (inProgress !== InteractionStatus.None) return <p className="center muted" role="status">Iniciando sesión…</p>;
    return (
      <main className="center card narrow">
        <p>Debes iniciar sesión para continuar.</p>
        <button className="primary" onClick={() => instance.loginRedirect({ scopes: [config.entra.apiScope] })}>
          Iniciar sesión con Microsoft
        </button>
      </main>
    );
  }

  return (
    <SessionProvider fallback={(error) => error
      ? <p className="center alert" role="alert">{error}</p>
      : <p className="center muted" role="status">Cargando tu perfil…</p>}>
      <AppShell>{children}</AppShell>
    </SessionProvider>
  );
}
