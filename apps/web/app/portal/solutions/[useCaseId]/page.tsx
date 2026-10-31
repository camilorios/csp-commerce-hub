"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { UseCaseDetail } from "../../../../components/solutions/UseCaseDetail";
import { useCatalog } from "../../../../lib/queries";
import { useSession } from "../../../../lib/session";
import { useCases } from "../../../../lib/useCases";

export default function UseCasePage() {
  const { useCaseId } = useParams<{ useCaseId: string }>();
  const { organizationId } = useSession();
  const items = useCatalog();
  const useCase = useCases.find((u) => u.id === useCaseId);

  if (!organizationId) return <p className="alert" role="alert">Selecciona una organización.</p>;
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
