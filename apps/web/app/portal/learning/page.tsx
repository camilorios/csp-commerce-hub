"use client";

import { ExternalLink, GraduationCap } from "lucide-react";
import { useTranslations } from "next-intl";
import { useState } from "react";
import { usePortalConfig } from "../../../components/Providers";
import { PageHeader } from "../../../components/ui/PageHeader";
import type { LearnFilters } from "../../../lib/api";
import { useFormat } from "../../../lib/i18n";
import { useSession } from "../../../lib/session";
import type { LearnItem } from "../../../lib/types";
import { useLoader } from "../../../lib/useLoader";
import styles from "./learning.module.css";

const TECHNOLOGIES = ["m365", "azure"] as const;
const TYPES = ["learningPath", "module", "certification", "exam"] as const;
const LEVELS = ["beginner", "intermediate", "advanced"] as const;

type Type = (typeof TYPES)[number];
type Level = (typeof LEVELS)[number];

/** LEARN-01: Microsoft Learn training for Microsoft 365 and Azure (portal-soporte «Tigo Learning»). */
export default function LearningPage() {
  const { api } = useSession();
  const config = usePortalConfig();
  const brand = config.brand.name;
  const t = useTranslations("learning");
  const format = useFormat();
  const [draft, setDraft] = useState<LearnFilters>({});
  const [filters, setFilters] = useState<LearnFilters>({});
  const [page, setPage] = useState(1);
  const catalog = useLoader(() => api.learningCatalog(filters, page), [api, filters, page]);
  const data = catalog.data;
  const roleLabel = (role: string) =>
    t.has(`roles.${role}` as "roles.administrator") ? t(`roles.${role}` as "roles.administrator") : role.charAt(0).toUpperCase() + role.slice(1).replace(/-/g, " ");

  function apply(next: LearnFilters) {
    setPage(1);
    setFilters(next);
  }

  const totalPages = data ? Math.max(1, Math.ceil(data.totalCount / data.pageSize)) : 1;

  return (
    <>
      <PageHeader title={<><GraduationCap size={24} aria-hidden="true" /> {t("title", { brand })}</>}
        context={<>
          <p>{t("lead")}</p>
          {data?.updatedAt && <p className="small">{t("updatedAt", { date: format.date(data.updatedAt) })}</p>}
        </>} />

      <form className="toolbar" role="search" aria-label={t("filters")} onSubmit={(e) => { e.preventDefault(); apply(draft); }}>
        <label>
          {t("technology")}
          <select value={draft.technology ?? ""} onChange={(e) => { const next = { ...draft, technology: e.target.value as LearnFilters["technology"] }; setDraft(next); apply(next); }}>
            <option value="">{t("allTechnologies")}</option>
            {TECHNOLOGIES.map((v) => <option key={v} value={v}>{t(`tech.${v}`)}</option>)}
          </select>
        </label>
        <label>
          {t("type")}
          <select value={draft.type ?? ""} onChange={(e) => setDraft({ ...draft, type: e.target.value as LearnFilters["type"] })}>
            <option value="">{t("allTypes")}</option>
            {TYPES.map((v) => <option key={v} value={v}>{t(`typesPlural.${v}`)}</option>)}
          </select>
        </label>
        <label>
          {t("level")}
          <select value={draft.level ?? ""} onChange={(e) => setDraft({ ...draft, level: e.target.value as LearnFilters["level"] })}>
            <option value="">{t("allLevels")}</option>
            {LEVELS.map((v) => <option key={v} value={v}>{t(`levels.${v}`)}</option>)}
          </select>
        </label>
        <label>
          {t("role")}
          <select value={draft.role ?? ""} onChange={(e) => setDraft({ ...draft, role: e.target.value })}>
            <option value="">{t("allRoles")}</option>
            {(data?.roles ?? []).map((r) => <option key={r} value={r}>{roleLabel(r)}</option>)}
          </select>
        </label>
        <label>
          {t("search")}
          <input type="search" value={draft.q ?? ""} maxLength={80} placeholder={t("searchPlaceholder")} onChange={(e) => setDraft({ ...draft, q: e.target.value })} />
        </label>
        <label>
          {t("sort")}
          <select value={draft.sort ?? ""} onChange={(e) => setDraft({ ...draft, sort: e.target.value as LearnFilters["sort"] })}>
            <option value="">{t("popular")}</option>
            <option value="recent">{t("recent")}</option>
          </select>
        </label>
        <button type="submit" className="primary">{t("apply")}</button>
        <button type="button" onClick={() => { setDraft({}); apply({}); }}>{t("clear")}</button>
      </form>

      {catalog.error && <p className="alert" role="alert">{catalog.error}</p>}
      {catalog.loading && !data && <div role="status" aria-label={t("loading")}><div className="skeleton skeleton-row" /></div>}
      {data && !data.enabled && <p className="notice">{t("disabled")}</p>}
      {data && data.enabled && !data.ready && <p className="notice" role="status">{t("loading")}</p>}

      {data?.ready && (
        <>
          {data.recommended.length > 0 && (
            <section className="dash-section" aria-labelledby="learn-recommended">
              <h2 id="learn-recommended" className="section-title">{t("recommended", { brand })}</h2>
              <div className="dash-recs">{data.recommended.map((i) => <LearnCard key={i.uid} item={i} roleLabel={roleLabel} />)}</div>
            </section>
          )}
          <section className="dash-section" aria-labelledby="learn-results">
            <h2 id="learn-results" className="section-title">{t("results", { n: data.totalCount })}</h2>
            {data.items.length === 0 ? <p className="muted">{t("empty")}</p> : (
              // CSPHUB-UI-14: results as an ordered list (popularity or recency, as chosen), one compact row each.
              <ol className={styles.list} start={(data.page - 1) * data.pageSize + 1}>
                {data.items.map((i) => <li key={i.uid}><LearnCard item={i} roleLabel={roleLabel} compact /></li>)}
              </ol>
            )}
            {totalPages > 1 && (
              <div className="actions mt-3">
                <button disabled={page <= 1} onClick={() => setPage(page - 1)}>{t("previous")}</button>
                <span className="muted">{t("page", { page: data.page, total: totalPages })}</span>
                <button disabled={page >= totalPages} onClick={() => setPage(page + 1)}>{t("next")}</button>
              </div>
            )}
          </section>
          <p className="muted small">{t("attribution")}</p>
        </>
      )}
    </>
  );
}

function LearnCard({ item, roleLabel, compact = false }: { item: LearnItem; roleLabel: (role: string) => string; compact?: boolean }) {
  const t = useTranslations("learning");
  const tech = [item.microsoft365 && t("tech.m365"), item.azure && t("tech.azure")].filter(Boolean).join(" · ");
  return (
    <article className={compact ? styles.row : "card"}>
      <p className="eyebrow">{t(`types.${item.type as Type}`)}{tech && ` · ${tech}`}</p>
      <h3>{item.title}</h3>
      {item.summary && <p className="muted">{item.summary}</p>}
      <p className="small">
        {item.levels.filter((l): l is Level => (LEVELS as readonly string[]).includes(l)).map((l) => <span key={l} className="badge">{t(`levels.${l}`)}</span>)}
        {item.durationMinutes != null && <span className="muted"> {t("minutes", { n: item.durationMinutes })}</span>}
      </p>
      {item.roles.length > 0 && <p className="muted small">{item.roles.slice(0, 3).map(roleLabel).join(", ")}</p>}
      <a href={item.url} target="_blank" rel="noopener noreferrer" aria-label={t("openLabel", { title: item.title })}>
        {t("open")} <ExternalLink size={14} aria-hidden="true" />
      </a>
    </article>
  );
}
