"use client";

import { Activity, KeyRound, LifeBuoy, ShieldCheck } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import type { ReactNode } from "react";
import type { createApi } from "../../lib/api";
import { useFormat } from "../../lib/i18n";
import { MARKETPLACE_PATH } from "../../lib/navigation";
import type { ServiceHealth } from "../../lib/types";
import { useLoader } from "../../lib/useLoader";

type Api = Pick<ReturnType<typeof createApi>, "customerHome">;

const healthBadge: Record<ServiceHealth, string> = { Operational: "ok", Degraded: "warn", Outage: "bad", Unknown: "" };

/**
 * HOME-01: what the customer has with the partner (managed-services plan per technology, licenses, active support cases)
 * and how Microsoft's services are doing (public status feeds, cached by the API). `children` are extra tiles of the
 * same block, such as the GDAP card (GDAP-01); they show even when the home summary fails to load.
 */
export function HomeServicePanel({ api, organizationId, children }: { api: Api; organizationId: string; children?: ReactNode }) {
  const home = useLoader(() => api.customerHome(organizationId), [api, organizationId]);
  const t = useTranslations("home");
  const lines = useTranslations("managed.line");
  const format = useFormat();
  const data = home.data;

  return (
    <section className="dash-section" aria-labelledby="home-service">
      <h2 id="home-service" className="section-title">{t("title")}</h2>
      {home.error && <p className="alert" role="alert">{home.error}</p>}
      {!data && !home.error && <div className="skeleton skeleton-row" aria-hidden="true" />}
      {!data && home.error && children && <div className="dash-recs">{children}</div>}
      {data && (
        <div className="dash-recs">
          <article className="card" aria-labelledby="home-plan">
            <h3 id="home-plan"><ShieldCheck size={18} aria-hidden="true" /> {t("planTitle")}</h3>
            <ul className="plain">
              {data.plans.map((p) => (
                <li key={p.serviceLine}>
                  <strong>{lines(p.serviceLine ?? "Microsoft365")}:</strong>{" "}
                  {p.planName ? t("plan", { plan: p.planName }) : <span className="muted">{t("noPlan")}</span>}
                </li>
              ))}
            </ul>
            {data.plans.some((p) => !p.planName) && <Link href={MARKETPLACE_PATH}>{t("seePlans")}</Link>}
          </article>

          <article className="card" aria-labelledby="home-licenses">
            <h3 id="home-licenses"><KeyRound size={18} aria-hidden="true" /> {t("licensesTitle")}</h3>
            <p className="mt-0"><strong>{t("licenses", { count: data.licenses.totalLicenses })}</strong>{" "}
              <span className="muted small">{t("subscriptions", { count: data.licenses.activeSubscriptions })}</span></p>
            {data.licenses.top.length > 0 && (
              <ul className="plain small">
                {data.licenses.top.map((l) => <li key={l.name}>{l.name} · {l.quantity}</li>)}
              </ul>
            )}
            {data.licenses.hasAzure && <p className="muted small">{t("azure")}</p>}
            <Link href="/portal/subscriptions">{t("seeSubscriptions")}</Link>
          </article>

          <article className="card" aria-labelledby="home-cases">
            <h3 id="home-cases"><LifeBuoy size={18} aria-hidden="true" /> {t("casesTitle")}</h3>
            {data.cases.open === 0 ? <p className="muted mt-0">{t("noCases")}</p> : (
              <>
                <p className="mt-0"><strong>{t("openCases", { count: data.cases.open })}</strong></p>
                <ul className="plain small">
                  {data.cases.recent.map((c) => (
                    <li key={c.id}>
                      <strong>{c.number}</strong> · {c.subject}{" "}
                      <span className={`badge ${c.severity === "Critical" || c.severity === "High" ? "warn" : ""}`}>{t(`severity.${c.severity}`)}</span>
                    </li>
                  ))}
                </ul>
              </>
            )}
          </article>

          <article className="card" aria-labelledby="home-status">
            <h3 id="home-status"><Activity size={18} aria-hidden="true" /> {t("statusTitle")}</h3>
            <ul className="plain">
              {data.serviceStatus.services.map((s) => (
                <li key={s.key}>
                  <a href={s.link} target="_blank" rel="noreferrer noopener">{s.name}</a>{" "}
                  <span className={`badge ${healthBadge[s.health]}`}>{t(`health.${s.health}`)}</span>
                  {s.stale && <span className="muted small"> · {t("stale")}</span>}
                </li>
              ))}
            </ul>
            {data.serviceStatus.events.length > 0 && (
              <ul className="plain small">
                {data.serviceStatus.events.slice(0, 3).map((e, i) => (
                  <li key={`${e.source}-${i}`}>
                    <a href={e.link} target="_blank" rel="noreferrer noopener">{e.source}: {e.title}</a>
                    {e.publishedAt && <span className="muted"> · {format.date(e.publishedAt)}</span>}
                  </li>
                ))}
              </ul>
            )}
            <p className="muted small">
              {data.serviceStatus.checkedAt ? t("checkedAt", { date: format.date(data.serviceStatus.checkedAt) }) : t("notChecked")}
            </p>
          </article>
          {children}
        </div>
      )}
    </section>
  );
}
