import { useTranslations } from "next-intl";
import { useFormat } from "../lib/i18n";
import type { LicenseActionNotification } from "../lib/types";

const reasons = ["email-disabled", "no-global-admins", "recipients-not-allowlisted", "send-failed"] as const;
type Reason = (typeof reasons)[number];
const isReason = (code: string | null | undefined): code is Reason => !!code && (reasons as readonly string[]).includes(code);
// The DTO reuses the change log's action enum; only these four are ever notified (the table never holds the others).
const licenseActions = ["Purchase", "Increase", "Decrease", "Cancellation"] as const;
type LicenseAction = (typeof licenseActions)[number];
const isLicenseAction = (action: string): action is LicenseAction => (licenseActions as readonly string[]).includes(action);

/**
 * NOTIFY-EMAIL-01 (partner console): the email each license action of the order sent to the customer's Global
 * Administrators: sent (to how many), failed, skipped and why, or still pending. Shown under the order's timeline;
 * nothing when the order has no applied license action.
 */
export function LicenseNotifications({ items }: { items: LicenseActionNotification[] | null | undefined }) {
  const t = useTranslations("licenseNotifications");
  const format = useFormat();
  if (!items || items.length === 0) return null;

  function detail(n: LicenseActionNotification): string {
    switch (n.status) {
      case "Sent": return t("sentTo", { count: n.recipientCount });
      case "Skipped": return isReason(n.reasonCode) ? t(`reason.${n.reasonCode}`) : t("skipped");
      case "Failed": return t("failed", { attempts: n.attempts, error: n.lastError ?? "" });
      default: return n.attempts > 0 ? t("retrying", { attempts: n.attempts, error: n.lastError ?? "" }) : t("pending");
    }
  }

  return (
    <section className="card" aria-labelledby="license-notifications-title">
      <h2 id="license-notifications-title">{t("title")}</h2>
      <p className="muted small">{t("hint")}</p>
      <ul>
        {items.map((n) => (
          <li key={n.id}>
            <strong>{isLicenseAction(n.action) ? t(`action.${n.action}`) : n.action}</strong>
            {n.productName && <> · {n.productName}</>}
            {" · "}
            <span>{t(`status.${n.status}`)}</span>
            {n.processedAt && <span className="muted small"> · {format.dateTime(n.processedAt)}</span>}
            <p className="small">{detail(n)}</p>
          </li>
        ))}
      </ul>
    </section>
  );
}
