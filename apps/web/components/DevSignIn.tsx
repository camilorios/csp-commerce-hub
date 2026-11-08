"use client";

import { FlaskConical } from "lucide-react";
import { useRouter } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { DEV_SIGN_IN_ID, useDevSignIn, type DevUser } from "../lib/auth";
import { usePortalConfig } from "./Providers";

/** User chooser of the simulated sign-in (PORTAL_AUTH_MODE=dev|test). The list comes from the API's dev mode. */
export function DevSignIn({ next = "/portal" }: { next?: string }) {
  const config = usePortalConfig();
  const choose = useDevSignIn();
  const router = useRouter();
  const [users, setUsers] = useState<DevUser[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [selected, setSelected] = useState("");

  useEffect(() => {
    let cancelled = false;
    fetch(`${config.apiBaseUrl}/api/v1/dev/users`)
      .then((r) => (r.ok ? (r.json() as Promise<DevUser[]>) : Promise.reject(new Error(String(r.status)))))
      .then((list) => {
        if (cancelled) return;
        setUsers(list);
        setSelected((s) => s || list[0]?.key || "");
      }, () => !cancelled && setError("No se pudo obtener la lista de usuarios de prueba. ¿La API corre con Auth:Mode=Dev?"));
    return () => { cancelled = true; };
  }, [config.apiBaseUrl]);

  if (!choose) return null;

  function submit(e: FormEvent) {
    e.preventDefault();
    const user = users?.find((u) => u.key === selected);
    if (!user || !choose) return;
    choose(user);
    router.push(next);
  }

  return (
    <form className="dev-sign-in card" onSubmit={submit} aria-labelledby="dev-sign-in-title">
      <h2 id="dev-sign-in-title"><FlaskConical size={18} aria-hidden="true" /> Inicio de sesión simulado</h2>
      <p className="muted small">Solo para desarrollo y pruebas: elige con qué usuario de prueba entrar.</p>
      {error && <p className="alert" role="alert">{error}</p>}
      <label htmlFor={DEV_SIGN_IN_ID}>Usuario de prueba</label>
      <select id={DEV_SIGN_IN_ID} value={selected} onChange={(e) => setSelected(e.target.value)} disabled={!users}>
        {!users && <option value="">Cargando…</option>}
        {users?.map((u) => <option key={u.key} value={u.key}>{u.name} — {u.description}</option>)}
      </select>
      <button className="primary" type="submit" disabled={!users || !selected}>Entrar</button>
    </form>
  );
}

/** Always-visible notice while the simulated sign-in is active. */
export function DevModeBanner({ userLabel }: { userLabel: string | null }) {
  return (
    <p className="dev-banner">
      <FlaskConical size={14} aria-hidden="true" /> Modo de desarrollo: inicio de sesión simulado{userLabel ? ` como ${userLabel}` : ""}. No usar en producción.
    </p>
  );
}
