"use client";

import { useTranslations } from "next-intl";
import Link from "next/link";
import { StatusBadge } from "../../../components/StatusBadge";
import { useFormat } from "../../../lib/i18n";
import { useSession } from "../../../lib/session";
import { useLoader } from "../../../lib/useLoader";

export default function OrdersPage() {
  const { api, organizationId } = useSession();
  const orders = useLoader(organizationId ? () => api.orders(organizationId) : null, [api, organizationId]);
  const t = useTranslations("orders");
  const common = useTranslations("common");
  const format = useFormat();

  if (!organizationId) return <p className="alert" role="alert">{common("selectOrganization")}</p>;
  const showLocal = orders.data?.some((o) => o.localCurrency) ?? false;

  return (
    <>
      <h1>{t("title")}</h1>
      {orders.error && <p className="alert" role="alert">{orders.error}</p>}
      {orders.loading && <p className="muted" role="status">{t("loading")}</p>}
      {orders.data?.length === 0 && <p className="muted">{t.rich("empty", { link: (chunks) => <Link href="/portal/catalog">{chunks}</Link> })}</p>}
      {orders.data && orders.data.length > 0 && (
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th scope="col">{t("order")}</th>
                <th scope="col">{t("status")}</th>
                <th scope="col">{t("created")}</th>
                <th scope="col" className="num">{t("lines")}</th>
                <th scope="col" className="num">{t("totalUsd")}</th>
                {showLocal && <th scope="col" className="num">{t("totalLocal")}</th>}
              </tr>
            </thead>
            <tbody>
              {orders.data.map((o) => (
                <tr key={o.id}>
                  <td><Link href={`/portal/orders/${o.id}`}>{o.number}</Link></td>
                  <td><StatusBadge status={o.status} /></td>
                  <td>{format.date(o.createdAt)}</td>
                  <td className="num">{o.lines.length}</td>
                  <td className="num">{format.usd(o.totalUsd)}</td>
                  {showLocal && <td className="num">{format.local(o.totalLocal, o.localCurrency)}</td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
