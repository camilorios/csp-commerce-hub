"use client";

import { FlaskConical } from "lucide-react";
import { useTranslations } from "next-intl";
import { useRouter } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { DEV_SIGN_IN_ID, useDevSignIn, type DevUser } from "../lib/auth";
import { usePortalConfig } from "./Providers";

/** User chooser of the simulated sign-in (PORTAL_AUTH_MODE=dev|test). The list comes from the API's dev mode. */
export function DevSignIn({ next = "/portal" }: { next?: string }) {
  const config = usePortalConfig();
  const choose = useDevSignIn();
  const t = useTranslations("auth.dev");
  const common = useTranslations("common");
  const router = useRouter();
  const [users, setUsers] = useState<DevUser[] | null>(null);
  const [error, setError] = useState(false);
  const [selected, setSelected] = useState("");

  useEffect(() => {
    let cancelled = false;
    fetch(`${config.apiBaseUrl}/api/v1/dev/users`)
      .then((r) => (r.ok ? (r.json() as Promise<DevUser[]>) : Promise.reject(new Error(String(r.status)))))
      .then((list) => {
        if (cancelled) return;
        setUsers(list);
        setSelected((s) => s || list[0]?.key || "");
      }, () => !cancelled && setError(true));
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
      <h2 id="dev-sign-in-title"><FlaskConical size={18} aria-hidden="true" /> {t("title")}</h2>
      <p className="muted small">{t("hint")}</p>
      {error && <p className="alert" role="alert">{t("usersFailed")}</p>}
      <label htmlFor={DEV_SIGN_IN_ID}>{t("user")}</label>
      <select id={DEV_SIGN_IN_ID} value={selected} onChange={(e) => setSelected(e.target.value)} disabled={!users}>
        {!users && <option value="">{common("loading")}</option>}
        {users?.map((u) => <option key={u.key} value={u.key}>{u.name} — {u.description}</option>)}
      </select>
      <button className="primary" type="submit" disabled={!users || !selected}>{t("enter")}</button>
    </form>
  );
}

/** Always-visible notice while the simulated sign-in is active. */
export function DevModeBanner({ userLabel }: { userLabel: string | null }) {
  const t = useTranslations("auth.dev");
  return (
    <p className="dev-banner">
      <FlaskConical size={14} aria-hidden="true" /> {t("banner", { user: userLabel ?? "none" })}
    </p>
  );
}
