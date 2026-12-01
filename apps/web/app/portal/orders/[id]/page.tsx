"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { OrderTimeline } from "../../../../components/OrderTimeline";
import { useParams } from "next/navigation";
import { useState } from "react";
import { OrderActions } from "../../../../components/OrderActions";
import { LicenseNotifications } from "../../../../components/LicenseNotifications";
import { ProvisioningPanel } from "../../../../components/ProvisioningPanel";
import { StatusBadge } from "../../../../components/ui/StatusBadge";
import { PageHeader } from "../../../../components/ui/PageHeader";
import { useErrorMessage, useFormat, useLabels } from "../../../../lib/i18n";
import { availableActions, canRetryProvisioning } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import { isPercentLine, percentText } from "../../../../lib/managedServices";
import type { Order } from "../../../../lib/types";
import { useLoader } from "../../../../lib/useLoader";

export default function OrderDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { api, me, organizationId } = useSession();
  const loaded = useLoader(organizationId ? () => api.order(organizationId, id) : null, [api, organizationId, id]);
  // Local copy after an action; otherwise the loaded order.
  const [updated, setOrder] = useState<Order | null>(null);
  const [error, setError] = useState<string | null>(null);
  const order = updated?.id === id ? updated : loaded.data;
  const status = order?.status;
  const readiness = useLoader(
    order && (status === "Approved" || status === "Provisioning" || status === "ProvisioningFailed") ? () => api.provisioningReadiness(order) : null,
    [api, order?.id, status],
  );
  const partner = (me?.partnerRoles.length ?? 0) > 0;
  // NOTIFY-EMAIL-01: partner staff see, under the timeline, whether each license action was emailed to the Global Administrators.
  const notifications = useLoader(
    partner && order && (status === "Provisioning" || status === "Provisioned" || status === "ProvisioningFailed") ? () => api.licenseNotifications(order) : null,
    [api, order?.id, status, partner],
  );
  const t = useTranslations("orders");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();

  if (loaded.error) return <p className="alert" role="alert">{loaded.error}</p>;
  if (!order) return <p className="muted" role="status">{t("loadingOne")}</p>;

  const editable = availableActions(order, me).includes("edit");

  async function remove(lineId: string) {
    setError(null);
    try {
      setOrder(await api.removeLine(order!, lineId));
    } catch (e) {
      setError(errorMessage(e));
    }
  }

  return (
    <>
      <PageHeader crumbs={[{ label: t("title"), href: "/portal/orders" }, { label: order.number }]} title={t("orderNumber", { number: order.number })}
        context={<p><StatusBadge status={order.status} /> · {t("lines")}: {order.lines.length} · {format.usd(order.totalUsd)}</p>} />
      <OrderTimeline order={order} readiness={readiness.data} partner={partner} canRetry={canRetryProvisioning(order, me)} />
      {partner && <LicenseNotifications items={notifications.data} />}
      <dl className="grid">
        <div className="card"><dt className="muted">{t("created")}</dt><dd>{format.date(order.createdAt)}</dd></div>
        <div className="card"><dt className="muted">{t("submitted")}</dt><dd>{format.date(order.submittedAt)}</dd></div>
        <div className="card"><dt className="muted">{t("totalUsd")}</dt><dd>{format.usd(order.totalUsd)}</dd></div>
        {order.localCurrency && (
          <div className="card">
            <dt className="muted">{t("totalIn", { currency: order.localCurrency })}</dt>
            <dd>{format.local(order.totalLocal, order.localCurrency)}<div className="muted">{t("exchangeRate", { rate: order.exchangeRateUsed ?? "", date: order.exchangeRateDate ?? "" })}</div></dd>
          </div>
        )}
      </dl>
      {order.rejectionReason && <p className="alert">{t("rejectionReason", { reason: order.rejectionReason })}</p>}
      {order.purchaseTermsAcceptedAt && <p className="muted small">{t("termsAccepted", { date: format.dateTime(order.purchaseTermsAcceptedAt) })}</p>}

      <h2>{t("lines")}</h2>
      {order.lines.length === 0 ? (
        <p className="muted">{t.rich("emptyOrder", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</p>
      ) : (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("product")}</th>
                <th scope="col">{t("type")}</th>
                <th scope="col" className="num">{t("quantity")}</th>
                <th scope="col" className="num">{t("unitPrice")}</th>
                <th scope="col" className="num">{t("total")}</th>
                {editable && <th scope="col"><span className="sr-only">{t("action")}</span></th>}
              </tr>
            </thead>
            <tbody>
              {order.lines.map((l) => (
                <tr key={l.id}>
                  <td>{l.itemName ?? l.catalogItemId}</td>
                  <td>{labels.lineKind(l.kind)}</td>
                  <td className="num">{l.previousQuantity != null ? `${l.previousQuantity} → ${l.quantity}` : l.quantity}</td>
                  {isPercentLine(l) ? (
                    // MANAGED-01: a percentage plan's amount is calculated in the monthly statement of account.
                    <td className="num" colSpan={2}>{t("managedAmount", { percent: percentText(l.percentOfStatement!), line: lineNames(l.percentBase ?? l.serviceLine ?? "Microsoft365") })}</td>
                  ) : (
                    <>
                      <td className="num">{format.usd(l.unitPriceUsd)}</td>
                      <td className="num">{format.usd(l.lineTotalUsd)}</td>
                    </>
                  )}
                  {editable && <td><button onClick={() => remove(l.id)} aria-label={t("removeLineLabel", { name: l.itemName ?? "" })}>{t("remove")}</button></td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {error && <p className="alert" role="alert">{error}</p>}
      <h2>{t("actions")}</h2>
      <OrderActions api={api} me={me} order={order} onChange={setOrder} />
      <ProvisioningPanel api={api} me={me} order={order} automatic={readiness.data?.automatic ?? false} onOrderChange={setOrder} />
    </>
  );
}
