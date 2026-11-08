"use client";

import { useTranslations } from "next-intl";
import { useEffect, useState } from "react";
import { useErrorMessage, useFormat } from "../../../../lib/i18n";
import { isFinance } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { BillingImportRun, PartnerInvoice, Statement } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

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
  const format = useFormat();
  const errorMessage = useErrorMessage();
  const running = invoices.data?.some((i) => i.ingestStatus === "Ingesting") ?? false;
  const { reload } = invoices;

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

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t.rich("lead", { strong: (c) => <strong>{c}</strong> })}</p>
      <section className="card" aria-labelledby="upload-title">
        <h2 id="upload-title" className="mt-0">{t("upload.title")}</h2>
        <ol className="muted small">
          <li>{t.rich("upload.step1", { strong: (c) => <strong>{c}</strong> })}</li>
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
        <p className="muted small">{t("upload.hint")}</p>
      </section>
      <AutoImportPanel onImported={invoices.reload} />
      <h2 className="mt-6">{t("graph.title")}</h2>
      <p className="muted small">{t("graph.lead")}</p>
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void act(() => api.registerInvoice(number), t("registered")); setNumber(""); }}>
        <label>
          {t("invoiceNumber")}
          <input value={number} onChange={(e) => setNumber(e.target.value)} placeholder="G016907411" />
        </label>
        <button type="submit" disabled={number.trim().length < 4}>{t("register")}</button>
        <button type="button" onClick={invoices.reload}>{t("refresh")}</button>
      </form>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {invoices.error && <p className="alert" role="alert">{invoices.error}</p>}
      {invoices.data && invoices.data.length > 0 && (
        <div className="table-wrap mt-4">
          <table>
            <thead>
              <tr><th scope="col">{t("colInvoice")}</th><th scope="col">{t("colStatus")}</th><th scope="col" className="num">{t("colLines")}</th><th scope="col" className="num">{t("colTotal")}</th><th scope="col">{t("colIngested")}</th><th scope="col"><span className="sr-only">{t("colActions")}</span></th></tr>
            </thead>
            <tbody>
              {invoices.data.map((i) => (
                <tr key={i.id}>
                  <td>
                    <strong>{i.invoiceNumber}</strong>
                    <div className="muted small">{i.source === "Upload" ? t("source.Upload", { file: i.sourceFileName ?? "" }) : t("source.Graph")}</div>
                    {i.error && <div className="alert">{i.error}</div>}
                  </td>
                  <td>
                    <span className={`badge ${i.ingestStatus === "Ingested" ? "ok" : i.ingestStatus === "Failed" ? "bad" : "warn"}`}>{t(`ingest.${i.ingestStatus}`)}</span>
                    {i.ingestStatus === "Ingesting" && i.ingestStage && (
                      <div className="muted small" role="status">{t(`stage.${i.ingestStage}`, { n: i.ingestProcessedLines ?? 0 })}</div>
                    )}
                  </td>
                  <td className="num">{i.lineCount}</td>
                  <td className="num">{format.usd(i.totalCharges)}</td>
                  <td>{format.date(i.ingestedAt)}</td>
                  <td className="actions">
                    <button disabled={i.ingestStatus === "Ingesting"} onClick={() => act(() => api.ingestInvoice(i.id), t("ingestStarted"))}>{i.ingestStatus === "Failed" ? t("ingest.retry") : t("ingest.action")}</button>
                    <button disabled={i.ingestStatus !== "Ingested"} onClick={() => setSelected(i)}>{t("open")}</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {selected && <InvoicePanel key={selected.id} invoice={selected} />}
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
      <h2 id="auto-import-title" className="mt-0">{t("title")}</h2>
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

function InvoicePanel({ invoice }: { invoice: PartnerInvoice }) {
  const { api } = useSession();
  const summary = useLoader(() => api.reconciliation(invoice.id), [api, invoice.id]);
  const rows = useLoader(() => api.profitability(invoice.id), [api, invoice.id]);
  const [statementId, setStatementId] = useState<string | null>(null);
  const [message, setMessage] = useState<Message>(null);
  const t = useTranslations("billing");
  const format = useFormat();
  const errorMessage = useErrorMessage();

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

  const totals = rows.data?.reduce((t, r) => ({ cost: t.cost + r.cost, revenue: t.revenue + r.revenue }), { cost: 0, revenue: 0 });

  return (
    <section aria-labelledby="invoice-title" className="mt-6">
      <h2 id="invoice-title">{t("invoiceTitle", { number: invoice.invoiceNumber })}</h2>
      {summary.data && (
        <div className="grid">
          <div className="card kpi">{t.rich("kpiTotal", { amount: format.usd(summary.data.total), lines: summary.data.lines, strong: (c) => <strong>{c}</strong> })}</div>
          <div className="card kpi">{t.rich("kpiStatementsCost", { amount: format.usd(summary.data.statementsCost), strong: (c) => <strong>{c}</strong> })}</div>
          <div className="card kpi">{t.rich("kpiVariance", { amount: format.usd(summary.data.variance), strong: (c) => <strong>{c}</strong> })}</div>
          <div className="card kpi">{t.rich("kpiUnassigned", { n: summary.data.unassignedCustomers.length, strong: (c) => <strong>{c}</strong> })}</div>
        </div>
      )}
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
      {rows.data && rows.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <caption className="muted cell-button">
              {t("profitability", { cost: format.usd(totals!.cost), revenue: format.usd(totals!.revenue), margin: format.usd(totals!.revenue - totals!.cost) })}
            </caption>
            <thead>
              <tr><th scope="col">{t("colCustomer")}</th><th scope="col">{t("colStatus")}</th><th scope="col" className="num">{t("colCost")}</th><th scope="col" className="num">{t("colRevenue")}</th><th scope="col" className="num">{t("colMargin")}</th><th scope="col" className="num">%</th><th scope="col" className="num">{t("colUnmapped")}</th><th scope="col"><span className="sr-only">{t("colAction")}</span></th></tr>
            </thead>
            <tbody>
              {rows.data.map((r) => (
                <tr key={r.organizationId}>
                  <td>{r.organizationName}</td>
                  <td>{r.status && <span className={`badge ${r.status === "Draft" ? "warn" : "ok"}`}>{t(`statementStatus.${r.status}`)}</span>}</td>
                  <td className="num">{format.usd(r.cost)}</td>
                  <td className="num">{format.usd(r.revenue)}</td>
                  <td className="num">{format.usd(r.margin)}</td>
                  <td className="num">{r.marginPercent ?? "—"}</td>
                  <td className="num">{r.unmappedLines > 0 ? <span className="badge warn">{r.unmappedLines}</span> : 0}</td>
                  <td>{r.statementId && <button onClick={() => setStatementId(r.statementId)}>{t("view")}</button>}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {statementId && <StatementPanel key={statementId} statementId={statementId} onChanged={rows.reload} />}
    </section>
  );
}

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
