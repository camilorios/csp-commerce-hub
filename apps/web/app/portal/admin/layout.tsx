"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, type ReactNode } from "react";
import { useSession } from "../../../lib/session";

/**
 * ACCESS-AUTO-02: the partner console is only for partner staff (home tenant with PlatformAdmin, PartnerOperator or
 * FinanceAnalyst), whatever CUSTOMER_SELF_SERVICE says. A customer user who opens a console address is sent to the
 * self-service portal; the API refuses the console's calls anyway (partner policies).
 */
export default function ConsoleLayout({ children }: { children: ReactNode }) {
  const { me } = useSession();
  const router = useRouter();
  const t = useTranslations("console");
  const allowed = me.isPartnerStaff;

  useEffect(() => {
    if (!allowed) router.replace("/portal");
  }, [allowed, router]);

  if (!allowed) {
    return <p className="alert" role="alert">{t("partnerOnly")} <Link href="/portal">{t("toPortal")}</Link></p>;
  }
  return <>{children}</>;
}
