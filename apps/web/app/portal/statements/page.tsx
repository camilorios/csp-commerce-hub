"use client";

import { useState } from "react";
import { StatementPdfButton } from "../../../components/statements/StatementPdfButton";
import { formatDate, formatUsd } from "../../../lib/format";
import { invoiceMonth, sectionRows } from "../../../lib/invoice";
import { useSession } from "../../../lib/session";
import type { Statement, StatementLineCategory } from "../../../lib/types";
import { useLoader } from "../../../lib/useLoader";

const sections: { category: StatementLineCategory; title: string; hint: string; unit: string }[] = [
  { category: "License", title: "Licencias", hint: "Microsoft 365 y otras suscripciones por licencia, incluidos prorrateos de altas, bajas y cambios.", unit: "licencias" },
  { category: "AzureConsumption", title: "Consumo de Azure", hint: "Uso del mes por suscripción de Azure (incluye reservas y planes de ahorro).", unit: "" },
  { category: "Adjustment", title: "Otros cargos y ajustes", hint: "Servicios y ajustes de tu proveedor.", unit: "" },
];

export default function StatementsPage() {
  const { api, organizationId, me } = useSession();
  const statements = useLoader(organizationId ? () => api.customerStatements(organizationId) : null, [api, organizationId]);
  const [selectedId, setSelectedId] = useState<string | null>(null);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  const list = [...(statements.data ?? [])].sort((a, b) => (b.periodStart ?? b.number).localeCompare(a.periodStart ?? a.number));
  const current = list.find((s) => s.id === selectedId) ?? list[0];
  const org = me.organizations.find((o) => o.id === organizationId);

  return (
    <>
      <div className="page-head no-print">
        <div>
          <h1>Facturación</h1>
          <p className="muted">Tu factura mensual de licencias y consumo de Azure, en USD.</p>
        </div>
        {list.length > 0 && (
          <div className="actions">
            <label>
              Mes
              <select value={current?.id} onChange={(e) => setSelectedId(e.target.value)}>
                {list.map((s) => <option key={s.id} value={s.id}>{invoiceMonth(s)}</option>)}
              </select>
            </label>
            {current && <StatementPdfButton api={api} organizationId={organizationId} statement={current} />}
            {/* Browser print stays as the alternative (UX-13). */}
            <button onClick={() => window.print()}>Imprimir</button>
          </div>
        )}
      </div>

      {statements.error && <p className="alert" role="alert">{statements.error}</p>}
      {statements.loading && <p className="muted" role="status">Cargando…</p>}
      {statements.data?.length === 0 && (
        <div className="empty card">
          <h2>Aún no hay facturas</h2>
          <p className="muted">Tu proveedor publica la factura de cada mes cuando Microsoft cierra el periodo.</p>
        </div>
      )}

      {current && <MonthlyInvoice statement={current} customerName={org?.name} />}

      {list.length > 1 && (
        <section className="no-print">
          <h2>Historial</h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th scope="col">Mes</th><th scope="col" className="num">Licencias</th><th scope="col" className="num">Azure</th><th scope="col" className="num">Total</th><th scope="col"><span className="sr-only">Ver</span></th></tr></thead>
              <tbody>
                {list.map((s) => (
                  <tr key={s.id} aria-current={s.id === current?.id ? "true" : undefined}>
                    <td>{invoiceMonth(s)}</td>
                    <td className="num">{formatUsd(s.totals?.licenses ?? 0)}</td>
                    <td className="num">{formatUsd(s.totals?.azureConsumption ?? 0)}</td>
                    <td className="num"><strong>{formatUsd(s.revenue)}</strong></td>
                    <td><button className="link" onClick={() => { setSelectedId(s.id); window.scrollTo({ top: 0, behavior: "smooth" }); }}>Ver</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>
      )}
    </>
  );
}

function MonthlyInvoice({ statement: s, customerName }: { statement: Statement; customerName?: string }) {
  const totals = s.totals ?? { licenses: s.revenue, azureConsumption: 0, adjustments: 0 };
  return (
    <article className="invoice card">
      <header className="invoice-head">
        <div>
          <p className="eyebrow">Factura mensual</p>
          <h2>{invoiceMonth(s)}</h2>
          <p className="muted small">{customerName} · Periodo {formatDate(s.periodStart)} – {formatDate(s.periodEnd)}</p>
        </div>
        <div className="invoice-meta">
          <span className={`badge ${s.status === "Issued" ? "ok" : ""}`}>{s.status === "Issued" ? "Factura emitida" : "Estado de cuenta"}</span>
          <span className="muted small">N.º {s.number}</span>
          {s.fiscalAuthorizationNumber && <span className="muted small">Autorización FEL <code>{s.fiscalAuthorizationNumber}</code></span>}
        </div>
      </header>

      <div className="invoice-totals">
        <div><span>Licencias</span><strong>{formatUsd(totals.licenses)}</strong></div>
        <div><span>Consumo de Azure</span><strong>{formatUsd(totals.azureConsumption)}</strong></div>
        {totals.adjustments !== 0 && <div><span>Otros cargos y ajustes</span><strong>{formatUsd(totals.adjustments)}</strong></div>}
        <div className="grand"><span>Total del mes</span><strong>{formatUsd(s.revenue)}</strong></div>
      </div>

      {sections.map(({ category, title, hint, unit }) => {
        const rows = sectionRows(s.lines, category);
        if (rows.length === 0) return null;
        const subtotal = rows.reduce((sum, r) => sum + r.amount, 0);
        return (
          <section key={category} className="invoice-section">
            <div className="invoice-section-head">
              <h3>{title}</h3>
              <strong>{formatUsd(subtotal)}</strong>
            </div>
            <p className="muted small">{hint}</p>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th scope="col">{category === "AzureConsumption" ? "Suscripción" : "Concepto"}</th>
                    <th scope="col">Periodo</th>
                    {category === "License" && <th scope="col" className="num">Cantidad</th>}
                    <th scope="col" className="num">Importe</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((r) => (
                    <tr key={r.key}>
                      <td>
                        {r.description}
                        {category === "AzureConsumption" && r.key.split("|")[1] && <div className="muted small"><code>{r.key.split("|")[1]}</code></div>}
                      </td>
                      <td className="small">{formatDate(r.periodStart)} – {formatDate(r.periodEnd)}</td>
                      {category === "License" && <td className="num">{r.quantity} {unit}</td>}
                      <td className="num">{formatUsd(r.amount)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        );
      })}

      <p className="muted small">
        Importes en USD. {s.status === "Issued" ? "Documento tributario certificado (FEL)." : "Este estado de cuenta no es un documento fiscal; la factura FEL se emite por separado."}
      </p>
    </article>
  );
}
