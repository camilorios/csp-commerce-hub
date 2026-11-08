"use client";

import { useTranslations } from "next-intl";
import { useErrorMessage } from "../../lib/i18n";
import { useState } from "react";
import { managedServiceItem, managedServicesTemplate, recommendedCategories, slugify } from "../../lib/catalogAdmin";
import { useSession } from "../../lib/session";
import type { Category, CategoryGroup } from "../../lib/types";

type Message = { ok: boolean; text: string } | null;

export function CategoryChips({ categories, items, selected, onSelect }: {
  categories: Category[]; items: { categoryId: string }[]; selected: string | null; onSelect: (id: string | null) => void;
}) {
  const t = useTranslations("categories");
  const groups: [CategoryGroup, string][] = [["Plan", t("plans")], ["AddOn", t("addOns")]];
  return (
    <div className="chip-rows">
      <div className="chips" role="group" aria-label={t("label")}>
        <button className="chip" aria-pressed={selected === null} onClick={() => onSelect(null)}>{t("all", { count: items.length })}</button>
      </div>
      {groups.map(([group, label]) => {
        const list = categories.filter((c) => c.group === group);
        if (list.length === 0) return null;
        return (
          <div key={group} className="chips" role="group" aria-label={label}>
            <span className="chips-label">{label}</span>
            {list.map((c) => (
              <button key={c.id} className="chip" aria-pressed={selected === c.id} onClick={() => onSelect(c.id)}>
                {c.name} ({items.filter((i) => i.categoryId === c.id).length})
              </button>
            ))}
          </div>
        );
      })}
    </div>
  );
}

export function CategorySetup({ onDone }: { onDone: () => void }) {
  const { api } = useSession();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const t = useTranslations("categories");
  const errorMessage = useErrorMessage();

  async function create() {
    setBusy(true);
    setError(null);
    try {
      for (const [index, c] of recommendedCategories.entries()) await api.createCategory(c.name, c.slug, index, c.group);
      onDone();
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="card setup">
      <h2>{t("setupTitle")}</h2>
      <p className="muted">{t("setupText")}</p>
      <button className="primary" disabled={busy} onClick={create}>{busy ? t("creating") : t("createRecommended")}</button>
      {error && <p className="alert" role="alert">{error}</p>}
    </div>
  );
}

export function ManagedServicesSetup({ categories, onDone }: { categories: Category[]; onDone: (created: number) => void }) {
  const { api } = useSession();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const t = useTranslations("categories");
  const errorMessage = useErrorMessage();

  async function create() {
    setBusy(true);
    setError(null);
    try {
      const { category, plans } = managedServicesTemplate;
      const existing = categories.find((c) => c.slug === category.slug);
      const categoryId = existing?.id ?? (await api.createCategory(category.name, category.slug, categories.length, category.group)).id;
      for (const plan of plans) await api.createItem(managedServiceItem(plan, categoryId));
      onDone(plans.length);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="card setup">
      <h2>{t("managedTitle")}</h2>
      <p className="muted">{t("managedText")}</p>
      <button className="primary" disabled={busy} onClick={create}>{busy ? t("creating") : t("createManaged")}</button>
      {error && <p className="alert" role="alert">{error}</p>}
    </div>
  );
}

export function CategoryForm({ categories, onCreated }: { categories: Category[]; onCreated: () => void }) {
  const { api } = useSession();
  const [name, setName] = useState("");
  const [group, setGroup] = useState<CategoryGroup>("Plan");
  const [message, setMessage] = useState<Message>(null);
  const missing = recommendedCategories.filter((r) => !categories.some((c) => c.slug === r.slug));
  const t = useTranslations("categories");
  const price = useTranslations("price");
  const errorMessage = useErrorMessage();

  async function create(n: string, slug: string, g: CategoryGroup) {
    setMessage(null);
    try {
      await api.createCategory(n, slug, categories.length, g);
      setMessage({ ok: true, text: t("created", { name: n }) });
      setName("");
      onCreated();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <div className="stack">
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void create(name.trim(), slugify(name), group); }}>
        <label>{t("name")}<input value={name} onChange={(e) => setName(e.target.value)} placeholder={t("namePlaceholder")} /></label>
        <label>
          {t("type")}
          <select value={group} onChange={(e) => setGroup(e.target.value as CategoryGroup)}>
            <option value="Plan">{t("plan")}</option>
            <option value="AddOn">{price("addOn")}</option>
          </select>
        </label>
        <button type="submit" disabled={name.trim().length < 2}>{t("create")}</button>
      </form>
      {missing.length > 0 && (
        <p className="muted small">
          {t("suggested")}{" "}
          {missing.map((r) => <button key={r.slug} className="chip small" onClick={() => create(r.name, r.slug, r.group)}>+ {r.name}</button>)}
        </p>
      )}
      {message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}
    </div>
  );
}
