"use client";

import { useNow, useTimeZone, useTranslations } from "next-intl";
import { useFormat } from "../../lib/i18n";
import { PORTAL_WINDOW_HOURS } from "../../lib/subscriptions";

const HOUR_MS = 3_600_000;

/**
 * Closing date of the NCE reduction window as the portal applies it: the purchase in Microsoft + the portal's window
 * (6 days, 144 h by default; the API sends its configured `cancellationWindowHours`). The UI only shows this date, the
 * one that decides whether the portal accepts a reduction (decision of 2026-11-24: 6 days everywhere in the UI).
 */
export function purchaseWindowDates(purchasedAt: Date, portalHours = PORTAL_WINDOW_HOURS) {
  return { portal: new Date(purchasedAt.getTime() + portalHours * HOUR_MS) };
}

/**
 * CSPHUB-UI-08 / CSPHUB-UI-13: one wording of the window for new licenses, in the subscription panel and in the cart.
 * The date goes with the portal's time zone (America/Guatemala by default). `portalUntil` is the portal's own closing
 * date when it is known (an open window); otherwise it is counted from now, as if Microsoft bought it today.
 */
export function NewLicensesWindow({ portalUntil, portalHours }: { portalUntil?: Date | null; portalHours?: number }) {
  const t = useTranslations("purchaseWindow");
  const format = useFormat();
  const zone = useTimeZone() ?? "America/Guatemala";
  const now = useNow();
  const known = portalUntil ?? null;
  const portal = known ?? purchaseWindowDates(now, portalHours).portal;
  return <>{t(known ? "newLicenses" : "newLicensesIfToday", { portal: format.dateTime(portal), zone })}</>;
}
