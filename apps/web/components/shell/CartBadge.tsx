"use client";

import { ShoppingCart } from "lucide-react";
import Link from "next/link";
import { useTranslations } from "next-intl";
import { useCartCount } from "../../lib/queries";

export function CartBadge({ className }: { className?: string } = {}) {
  const count = useCartCount();
  const t = useTranslations("shell");
  return (
    // The accessible name starts with the visible text ("Carrito 2") and the rest is visually hidden, so voice control
    // users can say what they see (WCAG 2.5.3, axe label-content-name-mismatch, Diagnóstico 4.6).
    <Link href="/portal/cart" className={`cart-link${className ? ` ${className}` : ""}`}>
      <ShoppingCart size={20} aria-hidden="true" />
      <span className="cart-text">{t("cart")}</span>{" "}
      {count > 0 && <span className="count">{count}</span>}{" "}
      <span className="sr-only">{t("cartState", { count })}</span>
    </Link>
  );
}

