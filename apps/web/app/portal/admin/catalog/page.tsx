"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage, useFormat, useLabels } from "../../../../lib/i18n";
import { useMemo, useState } from "react";
import { BulkImport } from "../../../../components/BulkImport";
import { PriceListBuilder } from "../../../../components/PriceListBuilder";
import { effectiveMargin, managedServicesTemplate, withPublication } from "../../../../lib/catalogAdmin";
import { isPercentPlan, percentText } from "../../../../lib/managedServices";
import { toneFor } from "../../../../lib/marketplace";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { CatalogItemAdmin } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";
import { CategoryChips, CategorySetup, ManagedServicesSetup, CategoryForm } from "../../../../components/catalog-admin/Categories";
import { ItemEditor } from "../../../../components/catalog-admin/ItemEditor";
import { NewItemWizard } from "../../../../components/catalog-admin/NewItemWizard";
import { BelowCostPanel } from "../../../../components/catalog-admin/BelowCostPanel";
import { CatalogSyncPanel } from "../../../../components/catalog-admin/CatalogSyncPanel";

type Message = { ok: boolean; text: string } | null;
type StatusFilter = "all" | "published" | "draft" | "unavailable";

export default function CatalogAdminPage() {
  const { api, me } = useSession();
  const manager = isPartnerManager(me);
  const categories = useLoader(manager ? () => api.categories() : null, [api]);
  const items = useLoader(manager ? () => api.adminItems() : null, [api]);
  const [message, setMessage] = useState<Message>(null);
  const [categoryId, setCategoryId] = useState<string | null>(null);
  const [status, setStatus] = useState<StatusFilter>("all");
  const [search, setSearch] = useState("");
  const [editing, setEditing] = useState<CatalogItemAdmin | null>(null);

  const cats = useMemo(() => categories.data ?? [], [categories.data]);
  const catIndex = useMemo(() => new Map(cats.map((c, i) => [c.id, { cat: c, index: i }])), [cats]);
  const t = useTranslations("catalogAdmin");
  const common = useTranslations("common");
  const price = useTranslations("price");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();

  if (!manager) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  const all = items.data ?? [];
  const term = search.trim().toLowerCase();
  const visible = all.filter((i) =>
    (!categoryId || i.categoryId === categoryId) &&
    (status === "all" || (status === "unavailable" ? i.unavailableSince != null : (status === "published") === i.isPublished)) &&
    (!term || i.name.toLowerCase().includes(term) || i.sku.toLowerCase().includes(term)));
  const count = (pred: (i: CatalogItemAdmin) => boolean) => all.filter(pred).length;

  async function togglePublish(item: CatalogItemAdmin) {
    setMessage(null);
    try {
      await api.updateItem(item.id, withPublication(item, !item.isPublished));
      setMessage({ ok: true, text: item.isPublished ? t("unpublished", { name: item.name }) : t("publishedMessage", { name: item.name }) });
      items.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <>
      <div className="page-head">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
        </div>
        <label className="search">
          <span className="sr-only">{t("searchLabel")}</span>
          <input type="search" placeholder={t("searchPlaceholder")} value={search} onChange={(e) => setSearch(e.target.value)} />
        </label>
      </div>

      <ol className="howto">
        {(["upload", "edit", "publish"] as const).map((k) => (
          <li key={k}>{t.rich(`howto.${k}`, { strong: (chunks) => <strong>{chunks}</strong> })}</li>
        ))}
      </ol>

      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>

      <CatalogSyncPanel api={api} onSynced={items.reload} />
      <BelowCostPanel version={all.length} />
      {categories.data && cats.length === 0 && <CategorySetup onDone={categories.reload} />}
      {categories.data && !cats.some((c) => c.slug === managedServicesTemplate.category.slug) && (
        <ManagedServicesSetup categories={cats} onDone={(n) => { categories.reload(); items.reload(); setStatus("draft"); setMessage({ ok: true, text: t("managedCreated", { count: n }) }); }} />
      )}

      <CategoryChips categories={cats} items={all} selected={categoryId} onSelect={setCategoryId} />
      <div className="segmented" role="group" aria-label={t("status")}>
        {([["all", all.length], ["published", count((i) => i.isPublished)], ["draft", count((i) => !i.isPublished)],
          ["unavailable", count((i) => i.unavailableSince != null)]] as const).map(([k, n]) => (
          <button key={k} aria-pressed={status === k} onClick={() => setStatus(k)}>{t(`filter.${k}`, { count: n })}</button>
        ))}
      </div>

      {items.error && <p className="alert" role="alert">{items.error}</p>}
      {items.loading && <p className="muted" role="status">{t("loading")}</p>}
      {items.data && visible.length === 0 && <div className="empty card"><p className="muted">{all.length === 0 ? t("empty") : t("noMatches")}</p></div>}

      <div className="admin-grid">
        {visible.map((i) => {
          const c = catIndex.get(i.categoryId);
          const margin = effectiveMargin(i.costUsd, i.listPrice.unitPriceUsd);
          return (
            <article key={i.id} className={`admin-card ${toneFor(c?.cat.slug, c?.index)}`}>
              <div className="plan-tags">
                {c?.cat.group === "AddOn" && <span className="tag">{price("addOn")}</span>}
                <span className="tag tone">{c?.cat.name ?? t("noCategory")}</span>
                {i.badge && <span className="ribbon">{i.badge}</span>}
                {i.isFeatured && <span className="tag">{t("featured")}</span>}
              </div>
              <h3>{i.name}</h3>
              <p className="muted small">{labels.termAndCycle(i.termDuration, i.billingCycle)} · <code>{i.sku}</code></p>
              {isPercentPlan(i) ? (
                // MANAGED-01: a percentage of the customer's monthly statement for one service line, no unit price.
                <>
                <dl className="money">
                  <div><dt>{t("serviceLine")}</dt><dd>{lineNames(i.serviceLine ?? "Microsoft365")}</dd></div>
                  <div><dt>{t("customerPrice")}</dt><dd><strong>{t("percentValue", { percent: percentText(i.percentOfStatement!) })}</strong></dd></div>
                </dl>
                <p className="muted small">{t("percentOfStatement", { line: lineNames(i.percentBase ?? i.serviceLine ?? "Microsoft365") })}</p>
                </>
              ) : (
              <>
              <dl className="money">
                <div><dt>{t("cost")}</dt><dd>{format.usd(i.costUsd)}</dd></div>
                <div><dt>{i.fixedListPriceUsd !== null ? t("fixedPrice") : t("margin")}</dt><dd>{i.fixedListPriceUsd !== null ? format.usd(i.fixedListPriceUsd) : t("percent", { value: i.defaultMarginPercent })}</dd></div>
                <div><dt>{t("customerPrice")}</dt><dd><strong>{format.usd(i.listPrice.unitPriceUsd)}</strong></dd></div>
              </dl>
              {margin !== null && margin < 0 && <p className="alert small">{t("belowCost", { margin })}</p>}
              </>
              )}
              {i.unavailableSince && (
                // CATALOG-SYNC-01: Partner Center no longer offers it; kept (not deleted) and hidden from customers.
                <p className="alert small" title={i.unavailableReason ?? undefined}>
                  <strong>{t("unavailableBadge")}</strong> · {format.date(i.unavailableSince)}<br />{t("unavailableHelp")}
                </p>
              )}
              <p className="small">
                <span className={`badge ${i.isPublished ? "ok" : ""}`}>{i.isPublished ? t("published") : t("draft")}</span>{" "}
                <span className="muted">{i.publishToAllCustomers ? t("allCustomers") : t("customerCount", { count: i.audience.length })}</span>
              </p>
              <div className="actions">
                <button className="primary" onClick={() => setEditing(i)}>{t("edit")}</button>
                <button onClick={() => togglePublish(i)}>{i.isPublished ? t("unpublish") : t("publish")}</button>
              </div>
            </article>
          );
        })}
      </div>

      <details className="card add-panel" open={items.data?.length === 0}>
        <summary><strong>{t("buildFromPriceList")}</strong> <span className="muted">{t("recommended")}</span></summary>
        <PriceListBuilder categories={cats} onCategoriesChanged={categories.reload} onChanged={(text) => { setMessage({ ok: true, text }); items.reload(); }} />
      </details>
      <details className="card add-panel">
        <summary><strong>{t("bulkImport")}</strong></summary>
        <BulkImport categories={cats} items={all} onCreated={(n) => { setMessage({ ok: true, text: t("draftsCreated", { count: n }) }); setStatus("draft"); items.reload(); }} />
      </details>
      <details className="card add-panel">
        <summary><strong>{t("addFromPartnerCenter")}</strong></summary>
        <NewItemWizard categories={cats} onCreated={(created) => { setMessage({ ok: true, text: t("created", { name: created.name }) }); items.reload(); setEditing(created); }} />
      </details>
      <details className="card add-panel">
        <summary><strong>{t("categories")}</strong> <span className="muted">({cats.length})</span></summary>
        <CategoryForm categories={cats} onCreated={categories.reload} />
      </details>

      {editing && (
        <ItemEditor
          item={editing}
          categories={cats}
          onClose={() => setEditing(null)}
          onSaved={(saved) => { setEditing(null); setMessage({ ok: true, text: t("saved", { name: saved.name }) }); items.reload(); }}
        />
      )}
    </>
  );
}
