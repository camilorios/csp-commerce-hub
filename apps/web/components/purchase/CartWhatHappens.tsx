"use client";

import { Info } from "lucide-react";
import { useTranslations } from "next-intl";
import { isPercentLine } from "../../lib/managedServices";
import type { Order } from "../../lib/types";
import { NewLicensesWindow } from "./PurchaseWindow";
import styles from "./CartWhatHappens.module.css";

/**
 * CSPHUB-UI-13: «Qué pasará» in the cart, before submitting: the charge (from the purchase in Microsoft), the 6-day
 * (144 h) window to reduce new licenses (same wording as the subscription panel) and whether the partner must approve it.
 */
export function CartWhatHappens({ order, direct, isAdmin }: { order: Order; direct: boolean; isAdmin: boolean }) {
  const t = useTranslations("cart.whatHappens");
  const adds = order.lines.some((l) => !isPercentLine(l) && (l.kind === "NewSubscription" || (l.kind === "QuantityChange" && l.quantity > (l.previousQuantity ?? 0))));
  const managed = order.lines.some(isPercentLine);
  return (
    <section className={styles.box} aria-labelledby="cart-what-happens" data-testid="cart-what-happens">
      <h3 id="cart-what-happens" className={styles.title}><Info size={16} aria-hidden="true" /> {t("title")}</h3>
      <ul className={styles.list}>
        <li>{t("charge")}{managed && ` ${t("managed")}`}</li>
        {adds && <li><NewLicensesWindow /></li>}
        <li>{direct ? t("direct") : isAdmin ? t("approvalPartner") : t("approval")}</li>
      </ul>
    </section>
  );
}
