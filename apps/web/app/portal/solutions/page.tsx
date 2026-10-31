"use client";

import Link from "next/link";
import { UseCaseIcon } from "../../../components/solutions/UseCaseIcon";
import { useCatalog } from "../../../lib/queries";
import { useSession } from "../../../lib/session";
import { useCases } from "../../../lib/useCases";

export default function SolutionsPage() {
  const { organizationId } = useSession();
  const items = useCatalog();

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;

  return (
    <>
      <div className="page-head">
        <div>
          <h1>Soluciones por caso de uso</h1>
          <p className="muted">Elige lo que quieres lograr y te decimos qué licencias necesitas según el tamaño de tu empresa. Si quieres ayuda para implementarlo, solicita una cotización de servicios profesionales.</p>
        </div>
      </div>
      {/* Each use case has its own URL, so a recommendation can be shared or bookmarked (Diagnóstico 4.3). */}
      <div className="usecase-grid">
        {useCases.map((u) => (
          <Link key={u.id} className="usecase-card" href={`/portal/solutions/${u.id}`}>
            <span className="usecase-icon" aria-hidden="true"><UseCaseIcon id={u.id} /></span>
            <strong>{u.title}</strong>
            <span className="muted small">{u.summary}</span>
            <span className="link-text">Ver recomendación →</span>
          </Link>
        ))}
      </div>
      {items.error && <p className="alert" role="alert">{items.error}</p>}
    </>
  );
}
