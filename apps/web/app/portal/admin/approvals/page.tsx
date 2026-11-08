"use client";

import { useTranslations } from "next-intl";
import { useFormat } from "../../../../lib/i18n";
import { OrderActions } from "../../../../components/OrderActions";
import { isPartnerManager } from "../../../../lib/permissions";
import { useSession } from "../../../../lib/session";
import { useLoader } from "../../../../lib/useLoader";

export default function ApprovalsPage() {
  const { api, me } = useSession();
  const queue = useLoader(isPartnerManager(me) ? () => api.partnerQueue() : null, [api]);
  const t = useTranslations("approvals");
  const common = useTranslations("common");
  const format = useFormat();

  if (!isPartnerManager(me)) return <p className="alert" role="alert">{common("partnerOnly")}</p>;

  return (
    <>
      <h1>{t("title")}</h1>
      <p className="muted">{t("lead")}</p>
      {queue.error && <p className="alert" role="alert">{queue.error}</p>}
      {queue.loading && <p className="muted" role="status">{common("loading")}</p>}
      {queue.data?.length === 0 && <p className="muted">{t("empty")}</p>}
      {queue.data?.map((o) => (
        <article key={o.id} className="card mb-4">
          <h2 className="mt-0">{o.number}</h2>
          <p>
            {t("summary", { date: format.date(o.submittedAt), lines: o.lines.length, total: format.usd(o.totalUsd) })}{o.localCurrency && ` · ${format.local(o.totalLocal, o.localCurrency)}`}
          </p>
          <OrderActions api={api} me={me} order={o} onChange={() => queue.reload()} />
        </article>
      ))}
    </>
  );
}
