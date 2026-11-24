"use client";

import { PackageSearch } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { Suspense } from "react";
import { ProductCard } from "../../../components/marketplace/ProductCard";
import { EmptyState } from "../../../components/ui/EmptyState";
import { FilterChips } from "../../../components/ui/FilterChips";
import { groupByServiceLine, isPercentPlan } from "../../../lib/managedServices";
import { SERVICE_LINE_LOGOS } from "../../../lib/config";
import { categoriesWithItems, emptyFilters, filterCatalog, type SortKey } from "../../../lib/marketplace";
import { useCatalog, useCategories } from "../../../lib/queries";
import { useSession } from "../../../lib/session";
import type { Category } from "../../../lib/types";
import { useDebouncedUrlParam, useUrlParam } from "../../../lib/useUrlState";
import { BILLING_FILTERS, filterGroupsByOption, groupVariants, MAX_COMPARE, TERM_FILTERS, toggleCompare, type BillingFilter, type ProductGroup, type TermFilter } from "../../../lib/variants";
import Loading from "../loading";
import styles from "./catalog.module.css";


export default function MarketplacePage() {
  // useSearchParams needs a Suspense boundary for static rendering.
  return <Suspense fallback={<Loading />}><Marketplace /></Suspense>;
}

function Marketplace() {
  const { organizationId } = useSession();
  // Search, sort, categories and comparison live in the URL: /portal/catalog?q=e5&cat=enterprise&sort=price-asc (Diagnóstico 4.3).
  const [search, setSearch] = useDebouncedUrlParam("q");
  // Without an explicit choice, a search orders by relevance and browsing by price (UX-09).
  const [sortParam, setSort] = useUrlParam("sort");
  const [compareParam, setCompareParam] = useUrlParam("compare");
  // CSPHUB-UI-13: NCE term and billing chips, in the URL too (?term=P1Y&billing=monthly).
  const [termParam, setTerm] = useUrlParam("term");
  const [billingParam, setBilling] = useUrlParam("billing");
  const term = (TERM_FILTERS as string[]).includes(termParam) ? termParam as TermFilter : "";
  const billing = (BILLING_FILTERS as string[]).includes(billingParam) ? billingParam as BillingFilter : "";
  const searching = search.trim() !== "";
  const sort = ((sortParam === "relevance" && !searching) || !sortParam ? (searching ? "relevance" : "price-asc") : sortParam) as SortKey;
  const compare = compareParam ? compareParam.split(",") : [];
  const categories = useCategories();
  const items = useCatalog();
  const t = useTranslations("catalog");
  const lines = useTranslations("managed.line");

  if (!organizationId) return <p className="alert" role="alert">{t("selectOrganization")}</p>;

  const cats = categories.data ?? [];
  const groupOf = new Map(cats.map((c) => [c.id, c.group]));
  const all = filterCatalog(items.data ?? [], { ...emptyFilters, search, sort });
  // MANAGED-01: managed-services plans have their own section, grouped by service line, never mixed with licenses.
  const optionFiltered = term !== "" || billing !== "";
  // Managed-services plans have no NCE term, so a term or billing filter leaves them out.
  const managed = optionFiltered ? [] : groupByServiceLine(all);
  const allGroups = groupVariants(all.filter((i) => !isPercentPlan(i)));
  const groups = filterGroupsByOption(allGroups, term, billing);
  const termChips = TERM_FILTERS.map((k) => ({ key: k, label: k ? t(`termChip.${k}`) : t("all"), count: filterGroupsByOption(allGroups, k, billing).length }));
  const billingChips = BILLING_FILTERS.map((k) => ({ key: k, label: k ? t(`billingChip.${k}`) : t("allBilling"), count: filterGroupsByOption(allGroups, term, k).length }));
  const plans = groups.filter((g) => groupOf.get(g.primary.categoryId) !== "AddOn");
  const addOns = groups.filter((g) => groupOf.get(g.primary.categoryId) === "AddOn");
  // Featured plans appear once: in their own row, not again among the plans (Diagnóstico 5.1-6).
  const showFeatured = !search;
  const featured = showFeatured ? plans.filter((g) => g.primary.isFeatured) : [];
  const regular = plans.filter((g) => !featured.includes(g));
  const toggle = (key: string) => setCompareParam(toggleCompare(compare, key).join(","));
  const compareProps = (g: ProductGroup) => ({ comparing: compare.includes(g.key), onCompare: () => toggle(g.key) });

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
        </div>
        <div className="actions">
          <label className="search">
            <span className="sr-only">{t("searchLabel")}</span>
            <input type="search" placeholder={t("searchPlaceholder")} value={search} onChange={(e) => setSearch(e.target.value)} />
          </label>
          <select aria-label={t("sort")} value={sort} onChange={(e) => setSort(e.target.value as SortKey)}>
            {searching && <option value="relevance">{t("sortRelevance")}</option>}
            <option value="price-asc">{t("sortPriceAsc")}</option>
            <option value="price-desc">{t("sortPriceDesc")}</option>
            <option value="name">{t("sortName")}</option>
          </select>
        </div>
      </div>
      {items.data && items.data.length > 0 && (
        <div className={styles.filters} data-testid="catalog-option-filters">
          <FilterChips label={t("termFilter")} chips={termChips} value={term} onChange={(k) => setTerm(k)} />
          <FilterChips label={t("billingFilter")} chips={billingChips} value={billing} onChange={(k) => setBilling(k)} />
        </div>
      )}
      <p className="sr-only" aria-live="polite">{items.data ? t("resultCount", { count: groups.length + managed.reduce((n, g) => n + g.plans.length, 0) }) : ""}</p>

      {items.error && <p className="alert" role="alert">{items.error}</p>}
      {items.loading && <div className="skeleton-grid">{[0, 1, 2].map((i) => <div key={i} className="skeleton skeleton-card" />)}</div>}
      {items.data && items.data.length === 0 && (
        <EmptyState icon={PackageSearch} title={t("emptyTitle")}>{t("emptyText")}</EmptyState>
      )}
      {items.data && items.data.length > 0 && groups.length === 0 && managed.length === 0 && (
        <EmptyState icon={PackageSearch} title={t("noResultsTitle")}>{search.trim() ? t("noResultsText", { search: search.trim() }) : t("noOptionResults")}</EmptyState>
      )}

      {featured.length > 0 && (
        <section aria-labelledby="popular">
          <h2 id="popular" className="section-title">{t("popular")}</h2>
          <div className="featured-grid">
            {featured.map((g) => <ProductCard key={g.key} group={g} cats={cats} variant="featured" {...compareProps(g)} />)}
          </div>
        </section>
      )}

      {regular.length > 0 && <Section title={t("plans")} subtitle={t("planCount", { count: regular.length })} groups={regular} cats={cats} group="Plan" param="cat" compareProps={compareProps} />}
      {addOns.length > 0 && (
        <Section title={t("addOns")} subtitle={t("addOnCount", { count: addOns.length })} groups={addOns} cats={cats} group="AddOn" param="addon" compareProps={compareProps} />
      )}

      {managed.length > 0 && (
        <section className="market-section managed-services" aria-labelledby="managed-services">
          <h2 id="managed-services" className="section-title">{t("managedTitle")}</h2>
          <p className="muted small">{t("managedLead")}</p>
          {managed.map(({ line, plans: linePlans }) => (
            <div key={line} className="service-line" role="group" aria-labelledby={`line-${line}`}>
              <h3 id={`line-${line}`} className="service-line-title">
                {/* Decorative: the heading already names the service line. */}
                {/* eslint-disable-next-line @next/next/no-img-element */}
                <img className="service-line-logo" src={SERVICE_LINE_LOGOS[line]} alt="" aria-hidden="true" />
                {lines(line)}
              </h3>
              <p className="muted small">{t(`managedLine.${line}`)}</p>
              <div className="plan-grid">
                {linePlans.map((item) => <ProductCard key={item.id} group={{ key: item.productKey, primary: item, variants: [item] }} cats={cats} variant="plan" />)}
              </div>
            </div>
          ))}
        </section>
      )}

      {compare.length > 0 && (
        <div className="compare-bar" role="region" aria-label={t("comparison")}>
          <span>{t("compareCount", { count: compare.length, max: MAX_COMPARE })}</span>
          <Link className="button primary" href={`/portal/catalog/compare?keys=${compare.join(",")}`}>{t("compare")}</Link>
          <button className="link" onClick={() => setCompareParam("")}>{t("clear")}</button>
        </div>
      )}
    </>
  );
}

function Section({ title, subtitle, groups, cats, group, param, compareProps }: {
  title: string; subtitle: string; groups: ProductGroup[]; cats: Category[]; group: Category["group"]; param: string;
  compareProps: (g: ProductGroup) => { comparing: boolean; onCompare: () => void };
}) {
  const [slug, setSlug] = useUrlParam(param);
  const tabs = categoriesWithItems(cats, groups.map((g) => g.primary), group);
  const selected = tabs.find((c) => c.slug === slug)?.id ?? null;
  const setSelected = (id: string | null) => setSlug(tabs.find((c) => c.id === id)?.slug ?? "");
  const visible = selected ? groups.filter((g) => g.primary.categoryId === selected) : groups;
  const t = useTranslations("catalog");

  return (
    <section className="market-section" aria-label={title}>
      <h2 className="section-title">{title}</h2>
      <p className="muted small">{subtitle}</p>
      {tabs.length > 1 && (
        <div className="chips" role="group" aria-label={t("filter", { title })}>
          <button className="chip" aria-pressed={selected === null} onClick={() => setSelected(null)}>{t("all")}</button>
          {tabs.map((c) => <button key={c.id} className="chip" aria-pressed={selected === c.id} onClick={() => setSelected(c.id)}>{c.name}</button>)}
        </div>
      )}
      <div className={group === "AddOn" ? "addon-grid" : "plan-grid"}>
        {visible.map((g) => <ProductCard key={g.key} group={g} cats={cats} variant={group === "AddOn" ? "addon" : "plan"} {...compareProps(g)} />)}
      </div>
    </section>
  );
}
