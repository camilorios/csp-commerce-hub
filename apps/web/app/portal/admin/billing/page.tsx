"use client";

import { useTranslations } from "next-intl";
import { useEffect, useState } from "react";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { isFinance } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { BillingImportRun, PartnerInvoice, ProfitabilityRow, ReconciliationSummary, Statement } from "../../../../lib/types";
import { useLoader, type Loaded } from "../../../../lib/useLoader";
import { Callout } from "../../../../components/ui/Callout";
import { DataTable, type Column } from "../../../../components/ui/DataTable";
import { FilterChips } from "../../../../components/ui/FilterChips";
import { KpiCard, KpiGrid } from "../../../../components/ui/KpiCard";
import { PageHeader } from "../../../../components/ui/PageHeader";
import { Badge, StatusBadge, type ReconciliationState } from "../../../../components/ui/StatusBadge";
import { Stepper } from "../../../../components/ui/Stepper";
import { CYCLE, cycleStates, reconciliationKpis, reconciliationRows, type ReconciliationRow } from "../../../../lib/reconciliation";
import { useTableError } from "../../../../lib/tableErrors";
import styles from "./billing.module.css";

type Message = { ok: boolean; text: string } | null;

// Labels are messages `billing.ingest.<status>` and `billing.statementStatus.<status>`.

export default function BillingPage() {
  const { api, me } = useSession();
  const allowed = isFinance(me);
  const invoices = useLoader(allowed ? () => api.billingInvoices() : null, [api]);
  const [number, setNumber] = useState("");
  const [selected, setSelected] = useState<PartnerInvoice | null>(null);
  const [file, setFile] = useState<File | null>(null);
  const [fileInvoice, setFileInvoice] = useState("");
  const [uploading, setUploading] = useState(false);
  const [message, setMessage] = useState<Message>(null);
  const t = useTranslations("billing");
  const c = useTranslations("billing.cycle");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const tableError = useTableError();
  const running = invoices.data?.some((i) => i.ingestStatus === "Ingesting") ?? false;
  const { reload } = invoices;
  // CSPHUB-UI-09: the selected invoice's reconciliation and profitability feed the cycle stepper, the KPIs and the table.
  const summary = useLoader(selected ? () => api.reconciliation(selected.id) : null, [api, selected?.id]);
  const rows = useLoader(selected ? () => api.profitability(selected.id) : null, [api, selected?.id]);

  // While an ingestion runs the table follows it by itself (stage, lines, final error) instead of asking for a refresh.
  useEffect(() => {
    if (!running) return;
    const timer = setInterval(reload, 5000);
    return () => clearInterval(timer);
  }, [running, reload]);

  if (!allowed) return <p className="alert" role="alert">{t("financeOnly")}</p>;

  async function act(fn: () => Promise<unknown>, ok: string) {
    setMessage(null);
    try {
      await fn();
      setMessage({ ok: true, text: ok });
      invoices.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  const states = cycleStates(selected, summary.data, rows.data);
  const invoiceColumns: Column<PartnerInvoice>[] = [
    {
      key: "invoice", header: t("colInvoice"), sortValue: (i) => i.invoiceNumber,
      cell: (i) => (
        <>
          <strong>{i.invoiceNumber}</strong>
          <div className="muted small">{i.source === "Upload" ? t("source.Upload", { file: i.sourceFileName ?? "" }) : t("source.Graph")}</div>
          {i.error && <div className="alert">{i.error}</div>}
        </>
      ),
    },
    {
      key: "status", header: t("colStatus"), sortValue: (i) => i.ingestStatus,
      cell: (i) => (
        <>
          <Badge tone={i.ingestStatus === "Ingested" ? "ok" : i.ingestStatus === "Failed" ? "err" : i.ingestStatus === "Ingesting" ? "info" : "neutral"}>{t(`ingest.${i.ingestStatus}`)}</Badge>
          {i.ingestStatus === "Ingesting" && i.ingestStage && (
            <div className="muted small" role="status">{t(`stage.${i.ingestStage}`, { n: i.ingestProcessedLines ?? 0 })}</div>
          )}
        </>
      ),
    },
    { key: "lines", header: t("colLines"), numeric: true, cell: (i) => i.lineCount, sortValue: (i) => i.lineCount },
    { key: "total", header: t("colTotal"), numeric: true, cell: (i) => format.usd(i.totalCharges), sortValue: (i) => i.totalCharges },
    { key: "ingested", header: t("colIngested"), cell: (i) => format.date(i.ingestedAt), sortValue: (i) => i.ingestedAt ?? "" },
    {
      key: "actions", header: t("colActions"), hideHeader: true,
      cell: (i) => (
        <div className="actions">
          <button disabled={i.ingestStatus === "Ingesting"} onClick={() => act(() => api.ingestInvoice(i.id), t("ingestStarted"))}>{i.ingestStatus === "Failed" ? t("ingest.retry") : t("ingest.action")}</button>
          <button disabled={i.ingestStatus !== "Ingested"} aria-pressed={selected?.id === i.id} onClick={() => setSelected(i)}>{t("open")}</button>
        </div>
      ),
    },
  ];

  return (
    <>
      <PageHeader title={t("title")} context={<p>{t.rich("lead", { strong: (chunks) => <strong>{chunks}</strong> })}</p>} />
      <Stepper label={c("label")} steps={CYCLE.map((key) => ({ key, label: c(`step.${key}`), state: states[key] }))} />
      <section aria-labelledby="step-import-title" className={styles.step}>
        <h2 id="step-import-title" className={styles.stepTitle}>{c("importTitle")}</h2>
        <section className="card" aria-labelledby="upload-title">
          <h3 id="upload-title" className="mt-0">{t("upload.title")}</h3>
          <ol className="muted small">
            <li>{t.rich("upload.step1", { strong: (chunks) => <strong>{chunks}</strong> })}</li>
            <li>{t("upload.step2")}</li>
          </ol>
          <form
            className="actions"
            onSubmit={(e) => {
              e.preventDefault();
              if (!file) return;
              setUploading(true);
              void act(() => api.uploadReconciliation(file, fileInvoice), t("upload.started")).finally(() => {
                setUploading(false);
                setFile(null);
                setFileInvoice("");
                (e.target as HTMLFormElement).reset();
              });
            }}
          >
            <label>
              {t("upload.file")}
              <input type="file" name="file" accept=".csv,.zip,.gz,.json,.jsonl" disabled={uploading} onChange={(e) => setFile(e.target.files?.[0] ?? null)} />
            </label>
            <label>
              {t("upload.invoiceOptional")}
              <input value={fileInvoice} onChange={(e) => setFileInvoice(e.target.value)} placeholder="G016907411" disabled={uploading} />
            </label>
            <button type="submit" className="primary" disabled={!file || uploading}>{uploading ? t("upload.uploading") : t("upload.action")}</button>
          </form>
          {!file && !uploading && <p className="muted small">{c("uploadDisabledReason")}</p>}
          <p className="muted small">{t("upload.hint")}</p>
        </section>
        <AutoImportPanel onImported={invoices.reload} />
        <h3 className="mt-6">{t("graph.title")}</h3>
        <p className="muted small">{t("graph.lead")}</p>
        <form className="actions" onSubmit={(e) => { e.preventDefault(); void act(() => api.registerInvoice(number), t("registered")); setNumber(""); }}>
          <label>
            {t("invoiceNumber")}
            <input value={number} onChange={(e) => setNumber(e.target.value)} placeholder="G016907411" />
          </label>
          <button type="submit" disabled={number.trim().length < 4}>{t("register")}</button>
          <button type="button" onClick={invoices.reload}>{t("refresh")}</button>
        </form>
        {number.trim().length < 4 && <p className="muted small">{c("registerDisabledReason")}</p>}
        <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
        <div className="mt-4">
          <DataTable caption={c("invoicesCaption")} columns={invoiceColumns} rows={invoices.data} rowKey={(i) => i.id} loading={invoices.loading}
            error={tableError(invoices.error, invoices.reload)} empty={{ title: c("invoicesEmpty"), text: c("invoicesEmptyText") }} />
        </div>
      </section>
      {selected && <InvoicePanel key={selected.id} invoice={selected} summary={summary} rows={rows} />}
    </>
  );
}

const runBadge: Record<BillingImportRun["status"], string> = {
  Running: "warn",
  Succeeded: "ok",
  NoNewInvoices: "",
  CompletedWithErrors: "warn",
  Failed: "bad",
};

/** Monthly import from Partner Center (Graph billed reconciliation v2): schedule, run log and manual relaunch. */
function AutoImportPanel({ onImported }: { onImported: () => void }) {
  const { api } = useSession();
  const status = useLoader(() => api.billingImportRuns(), [api]);
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const t = useTranslations("billing.auto");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const s = status.data;

  async function start() {
    setMessage(null);
    setBusy(true);
    try {
      await api.startBillingImport();
      setMessage({ ok: true, text: t("started") });
      status.reload();
      onImported();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section className="card mt-6" aria-labelledby="auto-import-title">
      <h3 id="auto-import-title" className="mt-0">{t("title")}</h3>
      {status.error && <p className="alert" role="alert">{status.error}</p>}
      {s && (
        <>
          <p>
            <span className={`badge ${s.enabled && s.graphEnabled ? "ok" : "warn"}`}>{s.enabled && s.graphEnabled ? t("on") : t("off")}</span>{" "}
            {s.enabled && s.graphEnabled
              ? t("schedule", { day: s.dayOfMonth, hour: s.hourUtc, publish: s.publishStatements ? "yes" : "no" })
              : !s.graphEnabled ? t("needsGraph") : t("disabled")}
          </p>
          {s.nextAttemptAt && <p className="muted small">{t("next", { date: format.date(s.nextAttemptAt) })}</p>}
        </>
      )}
      <div className="actions">
        <button onClick={start} disabled={busy || !s?.graphEnabled}>{busy ? t("starting") : t("runNow")}</button>
        <button onClick={() => { status.reload(); onImported(); }}>{t("refresh")}</button>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {s && s.runs.length > 0 && (
        <div className="table-wrap mt-3">
          <table>
            <caption className="sr-only">{t("runsCaption")}</caption>
            <thead>
              <tr><th scope="col">{t("colStarted")}</th><th scope="col">{t("colTrigger")}</th><th scope="col">{t("colPeriod")}</th><th scope="col">{t("colStatus")}</th><th scope="col" className="num">{t("colImported")}</th><th scope="col">{t("colDetails")}</th></tr>
            </thead>
            <tbody>
              {s.runs.map((r) => (
                <tr key={r.id}>
                  <td>{format.date(r.startedAt)}</td>
                  <td>{t(`trigger.${r.trigger}`)}</td>
                  <td>{r.period}</td>
                  <td><span className={`badge ${runBadge[r.status]}`}>{t(`status.${r.status}`)}</span></td>
                  <td className="num">{r.invoicesImported}</td>
                  <td>
                    {r.details && <div className="small pre-line">{r.details}</div>}
                    {r.error && <div className="alert small">{r.error}</div>}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

function InvoicePanel({ invoice, summary, rows }: { invoice: PartnerInvoice; summary: Loaded<ReconciliationSummary>; rows: Loaded<ProfitabilityRow[]> }) {
  const { api } = useSession();
  const [statementId, setStatementId] = useState<string | null>(null);
  const [message, setMessage] = useState<Message>(null);
  const [filter, setFilter] = useState<ReconciliationState | "all">("all");
  const t = useTranslations("billing");
  const states = useTranslations("ui.status.reconciliation");
  const c = useTranslations("billing.cycle");
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const tableError = useTableError();

  async function generate() {
    setMessage(null);
    try {
      const r = await api.generateStatements(invoice.id);
      setMessage({ ok: true, text: t("generated", { created: r.created, rebuilt: r.rebuilt, skipped: r.skippedNotDraft }) });
      rows.reload();
      summary.reload();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  async function downloadErp() {
    try {
      const data = await api.erpExport(invoice.id);
      const url = URL.createObjectURL(new Blob([JSON.stringify(data, null, 2)], { type: "application/json" }));
      const a = Object.assign(document.createElement("a"), { href: url, download: `erp-${invoice.invoiceNumber}.json` });
      a.click();
      URL.revokeObjectURL(url);
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  const results = summary.data && rows.data ? reconciliationRows(summary.data, rows.data) : null;
  const kpis = summary.data && rows.data ? reconciliationKpis(summary.data, rows.data) : null;
  const counts = new Map<ReconciliationState, number>();
  for (const r of results ?? []) counts.set(r.state, (counts.get(r.state) ?? 0) + 1);
  const visible = (results ?? []).filter((r) => filter === "all" || r.state === filter);
  const columns: Column<ReconciliationRow>[] = [
    { key: "customer", header: t("colCustomer"), cell: (r) => r.customer, sortValue: (r) => r.customer },
    { key: "result", header: c("colResult"), cell: (r) => <StatusBadge kind="reconciliation" status={r.state} />, sortValue: (r) => r.state },
    { key: "cost", header: c("colMicrosoftCost"), numeric: true, cell: (r) => format.usd(r.cost), sortValue: (r) => r.cost },
    { key: "billed", header: c("colBilled"), numeric: true, cell: (r) => format.usd(r.billed), sortValue: (r) => r.billed },
    { key: "difference", header: c("colDifference"), numeric: true, cell: (r) => signedUsd(r.difference, format.usd), sortValue: (r) => r.difference, csv: (r) => r.difference.toFixed(2) },
    { key: "margin", header: c("colMarginPercent"), numeric: true, cell: (r) => (r.marginPercent == null ? "—" : `${r.marginPercent}%`), sortValue: (r) => r.marginPercent },
    { key: "unmapped", header: t("colUnmapped"), numeric: true, cell: (r) => r.unmappedLines, sortValue: (r) => r.unmappedLines },
    { key: "statement", header: c("colStatement"), cell: (r) => (r.statementStatus ? <Badge tone={r.statementStatus === "Draft" ? "warn" : r.statementStatus === "Issued" ? "ok" : "info"}>{t(`statementStatus.${r.statementStatus}`)}</Badge> : "—") },
    { key: "action", header: t("colAction"), hideHeader: true, cell: (r) => (r.statementId ? <button onClick={() => setStatementId(r.statementId)}>{t("view")}</button> : null) },
  ];
  const chipKeys: ReconciliationState[] = ["match", "quantityDiff", "noSubscription", "noPrice", "adjustment"];

  return (
    <section aria-labelledby="invoice-title" className="mt-6">
      <h2 id="invoice-title">{t("invoiceTitle", { number: invoice.invoiceNumber })}</h2>
      {kpis && (
        <KpiGrid label={c("kpisLabel")}>
          <KpiCard label={c("kpiCost")} period={invoicePeriod(invoice, format)} value={format.usd(kpis.cost)} definition={c("kpiCostDefinition")} />
          <KpiCard label={c("kpiBilled")} period={invoicePeriod(invoice, format)} value={format.usd(kpis.billed)} definition={c("kpiBilledDefinition")} />
          <KpiCard label={c("kpiMargin")} period={invoicePeriod(invoice, format)} value={format.usd(kpis.margin)} tone={kpis.margin < 0 ? "err" : "default"}
            delta={kpis.marginPercent == null ? undefined : c("marginPercent", { percent: kpis.marginPercent })} definition={c("kpiMarginDefinition")} />
          <KpiCard label={c("kpiLines")} period={invoicePeriod(invoice, format)} value={c("linesValue", { matched: kpis.matchedLines, total: kpis.totalLines })} definition={c("kpiLinesDefinition")} />
          <KpiCard label={c("kpiDifference")} period={invoicePeriod(invoice, format)} value={format.usd(kpis.unresolved)} tone={kpis.unresolved === 0 ? "ok" : "err"}
            delta={kpis.unresolved === 0 ? c("differenceNone") : c("differenceBlocks")} definition={c("kpiDifferenceDefinition")} />
        </KpiGrid>
      )}
      {kpis && kpis.unresolved !== 0 && <Callout tone="warn" title={c("blockedTitle")}>{c("blockedText", { amount: format.usd(kpis.unresolved) })}</Callout>}
      {summary.data && summary.data.unassignedCustomers.length > 0 && (
        <details className="mt-3">
          <summary>{t("unassignedSummary")}</summary>
          <ul>{summary.data.unassignedCustomers.map((u) => <li key={u.customerTenantId}>{u.customerName} <code>{u.customerTenantId}</code> · {format.usd(u.subtotal)}</li>)}</ul>
        </details>
      )}
      <div className="actions my-4">
        <button className="primary" onClick={generate}>{t("generate")}</button>
        <button onClick={downloadErp}>{t("exportErp")}</button>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      <h3>{c("resultsTitle")}</h3>
      <DataTable caption={c("resultsTitle")} columns={columns} rows={results ? visible : null} rowKey={(r) => r.key}
        loading={summary.loading || rows.loading} error={tableError(summary.error ?? rows.error, () => { summary.reload(); rows.reload(); })}
        exportName={c("exportFile", { number: invoice.invoiceNumber })} empty={{ title: c("resultsEmpty") }}
        toolbar={results && (
          <FilterChips label={c("filterLabel")} value={filter} onChange={setFilter} chips={[
            { key: "all", label: c("filterAll"), count: results.length },
            ...chipKeys.filter((k) => counts.get(k)).map((k) => ({ key: k, label: st(k), count: counts.get(k) })),
          ]} />
        )} />
      <p className="muted small">{c("differenceLegend")}</p>
      {statementId && <StatementPanel key={statementId} statementId={statementId} onChanged={rows.reload} />}
    </section>
  );

  function st(k: ReconciliationState) {
    return states(k);
  }
}

const signedUsd = (n: number, usd: (v: number) => string) => (n > 0 ? `+${usd(n)}` : n < 0 ? `−${usd(-n)}` : usd(0));
const invoicePeriod = (i: PartnerInvoice, format: ReturnType<typeof useFormat>) => (i.billingPeriodStart ? format.month(i.billingPeriodStart) : i.invoiceNumber);

function StatementPanel({ statementId, onChanged }: { statementId: string; onChanged: () => void }) {
  const { api } = useSession();
  const loaded = useLoader(() => api.statement(statementId), [api, statementId]);
  const [updated, setUpdated] = useState<Statement | null>(null);
  const [description, setDescription] = useState("");
  const [amount, setAmount] = useState("");
  const [message, setMessage] = useState<Message>(null);
  const statement = updated ?? loaded.data;
  const t = useTranslations("billing");
  const common = useTranslations("common");
  const format = useFormat();
  const errorMessage = useErrorMessage();

  if (!statement) return loaded.error ? <p className="alert">{loaded.error}</p> : <p className="muted" role="status">{common("loading")}</p>;

  async function run(fn: () => Promise<Statement>, ok: string) {
    setMessage(null);
    try {
      setUpdated(await fn());
      setMessage({ ok: true, text: ok });
      onChanged();
    } catch (e) {
      setMessage({ ok: false, text: errorMessage(e) });
    }
  }

  return (
    <section className="card mt-6" aria-labelledby="statement-title">
      <h3 id="statement-title" className="mt-0">{t("statementTitle", { number: statement.number, status: t(`statementStatus.${statement.status}`) })}</h3>
      <p>{t("statementTotals", { revenue: format.usd(statement.revenue), cost: format.usd(statement.cost ?? 0), margin: format.usd(statement.margin ?? 0) })}</p>
      <div className="table-wrap">
        <table>
          <thead><tr><th scope="col">{t("colConcept")}</th><th scope="col">{t("colPeriod")}</th><th scope="col" className="num">{t("colQuantity")}</th><th scope="col" className="num">{t("colCost")}</th><th scope="col" className="num">{t("colRevenue")}</th><th scope="col">{t("colPricingBasis")}</th></tr></thead>
          <tbody>
            {statement.lines.map((l) => (
              <tr key={l.id}>
                <td>{l.description}</td>
                <td>{format.date(l.chargeStartDate)} – {format.date(l.chargeEndDate)}</td>
                <td className="num">{l.quantity}</td>
                <td className="num">{l.cost == null ? "—" : format.usd(l.cost)}</td>
                <td className="num">{format.usd(l.revenue)}</td>
                <td>{l.pricingBasis}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {statement.status === "Draft" && (
        <>
          <form className="actions mt-4" onSubmit={(e) => { e.preventDefault(); void run(() => api.addAdjustment(statement.id, description, Number(amount)), t("adjustmentAdded")); setDescription(""); setAmount(""); }}>
            <label>{t("adjustmentDescription")}<input value={description} onChange={(e) => setDescription(e.target.value)} /></label>
            <label>{t("adjustmentAmount")}<input type="number" step="0.01" value={amount} onChange={(e) => setAmount(e.target.value)} /></label>
            <button type="submit" disabled={description.trim().length < 3 || !Number(amount)}>{t("addAdjustment")}</button>
          </form>
          <div className="actions mt-3">
            <button className="primary" onClick={() => run(() => api.approveStatement(statement), t("approved"))}>{t("approve")}</button>
          </div>
        </>
      )}
      {statement.status === "Approved" && (
        <div className="actions mt-3">
          <button onClick={() => run(() => api.issueStatement(statement), t("issued"))}>{t("issue")}</button>
          <span className="muted">{t("issueRequires")}</span>
        </div>
      )}
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}
