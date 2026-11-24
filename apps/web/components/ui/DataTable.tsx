"use client";

import { ArrowDown, ArrowUp, ArrowUpDown, Download, Inbox, RotateCw } from "lucide-react";
import Link from "next/link";
import { useTranslations } from "next-intl";
import { useId, useMemo, useState, type ReactNode } from "react";
import styles from "./DataTable.module.css";

export interface Column<T> {
  key: string;
  header: string;
  cell: (row: T) => ReactNode;
  /** Numbers are right aligned with tabular figures. */
  numeric?: boolean;
  align?: "left" | "right" | "center";
  /** Makes the column sortable. */
  sortValue?: (row: T) => string | number | null | undefined;
  /** Value written to the CSV export (defaults to sortValue); columns with neither are left out of the export. */
  csv?: (row: T) => string | number | null | undefined;
  /** Header only for screen readers (actions column). */
  hideHeader?: boolean;
}

/** An error says what happened and what to do next, never a generic "not found". */
export interface TableError {
  cause: string;
  action?: { label: string; onClick?: () => void; href?: string };
}

export interface EmptyInfo {
  title: string;
  text?: ReactNode;
  action?: ReactNode;
}

type SortState = { key: string; dir: "ascending" | "descending" } | null;

const compare = (a: unknown, b: unknown) => {
  if (a == null && b == null) return 0;
  if (a == null) return 1;
  if (b == null) return -1;
  if (typeof a === "number" && typeof b === "number") return a - b;
  return String(a).localeCompare(String(b), undefined, { numeric: true, sensitivity: "base" });
};

/** CSV of the given rows (RFC 4180 quoting), with the columns that have a csv or sort value. */
export function toCsv<T>(columns: Column<T>[], rows: T[]): string {
  const exported = columns.filter((c) => c.csv || c.sortValue);
  const quote = (v: unknown) => {
    const s = v == null ? "" : String(v);
    return /[",\n\r;]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
  };
  const lines = [exported.map((c) => quote(c.header)).join(",")];
  for (const row of rows) lines.push(exported.map((c) => quote((c.csv ?? c.sortValue)!(row))).join(","));
  return lines.join("\r\n");
}

/**
 * CSPHUB-UI-03: the console's data table. Declarative columns (numeric → right aligned, tabular), sticky header, sort
 * per column (aria-sort), a toolbar slot (search and FilterChips), loading skeleton, empty and error states, paging and
 * CSV export of the filtered set (every page). Rows are 44 px.
 */
export function DataTable<T>({
  columns, rows, rowKey, caption, captionHidden = true, toolbar, search, loading = false, error, empty, pageSize = 25,
  exportName, initialSort, onRowClick, rowClassName,
}: {
  columns: Column<T>[];
  rows: T[] | null | undefined;
  rowKey: (row: T) => string;
  caption: string;
  captionHidden?: boolean;
  toolbar?: ReactNode;
  /** Built-in search box: the text of a row to match. */
  search?: { text: (row: T) => string; label: string; placeholder?: string };
  loading?: boolean;
  error?: TableError | null;
  empty?: EmptyInfo;
  pageSize?: number;
  /** File name (without .csv) of the export; no export button without it. */
  exportName?: string;
  initialSort?: SortState;
  /** Mouse convenience: the row also has a keyboard-reachable control in one of its cells. */
  onRowClick?: (row: T) => void;
  rowClassName?: (row: T) => string | undefined;
}) {
  const t = useTranslations("ui.table");
  const [sort, setSort] = useState<SortState>(initialSort ?? null);
  const [term, setTerm] = useState("");
  const [page, setPage] = useState(0);
  const searchId = useId();

  const filtered = useMemo(() => {
    const all = rows ?? [];
    const q = term.trim().toLowerCase();
    const matched = search && q ? all.filter((r) => search.text(r).toLowerCase().includes(q)) : all;
    const column = sort && columns.find((c) => c.key === sort.key);
    if (!column?.sortValue) return matched;
    const sorted = [...matched].sort((a, b) => compare(column.sortValue!(a), column.sortValue!(b)));
    return sort!.dir === "descending" ? sorted.reverse() : sorted;
  }, [rows, term, search, sort, columns]);

  const pages = Math.max(1, Math.ceil(filtered.length / pageSize));
  const current = Math.min(page, pages - 1);
  const visible = filtered.slice(current * pageSize, current * pageSize + pageSize);

  function toggleSort(key: string) {
    setSort((s) => (s?.key === key ? { key, dir: s.dir === "ascending" ? "descending" : "ascending" } : { key, dir: "ascending" }));
    setPage(0);
  }

  function exportCsv() {
    const blob = new Blob([`\ufeff${toCsv(columns, filtered)}`], { type: "text/csv;charset=utf-8" });
    const url = URL.createObjectURL(blob);
    const a = Object.assign(document.createElement("a"), { href: url, download: `${exportName}.csv` });
    a.click();
    URL.revokeObjectURL(url);
  }

  const alignOf = (c: Column<T>) => c.align ?? (c.numeric ? "right" : "left");
  const showToolbar = toolbar || search || exportName;

  return (
    <div className={styles.wrap}>
      {showToolbar && (
        <div className={styles.toolbar}>
          {search && (
            <div className={styles.search}>
              <label htmlFor={searchId} className="sr-only">{search.label}</label>
              <input id={searchId} type="search" value={term} placeholder={search.placeholder ?? search.label}
                onChange={(e) => { setTerm(e.target.value); setPage(0); }} />
            </div>
          )}
          {toolbar}
          {exportName && (
            <button type="button" className={styles.export} onClick={exportCsv} disabled={loading || !!error || filtered.length === 0}>
              <Download size={16} aria-hidden="true" /> {t("exportCsv")}
            </button>
          )}
        </div>
      )}
      {error ? (
        <div className={styles.error} role="alert">
          <strong>{t("errorTitle")}</strong>
          <p>{error.cause}</p>
          {error.action && (error.action.href
            ? <Link className="button" href={error.action.href}>{error.action.label}</Link>
            : <button type="button" onClick={error.action.onClick}><RotateCw size={16} aria-hidden="true" /> {error.action.label}</button>)}
        </div>
      ) : (
        <div className={styles.scroller} tabIndex={0} role="region" aria-label={caption}>
          <table className={styles.table} aria-busy={loading || undefined}>
            <caption className={captionHidden ? "sr-only" : styles.caption}>{caption}</caption>
            <thead>
              <tr>
                {columns.map((c) => {
                  const sorted = sort?.key === c.key ? sort.dir : undefined;
                  const Icon = sorted === "ascending" ? ArrowUp : sorted === "descending" ? ArrowDown : ArrowUpDown;
                  return (
                    <th key={c.key} scope="col" className={styles[alignOf(c)]} aria-sort={c.sortValue ? sorted ?? "none" : undefined}>
                      {c.hideHeader ? <span className="sr-only">{c.header}</span> : c.sortValue ? (
                        <button type="button" className={styles.sort} onClick={() => toggleSort(c.key)}>
                          {c.header} <Icon size={14} aria-hidden="true" />
                        </button>
                      ) : c.header}
                    </th>
                  );
                })}
              </tr>
            </thead>
            <tbody>
              {loading && !rows?.length ? Array.from({ length: 3 }, (_, i) => (
                <tr key={`skeleton-${i}`} className={styles.skeletonRow}>
                  {columns.map((c) => <td key={c.key}><span className={`skeleton ${styles.skeleton}`} /></td>)}
                </tr>
              )) : visible.map((row) => (
                <tr key={rowKey(row)} className={[onRowClick ? styles.clickable : "", rowClassName?.(row) ?? ""].join(" ").trim() || undefined}
                  onClick={onRowClick ? (e) => {
                    // Clicks on the row's own controls keep their behavior.
                    if ((e.target as HTMLElement).closest("a, button, input, select, textarea, label")) return;
                    onRowClick(row);
                  } : undefined}>
                  {columns.map((c) => <td key={c.key} className={`${styles[alignOf(c)]}${c.numeric ? ` ${styles.num}` : ""}`}>{c.cell(row)}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
          {loading && <p className="sr-only" role="status">{t("loading")}</p>}
          {!loading && filtered.length === 0 && (
            <div className={styles.empty}>
              <Inbox size={24} aria-hidden="true" />
              <strong>{term ? t("noMatches") : empty?.title ?? t("emptyTitle")}</strong>
              {!term && empty?.text && <div className={styles.emptyText}>{empty.text}</div>}
              {term ? <button type="button" className="link" onClick={() => setTerm("")}>{t("clearSearch")}</button> : empty?.action}
            </div>
          )}
        </div>
      )}
      {!error && filtered.length > pageSize && (
        <nav className={styles.pager} aria-label={t("pagination")}>
          <span>{t("range", { from: current * pageSize + 1, to: Math.min(filtered.length, (current + 1) * pageSize), total: filtered.length })}</span>
          <button type="button" disabled={current === 0} onClick={() => setPage(current - 1)}>{t("previous")}</button>
          <span aria-live="polite">{t("page", { page: current + 1, pages })}</span>
          <button type="button" disabled={current >= pages - 1} onClick={() => setPage(current + 1)}>{t("next")}</button>
        </nav>
      )}
    </div>
  );
}
