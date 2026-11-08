"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { UseCaseDetail } from "../../../../components/solutions/UseCaseDetail";
import { useCatalog, useUseCases } from "../../../../lib/queries";
import { useSession } from "../../../../lib/session";

export default function UseCasePage() {
  const { useCaseId } = useParams<{ useCaseId: string }>();
  const { organizationId } = useSession();
  const items = useCatalog();
  const useCases = useUseCases();
  const useCase = useCases.data?.find((u) => u.slug === useCaseId);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;
  if (useCases.loading) return <p className="muted" role="status">Cargando…</p>;
  if (useCases.error) return <p className="alert" role="alert">{useCases.error}</p>;
  if (!useCase) {
    return <p className="alert" role="alert">Ese caso de uso no existe. <Link href="/portal/solutions">Ver todos</Link></p>;
  }
  return (
    <>
      <UseCaseDetail useCase={useCase} items={items.data ?? []} loading={items.loading} />
      {items.error && <p className="alert" role="alert">{items.error}</p>}
    </>
  );
}
