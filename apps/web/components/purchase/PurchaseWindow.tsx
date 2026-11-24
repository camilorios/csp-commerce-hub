"use client";

import { useNow, useTimeZone, useTranslations } from "next-intl";
import { useFormat } from "../../lib/i18n";

const HOUR_MS = 3_600_000;
/** Microsoft allows reducing new licenses for 7 days after the purchase; the portal closes 24 h earlier (144 h). */
export const MICROSOFT_WINDOW_HOURS = 168;
export const PORTAL_WINDOW_HOURS = 144;

/** The two closing dates of the NCE reduction window: Microsoft's (7 days) and the portal's (a day earlier). */
export function purchaseWindowDates(purchasedAt: Date, portalHours = PORTAL_WINDOW_HOURS) {
  return {
    portal: new Date(purchasedAt.getTime() + portalHours * HOUR_MS),
    microsoft: new Date(purchasedAt.getTime() + (portalHours + 24) * HOUR_MS),
  };
}

/**
 * CSPHUB-UI-08 / CSPHUB-UI-13: one wording of the window for new licenses, in the subscription panel and in the cart.
 * Both dates go with the portal's time zone (America/Guatemala by default). `portalUntil` is the portal's own closing
 * date when it is known (an open window); otherwise both are counted from now, as if Microsoft bought it today.
 */
export function NewLicensesWindow({ portalUntil, portalHours }: { portalUntil?: Date | null; portalHours?: number }) {
  const t = useTranslations("purchaseWindow");
  const format = useFormat();
  const zone = useTimeZone() ?? "America/Guatemala";
  const now = useNow();
  const known = portalUntil ?? null;
  const dates = known
    ? { portal: known, microsoft: new Date(known.getTime() + 24 * HOUR_MS) }
    : purchaseWindowDates(now, portalHours);
  return <>{t(known ? "newLicenses" : "newLicensesIfToday", { microsoft: format.dateTime(dates.microsoft), portal: format.dateTime(dates.portal), zone })}</>;
}
