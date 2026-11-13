"use client";

import { ReceiptText } from "lucide-react";
import { useTranslations } from "next-intl";
import { useState } from "react";
import { EmptyState } from "../../../components/ui/EmptyState";
import { StatementPdfButton } from "../../../components/statements/StatementPdfButton";
import { useFormat } from "../../../lib/i18n";
import { invoiceMonth, sectionRows } from "../../../lib/invoice";
import { useSession } from "../../../lib/session";
import type { Statement, StatementLineCategory } from "../../../lib/types";
import { useLoader } from "../../../lib/useLoader";

// Title and hint of each section are messages `statements.section.<category>`.
const sections: StatementLineCategory[] = ["License", "AzureConsumption", "ManagedService", "Adjustment"];

export default function StatementsPage() {
  const { api, organizationId, me } = useSession();
  const statements = useLoader(organizationId ? () => api.customerStatements(organizationId) : null, [api, organizationId]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const t = useTranslations("statements");
  const common = useTranslations("common");
  const format = useFormat();

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;

  const list = [...(statements.data ?? [])].sort((a, b) => (b.periodStart ?? b.number).localeCompare(a.periodStart ?? a.number));
  const current = list.find((s) => s.id === selectedId) ?? list[0];
  const org = me.organizations.find((o) => o.id === organizationId);

  return (
    <>
      <div className="page-head no-print">
        <div>
          <h1>{t("title")}</h1>
          <p className="muted">{t("lead")}</p>
        </div>
        {list.length > 0 && (
          <div className="actions">
            <label>
              {t("month")}
              <select value={current?.id} onChange={(e) => setSelectedId(e.target.value)}>
                {list.map((s) => <option key={s.id} value={s.id}>{invoiceMonth(s, format.month)}</option>)}
              </select>
            </label>
            {current && <StatementPdfButton api={api} organizationId={organizationId} statement={current} />}
            {/* Browser print stays as the alternative (UX-13). */}
            <button onClick={() => window.print()}>{t("print")}</button>
          </div>
        )}
      </div>

      {statements.error && <p className="alert" role="alert">{statements.error}</p>}
      {statements.loading && <p className="muted" role="status">{common("loading")}</p>}
      {statements.data?.length === 0 && (
        <EmptyState icon={ReceiptText} title={t("emptyTitle")}><p className="mt-0">{t("emptyText")}</p></EmptyState>
      )}

      {current && <MonthlyInvoice statement={current} customerName={org?.name} />}

      {list.length > 1 && (
        <section className="no-print">
          <h2>{t("history")}</h2>
          <div className="table-wrap">
            <table>
              <thead><tr><th scope="col">{t("month")}</th><th scope="col" className="num">{t("licenses")}</th><th scope="col" className="num">{t("azure")}</th><th scope="col" className="num">{t("total")}</th><th scope="col"><span className="sr-only">{t("view")}</span></th></tr></thead>
              <tbody>
                {list.map((s) => (
                  <tr key={s.id} aria-current={s.id === current?.id ? "true" : undefined}>
                    <td>{invoiceMonth(s, format.month)}</td>
                    <td className="num">{format.money(s.totals?.licenses ?? 0, s.currency)}</td>
                    <td className="num">{format.money(s.totals?.azureConsumption ?? 0, s.currency)}</td>
                    <td className="num"><strong>{format.money(s.revenue, s.currency)}</strong></td>
                    <td><button className="link" onClick={() => { setSelectedId(s.id); window.scrollTo({ top: 0, behavior: "smooth" }); }}>{t("view")}</button></td>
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
  const totals = s.totals ?? { licenses: s.revenue, azureConsumption: 0, adjustments: 0, managedServices: 0 };
  const t = useTranslations("statements");
  const format = useFormat();
  const money = (value: number) => format.money(value, s.currency);
  return (
    <article className="invoice card">
      <header className="invoice-head">
        <div>
          <p className="eyebrow">{t("monthlyInvoice")}</p>
          <h2>{invoiceMonth(s, format.month)}</h2>
          <p className="muted small">{customerName} · {t("period", { start: format.date(s.periodStart), end: format.date(s.periodEnd) })}</p>
        </div>
        <div className="invoice-meta">
          <span className={`badge ${s.status === "Issued" ? "ok" : ""}`}>{s.status === "Issued" ? t("issued") : t("statement")}</span>
          <span className="muted small">{t("number", { number: s.number })}</span>
        </div>
      </header>

      <div className="invoice-totals">
        <div><span>{t("section.License.title")}</span><strong>{money(totals.licenses)}</strong></div>
        <div><span>{t("section.AzureConsumption.title")}</span><strong>{money(totals.azureConsumption)}</strong></div>
        {totals.managedServices !== 0 && <div><span>{t("section.ManagedService.title")}</span><strong>{money(totals.managedServices)}</strong></div>}
        {totals.adjustments !== 0 && <div><span>{t("section.Adjustment.title")}</span><strong>{money(totals.adjustments)}</strong></div>}
        <div className="grand"><span>{t("monthTotal")}</span><strong>{money(s.revenue)}</strong></div>
      </div>

      {sections.map((category) => {
        const rows = sectionRows(s.lines, category);
        if (rows.length === 0) return null;
        const subtotal = rows.reduce((sum, r) => sum + r.amount, 0);
        return (
          <section key={category} className="invoice-section">
            <div className="invoice-section-head">
              <h3>{t(`section.${category}.title`)}</h3>
              <strong>{money(subtotal)}</strong>
            </div>
            <p className="muted small">{t(`section.${category}.hint`)}</p>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th scope="col">{category === "AzureConsumption" ? t("subscription") : t("concept")}</th>
                    <th scope="col">{t("periodColumn")}</th>
                    {category === "License" && <th scope="col" className="num">{t("quantity")}</th>}
                    <th scope="col" className="num">{t("amount")}</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((r) => (
                    <tr key={r.key}>
                      <td>
                        {r.description}
                        {category === "AzureConsumption" && r.key.split("|")[1] && <div className="muted small"><code>{r.key.split("|")[1]}</code></div>}
                      </td>
                      <td className="small">{format.date(r.periodStart)} – {format.date(r.periodEnd)}</td>
                      {category === "License" && <td className="num">{t("licenseCount", { count: r.quantity })}</td>}
                      <td className="num">{money(r.amount)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        );
      })}

      <p className="muted small">
        {t("amountsIn", { currency: s.currency ?? "USD" })} {t("notFiscal")}
      </p>
    </article>
  );
}
