"use client";

import { formatDate, formatUsd } from "../../../lib/format";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

export default function StatementsPage() {
  const { api, organizationId } = useSession();
  const statements = useLoader(organizationId ? () => api.customerStatements(organizationId) : null, [api, organizationId]);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  return (
    <>
      <h1>Estados de cuenta</h1>
      <p className="muted">Cargos de tus servicios Microsoft por periodo, en USD. El documento fiscal (FEL) se emite por separado.</p>
      {statements.error && <p className="alert" role="alert">{statements.error}</p>}
      {statements.loading && <p className="muted" role="status">Cargando…</p>}
      {statements.data?.length === 0 && <p className="muted">Aún no hay estados de cuenta aprobados.</p>}
      {statements.data?.map((s) => (
        <article key={s.id} className="card" style={{ marginBottom: "1rem" }}>
          <h2 style={{ marginTop: 0 }}>{s.number} · {formatUsd(s.revenue)}</h2>
          {s.fiscalAuthorizationNumber && <p>Autorización FEL: <code>{s.fiscalAuthorizationNumber}</code></p>}
          <div className="table-wrap">
            <table>
              <thead><tr><th scope="col">Concepto</th><th scope="col">Periodo</th><th scope="col" className="num">Cantidad</th><th scope="col" className="num">Importe</th></tr></thead>
              <tbody>
                {s.lines.map((l) => (
                  <tr key={l.id}>
                    <td>{l.description}</td>
                    <td>{formatDate(l.chargeStartDate)} – {formatDate(l.chargeEndDate)}</td>
                    <td className="num">{l.quantity}</td>
                    <td className="num">{formatUsd(l.revenue)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </article>
      ))}
    </>
  );
}
