"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { NewSaleWizard } from "../../../../components/sale/NewSaleWizard";
import { PageHeader } from "../../../../components/ui/PageHeader";

/**
 * CSPHUB-UI Fase 2 · Nueva venta (no mockup 02: designed with the language of 01/03/04). A new console page that
 * composes the cart's existing endpoints; it changes no API rule, existing route or permission.
 */
export default function NewSalePage() {
  const t = useTranslations("newSale");
  const nav = useTranslations("nav");
  return (
    <>
      <PageHeader title={t("title")} crumbs={[{ label: nav("summary"), href: "/portal/admin" }, { label: t("title") }]}
        context={<p>{t.rich("lead", { approvals: (chunks) => <Link href="/portal/admin/approvals">{chunks}</Link> })}</p>} />
      <NewSaleWizard />
    </>
  );
}
