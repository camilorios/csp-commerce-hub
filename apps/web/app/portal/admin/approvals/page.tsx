"use client";

import { useTranslations } from "next-intl";
import { useFormat, useLabels } from "../../../../lib/i18n";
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
  const labels = useLabels();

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
          {/* QTY-GUARD-01: what each line does, so a cancellation is never approved as part of an anonymous "N líneas". */}
          <ul className="plain" aria-label={t("linesLabel", { number: o.number })}>
            {o.lines.map((l) => (
              <li key={l.id}>
                <strong>{l.itemName ?? l.sku}</strong> · {labels.lineKind(l.kind)}
                {l.kind === "QuantityChange" && ` · ${t("quantityDetail", { from: l.previousQuantity ?? 0, to: l.quantity })}`}
                {l.kind === "NewSubscription" && ` · ${t("newDetail", { quantity: l.quantity })}`}
              </li>
            ))}
          </ul>
          {o.lines.some((l) => l.kind === "Cancellation") && (
            <p className="alert" role="note">{t("cancellationWarning", {
              items: o.lines.filter((l) => l.kind === "Cancellation").map((l) => l.itemName ?? l.sku).join(", "),
            })}</p>
          )}
          <OrderActions api={api} me={me} order={o} onChange={() => queue.reload()} />
        </article>
      ))}
    </>
  );
}
