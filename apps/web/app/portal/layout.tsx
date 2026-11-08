"use client";

import type { ReactNode } from "react";
import { AppShell } from "../../components/AppShell";
import { DevSignIn } from "../../components/DevSignIn";
import { usePortalAuth } from "../../lib/auth";
import { SessionProvider } from "../../lib/session";

export default function PortalLayout({ children }: { children: ReactNode }) {
  const auth = usePortalAuth();

  if (!auth.signedIn) {
    if (auth.inProgress) return <p className="center muted" role="status">Iniciando sesión…</p>;
    return (
      <main className="center card narrow">
        <h1 className="sr-only">Iniciar sesión</h1>
        <p>Debes iniciar sesión para continuar.</p>
        {auth.simulated
          ? <DevSignIn next={typeof window === "undefined" ? "/portal" : window.location.pathname + window.location.search} />
          : <button className="primary" onClick={auth.signIn}>Iniciar sesión con Microsoft</button>}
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
