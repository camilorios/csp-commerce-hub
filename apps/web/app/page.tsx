"use client";

import { useIsAuthenticated, useMsal } from "@azure/msal-react";
import Link from "next/link";
import { usePortalConfig } from "../components/Providers";

export default function Home() {
  const config = usePortalConfig();
  const { instance } = useMsal();
  const signedIn = useIsAuthenticated();

  return (
    <main className="center card narrow">
      <h1>{config.brand.name}</h1>
      <p className="muted">Portal de autoservicio para licencias Microsoft 365 y servicios de Azure.</p>
      {signedIn ? (
        <Link className="button" href="/portal">Ir al portal</Link>
      ) : (
        <button className="primary" onClick={() => instance.loginRedirect({ scopes: [config.entra.apiScope] })}>
          Iniciar sesión con Microsoft
        </button>
      )}
      {config.brand.supportEmail && (
        <p className="muted">Soporte: <a href={`mailto:${config.brand.supportEmail}`}>{config.brand.supportEmail}</a></p>
      )}
    </main>
  );
}
