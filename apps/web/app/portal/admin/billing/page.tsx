"use client";

import { useState } from "react";
import { formatDate, formatUsd } from "../../../../lib/format";
import { isFinance } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import type { PartnerInvoice, Statement } from "../../../../lib/types";
import { errorMessage, useLoader } from "../../../../lib/useLoader";

type Message = { ok: boolean; text: string } | null;

const ingestLabel = { NotIngested: "Sin ingerir", Ingesting: "Ingiriendo…", Ingested: "Ingerida", Failed: "Error" } as const;
const statementLabel = { Draft: "Borrador", Approved: "Aprobado", Issued: "Emitido (FEL)", Voided: "Anulado" } as const;

export default function BillingPage() {
  const { api, me } = useSession();
  const allowed = isFinance(me);
  const invoices = useLoader(allowed ? () => api.billingInvoices() : null, [api]);
  const [number, setNumber] = useState("");
  const [selected, setSelected] = useState<PartnerInvoice | null>(null);
  const [message, setMessage] = useState<Message>(null);

  if (!allowed) return <p className="alert" role="alert">Esta sección es solo para Finanzas.</p>;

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
      <h1>Facturación</h1>
      <p className="muted">
        Re-facturación a clientes a partir de la conciliación facturada de Microsoft (ADR 0003). Un estado de cuenta
        aprobado <strong>no es una factura fiscal</strong>: se emite como FEL solo a través de un certificador autorizado por la SAT.
      </p>
      <form className="actions" onSubmit={(e) => { e.preventDefault(); void act(() => api.registerInvoice(number), "Factura registrada."); setNumber(""); }}>
        <label>
          Número de factura de Microsoft (Partner Center)
          <input value={number} onChange={(e) => setNumber(e.target.value)} placeholder="G016907411" />
        </label>
        <button type="submit" disabled={number.trim().length < 4}>Registrar factura</button>
        <button type="button" onClick={invoices.reload}>Actualizar</button>
      </form>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {invoices.error && <p className="alert" role="alert">{invoices.error}</p>}
      {invoices.data && invoices.data.length > 0 && (
        <div className="table-wrap" style={{ marginTop: "1rem" }}>
          <table>
            <thead>
              <tr><th scope="col">Factura</th><th scope="col">Estado</th><th scope="col" className="num">Líneas</th><th scope="col" className="num">Total</th><th scope="col">Ingerida</th><th scope="col"><span className="sr-only">Acciones</span></th></tr>
            </thead>
            <tbody>
              {invoices.data.map((i) => (
                <tr key={i.id}>
                  <td><strong>{i.invoiceNumber}</strong>{i.error && <div className="alert">{i.error}</div>}</td>
                  <td><span className={`badge ${i.ingestStatus === "Ingested" ? "ok" : i.ingestStatus === "Failed" ? "bad" : "warn"}`}>{ingestLabel[i.ingestStatus]}</span></td>
                  <td className="num">{i.lineCount}</td>
                  <td className="num">{formatUsd(i.totalCharges)}</td>
                  <td>{formatDate(i.ingestedAt)}</td>
                  <td className="actions">
                    <button disabled={i.ingestStatus === "Ingesting"} onClick={() => act(() => api.ingestInvoice(i.id), "Ingesta iniciada. Actualiza en unos minutos.")}>Ingerir</button>
                    <button disabled={i.ingestStatus !== "Ingested"} onClick={() => setSelected(i)}>Abrir</button>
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

function InvoicePanel({ invoice }: { invoice: PartnerInvoice }) {
  const { api } = useSession();
  const summary = useLoader(() => api.reconciliation(invoice.id), [api, invoice.id]);
  const rows = useLoader(() => api.profitability(invoice.id), [api, invoice.id]);
  const [statementId, setStatementId] = useState<string | null>(null);
  const [message, setMessage] = useState<Message>(null);

  async function generate() {
    setMessage(null);
    try {
      const r = await api.generateStatements(invoice.id);
      setMessage({ ok: true, text: `Borradores: ${r.created} nuevos, ${r.rebuilt} recalculados, ${r.skippedNotDraft} ya aprobados sin cambios.` });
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
    <section aria-labelledby="invoice-title" style={{ marginTop: "1.5rem" }}>
      <h2 id="invoice-title">Factura {invoice.invoiceNumber}</h2>
      {summary.data && (
        <div className="grid">
          <div className="card kpi"><strong>{formatUsd(summary.data.total)}</strong> total Microsoft ({summary.data.lines} líneas)</div>
          <div className="card kpi"><strong>{formatUsd(summary.data.statementsCost)}</strong> costo en estados de cuenta</div>
          <div className="card kpi"><strong>{formatUsd(summary.data.variance)}</strong> costo aún sin estado de cuenta</div>
          <div className="card kpi"><strong>{summary.data.unassignedCustomers.length}</strong> clientes sin organización</div>
        </div>
      )}
      {summary.data && summary.data.unassignedCustomers.length > 0 && (
        <details style={{ marginTop: "0.75rem" }}>
          <summary>Clientes en la factura sin organización sincronizada</summary>
          <ul>{summary.data.unassignedCustomers.map((u) => <li key={u.customerTenantId}>{u.customerName} <code>{u.customerTenantId}</code> · {formatUsd(u.subtotal)}</li>)}</ul>
        </details>
      )}
      <div className="actions" style={{ margin: "1rem 0" }}>
        <button className="primary" onClick={generate}>Generar / recalcular borradores</button>
        <button onClick={downloadErp}>Exportar a ERP (aprobados)</button>
      </div>
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
      {rows.data && rows.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <caption className="muted" style={{ textAlign: "left", padding: "0.5rem 0.75rem" }}>
              Rentabilidad: costo {formatUsd(totals!.cost)} · ingreso {formatUsd(totals!.revenue)} · margen {formatUsd(totals!.revenue - totals!.cost)}
            </caption>
            <thead>
              <tr><th scope="col">Cliente</th><th scope="col">Estado</th><th scope="col" className="num">Costo</th><th scope="col" className="num">Ingreso</th><th scope="col" className="num">Margen</th><th scope="col" className="num">%</th><th scope="col" className="num">Sin mapeo</th><th scope="col"><span className="sr-only">Acción</span></th></tr>
            </thead>
            <tbody>
              {rows.data.map((r) => (
                <tr key={r.organizationId}>
                  <td>{r.organizationName}</td>
                  <td>{r.status && <span className={`badge ${r.status === "Draft" ? "warn" : "ok"}`}>{statementLabel[r.status]}</span>}</td>
                  <td className="num">{formatUsd(r.cost)}</td>
                  <td className="num">{formatUsd(r.revenue)}</td>
                  <td className="num">{formatUsd(r.margin)}</td>
                  <td className="num">{r.marginPercent ?? "—"}</td>
                  <td className="num">{r.unmappedLines > 0 ? <span className="badge warn">{r.unmappedLines}</span> : 0}</td>
                  <td>{r.statementId && <button onClick={() => setStatementId(r.statementId)}>Ver</button>}</td>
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

  if (!statement) return loaded.error ? <p className="alert">{loaded.error}</p> : <p className="muted" role="status">Cargando…</p>;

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
    <section className="card" style={{ marginTop: "1.5rem" }} aria-labelledby="statement-title">
      <h3 id="statement-title" style={{ marginTop: 0 }}>Estado de cuenta {statement.number} · {statementLabel[statement.status]}</h3>
      <p>Ingreso {formatUsd(statement.revenue)} · Costo {formatUsd(statement.cost ?? 0)} · Margen {formatUsd(statement.margin ?? 0)}</p>
      <div className="table-wrap">
        <table>
          <thead><tr><th scope="col">Concepto</th><th scope="col">Periodo</th><th scope="col" className="num">Cantidad</th><th scope="col" className="num">Costo</th><th scope="col" className="num">Ingreso</th><th scope="col">Base de precio</th></tr></thead>
          <tbody>
            {statement.lines.map((l) => (
              <tr key={l.id}>
                <td>{l.description}</td>
                <td>{formatDate(l.chargeStartDate)} – {formatDate(l.chargeEndDate)}</td>
                <td className="num">{l.quantity}</td>
                <td className="num">{l.cost == null ? "—" : formatUsd(l.cost)}</td>
                <td className="num">{formatUsd(l.revenue)}</td>
                <td>{l.pricingBasis}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {statement.status === "Draft" && (
        <>
          <form className="actions" style={{ marginTop: "1rem" }} onSubmit={(e) => { e.preventDefault(); void run(() => api.addAdjustment(statement.id, description, Number(amount)), "Ajuste añadido."); setDescription(""); setAmount(""); }}>
            <label>Ajuste (descripción)<input value={description} onChange={(e) => setDescription(e.target.value)} /></label>
            <label>Monto USD (negativo = descuento)<input type="number" step="0.01" value={amount} onChange={(e) => setAmount(e.target.value)} /></label>
            <button type="submit" disabled={description.trim().length < 3 || !Number(amount)}>Añadir ajuste</button>
          </form>
          <div className="actions" style={{ marginTop: "0.75rem" }}>
            <button className="primary" onClick={() => run(() => api.approveStatement(statement), "Estado de cuenta aprobado.")}>Aprobar</button>
          </div>
        </>
      )}
      {statement.status === "Approved" && (
        <div className="actions" style={{ marginTop: "0.75rem" }}>
          <button onClick={() => run(() => api.issueStatement(statement), "Emitido como FEL.")}>Emitir FEL</button>
          <span className="muted">Requiere un certificador FEL configurado.</span>
        </div>
      )}
      <div aria-live="polite">{message && <p className={message.ok ? "notice" : "alert"}>{message.text}</p>}</div>
    </section>
  );
}
