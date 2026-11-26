"use client";

import { useQuery } from "@tanstack/react-query";
import { CheckCircle2 } from "lucide-react";
import { useTranslations } from "next-intl";
import Link from "next/link";
import { useEffect, useId, useRef, useState } from "react";
import { CartSummary } from "../CartSummary";
import { NewLicensesWindow } from "../purchase/PurchaseWindow";
import { Callout } from "../ui/Callout";
import { QuantityInput } from "../ui/QuantityInput";
import { Stepper, stepStates } from "../ui/Stepper";
import { SummaryAside } from "../ui/SummaryAside";
import { useErrorMessage, useFormat, useLabels } from "../../lib/i18n";
import { isPercentLine, percentText } from "../../lib/managedServices";
import { blockedReason, type BlockedReason, cyclesOf, defaultTerm, emptySelection, lineEstimate, saleSteps, sellableGroups, termsOf, type SaleSelection, type SaleStep } from "../../lib/newSale";
import { isPartnerManager, roleIn } from "../../lib/permissions";
import { queryKeys, useCartCache } from "../../lib/queries";
import { useSession } from "../../lib/session";
import { billingFrequency, termLines } from "../../lib/subscriptions";
import type { CatalogItem, Order } from "../../lib/types";
import styles from "./NewSaleWizard.module.css";

/** Products listed at once in the product step; the search narrows the rest. */
const MAX_PRODUCTS = 40;

/** Typed message key for each reason the wizard cannot move on (keeps `t()` checked by tsc). */
const blockedKey = {
  customer: "blocked.customer",
  product: "blocked.product",
  term: "blocked.term",
  cycle: "blocked.cycle",
  quantity: "blocked.quantity",
  quantityRange: "blocked.quantityRange",
  catalog: "blocked.catalog",
} as const satisfies Record<BlockedReason | "catalog", string>;

/**
 * CSPHUB-UI Fase 2 · Nueva venta: the console's purchase wizard (cliente → producto y plan → cantidad y frecuencia de cobro
 * → revisión y confirmación) with a summary aside. It only composes the endpoints the cart already uses (catalog, draft,
 * add line, submit with the purchase terms): the API keeps its rules, so only customers where the signed-in user is a
 * member can be chosen (the partner reviews orders but does not buy on a customer's behalf; MARKETPLACE.md).
 */
export function NewSaleWizard() {
  const { api, me } = useSession();
  const t = useTranslations("newSale");
  const cartT = useTranslations("cart");
  const lineNames = useTranslations("managed.line");
  const format = useFormat();
  const labels = useLabels();
  const errorMessage = useErrorMessage();
  const cart = useCartCache();
  const ids = { heading: useId(), reason: useId(), summary: useId(), accept: useId() };
  const headingRef = useRef<HTMLHeadingElement>(null);
  const moved = useRef(false);

  const [step, setStep] = useState<SaleStep>("customer");
  const [sel, setSel] = useState<SaleSelection>(emptySelection);
  const [customerQuery, setCustomerQuery] = useState("");
  const [productQuery, setProductQuery] = useState("");
  const [order, setOrder] = useState<Order | null>(null);
  // The line this wizard added (or the quantity it raised), so «Atrás» from the review leaves the cart as it was.
  const [added, setAdded] = useState<{ lineId: string; previousQuantity: number | null } | null>(null);
  const [accepted, setAccepted] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [sent, setSent] = useState<Order | null>(null);

  const catalog = useQuery({
    queryKey: queryKeys.catalog(sel.organizationId ?? ""),
    queryFn: () => api.allCatalog(sel.organizationId!),
    enabled: !!sel.organizationId && step !== "customer",
    staleTime: 60_000,
  });

  // Focus the step's heading after moving between steps, so keyboard and screen reader users land on the new content.
  useEffect(() => {
    if (moved.current) headingRef.current?.focus();
  }, [step, sent]);

  const customers = me.organizations;
  const customer = customers.find((c) => c.id === sel.organizationId) ?? null;
  const groups = sellableGroups(catalog.data ?? []);
  const group = groups.find((g) => g.key === sel.productKey) ?? null;
  const item: CatalogItem | null = group?.variants.find((v) => v.id === sel.itemId) ?? null;
  const percent = item?.pricingModel === "PercentOfStatement";
  const reason: BlockedReason | "catalog" | null = step === "product" && (catalog.isLoading || catalog.isError) ? "catalog" : blockedReason(step, sel, item);
  const states = stepStates(saleSteps, (k) => sent != null || saleSteps.indexOf(k) < saleSteps.indexOf(step));

  function goTo(next: SaleStep) {
    moved.current = true;
    setError(null);
    setStep(next);
  }

  function chooseCustomer(id: string) {
    setSel(id === sel.organizationId ? sel : { ...emptySelection, organizationId: id });
  }

  function chooseProduct(key: string) {
    const g = groups.find((x) => x.key === key)!;
    setSel({ ...sel, productKey: key, term: defaultTerm(g), itemId: null, quantity: null });
  }

  function chooseTerm(term: string) {
    setSel({ ...sel, term, itemId: null });
  }

  function toQuantity() {
    if (!group || sel.term == null) return;
    const options = cyclesOf(group, sel.term);
    const keep = options.find((o) => o.id === sel.itemId) ?? options[0];
    setSel({ ...sel, itemId: keep.id, quantity: sel.quantity ?? keep.minQuantity });
    goTo("quantity");
  }

  async function toReview() {
    if (!item || !sel.organizationId) return;
    setBusy(true);
    setError(null);
    try {
      const draft = await api.myDraft(sel.organizationId);
      const before = new Map(draft.lines.map((l) => [l.id, l.quantity]));
      const quantity = percent ? 1 : sel.quantity!;
      const updated = await api.addItem(draft, item.id, quantity);
      const line = updated.lines.find((l) => !before.has(l.id)) ?? updated.lines.find((l) => l.catalogItemId === item.id) ?? null;
      setAdded(line ? { lineId: line.id, previousQuantity: before.get(line.id) ?? null } : null);
      setOrder(updated);
      setAccepted(false);
      cart.set(updated);
      goTo("review");
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  async function backFromReview() {
    if (order && added) {
      setBusy(true);
      try {
        const restored = added.previousQuantity == null
          ? await api.removeLine(order, added.lineId)
          : await api.updateLineQuantity(order, added.lineId, added.previousQuantity);
        cart.set(restored);
      } catch {
        // The line stays in the customer's cart; the cart page shows it and it can be removed there.
        void cart.invalidate();
      } finally {
        setBusy(false);
      }
    }
    setOrder(null);
    setAdded(null);
    goTo("quantity");
  }

  async function submit() {
    if (!order) return;
    setBusy(true);
    setError(null);
    try {
      // The ticked box is the explicit acceptance the API records with the user and time (CART-TERMS-01).
      const result = await api.submit(order, termLines(order).length > 0);
      cart.set(result);
      moved.current = true;
      setSent(result);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  }

  function restart() {
    moved.current = true;
    setSel(emptySelection);
    setOrder(null);
    setAdded(null);
    setSent(null);
    setAccepted(false);
    setError(null);
    setStep("customer");
  }

  const stepLabel = (k: SaleStep) => t(`steps.${k}`);
  const termName = (term: string) => (term ? labels.term(term) : labels.commitment(null));
  const frequencyName = (i: CatalogItem) => cartT("frequency", { frequency: billingFrequency(i.termDuration, i.billingCycle) });
  const unitPrice = (i: CatalogItem) => (i.pricingModel === "PercentOfStatement"
    ? t("percentPrice", { percent: percentText(i.percentOfStatement ?? 0) })
    : i.price ? `${format.usd(i.price.unitPriceUsd)} ${labels.priceUnit(i)}` : "—");
  const estimate = lineEstimate(item, sel.quantity);

  const summaryRows = [
    { label: t("summary.customer"), value: customer?.name ?? "—" },
    { label: t("summary.product"), value: group?.primary.name ?? "—" },
    { label: t("summary.plan"), value: sel.term != null && group ? termName(sel.term) : "—" },
    { label: t("summary.frequency"), value: item ? frequencyName(item) : "—" },
    { label: t("summary.quantity"), value: item && !percent && sel.quantity != null ? format.number(sel.quantity) : "—" },
    { label: t("summary.unitPrice"), value: item ? unitPrice(item) : "—" },
  ];

  if (sent) {
    return (
      <div className={styles.layout}>
        <Stepper label={t("stepperLabel")} steps={saleSteps.map((k) => ({ key: k, label: stepLabel(k), state: "done" as const }))} />
        <section className={styles.panel} aria-labelledby={ids.heading} role="status">
          <h2 id={ids.heading} ref={headingRef} tabIndex={-1} className={styles.heading}>
            <CheckCircle2 size={20} aria-hidden="true" className={styles.okIcon} /> {t("sentTitle", { number: sent.number })}
          </h2>
          <p>{sent.status === "PendingPartnerReview" ? t("sentPartnerReview") : sent.status === "PendingCustomerApproval" ? t("sentCustomerApproval") : t("sentOther")}</p>
          <div className={styles.actions}>
            {isPartnerManager(me) && sent.status === "PendingPartnerReview" && <Link className="button primary" href="/portal/admin/approvals">{t("toApprovals")}</Link>}
            <button type="button" onClick={restart}>{t("another")}</button>
          </div>
        </section>
      </div>
    );
  }

  const filteredCustomers = customers.filter((c) => c.name.toLowerCase().includes(customerQuery.trim().toLowerCase()));
  const filteredGroups = groups.filter((g) => g.primary.name.toLowerCase().includes(productQuery.trim().toLowerCase()));

  return (
    <div className={styles.layout}>
      <Stepper label={t("stepperLabel")} steps={saleSteps.map((k) => ({ key: k, label: stepLabel(k), state: states[k] }))} />
      <div className={styles.grid}>
        <section className={styles.panel} aria-labelledby={ids.heading} data-testid={`new-sale-step-${step}`}>
          <h2 id={ids.heading} ref={headingRef} tabIndex={-1} className={styles.heading}>
            {t("stepTitle", { n: saleSteps.indexOf(step) + 1, total: saleSteps.length, name: stepLabel(step) })}
          </h2>

          {step === "customer" && (
            customers.length === 0 ? (
              <Callout tone="warn" title={t("noCustomersTitle")}
                action={isPartnerManager(me) ? <Link href="/portal/admin/organizations">{t("noCustomersAction")}</Link> : undefined}>
                {t("noCustomersText")}
              </Callout>
            ) : (
              <>
                <p className={styles.lead}>{t("customerLead")}</p>
                {customers.length > 5 && (
                  <label className={styles.search}>
                    <span>{t("customerSearch")}</span>
                    <input type="search" value={customerQuery} onChange={(e) => setCustomerQuery(e.target.value)} placeholder={t("customerSearchPlaceholder")} />
                  </label>
                )}
                <fieldset className={styles.options}>
                  <legend className="sr-only">{t("steps.customer")}</legend>
                  {filteredCustomers.map((c) => (
                    <label key={c.id} className={styles.option}>
                      <input type="radio" name="sale-customer" value={c.id} checked={sel.organizationId === c.id} onChange={() => chooseCustomer(c.id)} />
                      <span className={styles.optionText}>
                        <span className={styles.optionTitle}>{c.name}</span>
                        <span className="muted small">{labels.role(c.role)}</span>
                      </span>
                    </label>
                  ))}
                  {filteredCustomers.length === 0 && <p className="muted">{t("noMatch")}</p>}
                </fieldset>
                <Callout tone="info">{t("customerRule")}</Callout>
              </>
            )
          )}

          {step === "product" && (
            <>
              {catalog.isLoading && (
                <div role="status" aria-label={t("loadingCatalog")}>
                  <div className={`skeleton ${styles.skeletonRow}`} /><div className={`skeleton ${styles.skeletonRow}`} /><div className={`skeleton ${styles.skeletonRow}`} />
                </div>
              )}
              {catalog.isError && (
                <Callout tone="err" title={t("catalogError")} action={<button type="button" onClick={() => void catalog.refetch()}>{t("retry")}</button>}>
                  {errorMessage(catalog.error)}
                </Callout>
              )}
              {catalog.data && groups.length === 0 && <Callout tone="warn" title={t("emptyCatalogTitle")}>{t("emptyCatalogText")}</Callout>}
              {catalog.data && groups.length > 0 && (
                <>
                  <label className={styles.search}>
                    <span>{t("productSearch")}</span>
                    <input type="search" value={productQuery} onChange={(e) => setProductQuery(e.target.value)} placeholder={t("productSearchPlaceholder")} />
                  </label>
                  <fieldset className={`${styles.options} ${styles.scroll}`}>
                    <legend className="sr-only">{t("productLegend")}</legend>
                    {filteredGroups.slice(0, MAX_PRODUCTS).map((g) => (
                      <label key={g.key} className={styles.option}>
                        <input type="radio" name="sale-product" value={g.key} checked={sel.productKey === g.key} onChange={() => chooseProduct(g.key)} />
                        <span className={styles.optionText}>
                          <span className={styles.optionTitle}>{g.primary.name}</span>
                          <span className="muted small">{t("fromPrice", { price: unitPrice(g.primary), options: g.variants.length })}</span>
                        </span>
                      </label>
                    ))}
                    {filteredGroups.length === 0 && <p className="muted">{t("noMatch")}</p>}
                    {filteredGroups.length > MAX_PRODUCTS && <p className="muted small">{t("moreProducts", { count: filteredGroups.length - MAX_PRODUCTS })}</p>}
                  </fieldset>
                  {group && (
                    <fieldset className={styles.options}>
                      <legend className={styles.legend}>{t("planLegend")}</legend>
                      <div className={styles.chips}>
                        {termsOf(group).map((term) => (
                          <label key={term || "none"} className={styles.chip}>
                            <input type="radio" name="sale-term" value={term} checked={sel.term === term} onChange={() => chooseTerm(term)} />
                            <span>{termName(term)}</span>
                          </label>
                        ))}
                      </div>
                    </fieldset>
                  )}
                  <Callout tone="info" title={t("availabilityTitle")}>{t("availabilityText")}</Callout>
                </>
              )}
            </>
          )}

          {step === "quantity" && group && sel.term != null && (
            <>
              <fieldset className={styles.options}>
                <legend className={styles.legend}>{t("frequencyLegend")}</legend>
                {cyclesOf(group, sel.term).map((v) => (
                  <label key={v.id} className={styles.option}>
                    <input type="radio" name="sale-cycle" value={v.id} checked={sel.itemId === v.id}
                      onChange={() => setSel({ ...sel, itemId: v.id, quantity: Math.min(Math.max(sel.quantity ?? v.minQuantity, v.minQuantity), v.maxQuantity) })} />
                    <span className={styles.optionText}>
                      <span className={styles.optionTitle}>{frequencyName(v)}</span>
                      <span className="muted small">{unitPrice(v)}</span>
                    </span>
                  </label>
                ))}
              </fieldset>
              {item && !percent && (
                <div className={styles.quantity}>
                  {/* Visible caption; the input keeps its own accessible name (aria-label of QuantityInput). */}
                  <span className={styles.quantityLabel} aria-hidden="true">{t("quantityLabel")}</span>
                  <QuantityInput key={item.id} value={sel.quantity ?? item.minQuantity} min={item.minQuantity} max={item.maxQuantity} label={t("quantityLabel")}
                    onChange={(q) => setSel({ ...sel, quantity: q })} />
                  <p className="muted small">{t("quantityRange", { min: item.minQuantity, max: item.maxQuantity })}</p>
                </div>
              )}
              {percent && <Callout tone="info">{t("percentNote")}</Callout>}
              {item?.termDuration && item.termDuration !== "P1M" && <Callout tone="warn" title={t("commitmentTitle")}>{labels.commitment(item.termDuration)}</Callout>}
            </>
          )}

          {step === "review" && order && (
            <>
              <p className={styles.lead}>{t("reviewLead", { customer: customer?.name ?? "", number: order.number })}</p>
              <div className="table-wrap" tabIndex={0} role="region" aria-label={t("linesCaption")}>
                <table className={styles.lines}>
                  <caption className="sr-only">{t("linesCaption")}</caption>
                  <thead>
                    <tr>
                      <th scope="col">{cartT("colProduct")}</th>
                      <th scope="col" className={styles.num}>{cartT("colLicenses")}</th>
                      <th scope="col">{t("colFrequency")}</th>
                      <th scope="col" className={styles.num}>{cartT("colCharge")}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {order.lines.map((l) => (
                      <tr key={l.id} data-new={l.id === added?.lineId ? "true" : undefined}>
                        <th scope="row">
                          {isPercentLine(l) ? cartT("managedName", { line: lineNames(l.serviceLine ?? "Microsoft365"), name: l.itemName ?? cartT("product") }) : l.itemName ?? cartT("product")}
                          <span className="muted small"> · {l.id === added?.lineId ? t("thisSale") : labels.lineKind(l.kind)}</span>
                        </th>
                        <td className={styles.num}>{isPercentLine(l) ? "—" : l.quantity}</td>
                        <td>{cartT("frequency", { frequency: billingFrequency(l.termDuration, l.billingCycle) })}</td>
                        <td className={styles.num}>{isPercentLine(l) ? cartT("managedAmount", { percent: percentText(l.percentOfStatement!) }) : format.usd(l.lineTotalUsd)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              {order.lines.length > 1 && <Callout tone="info">{t("otherLines", { count: order.lines.length - 1 })}</Callout>}
              <Callout tone="warn" title={cartT("graceTitle")}>
                <p className="mt-0">{cartT("graceText")}</p>
                <p className={styles.flush}><NewLicensesWindow /></p>
              </Callout>
              <Callout tone="info" title={t("approvalTitle")}>
                {roleIn(me, order.organizationId) === "CustomerAdmin" ? t("approvalPartner") : t("approvalCustomer")}
              </Callout>
              <label className={styles.accept} htmlFor={ids.accept}>
                <input id={ids.accept} type="checkbox" checked={accepted} onChange={(e) => setAccepted(e.target.checked)} />
                <span>{termLines(order).length > 0 ? cartT("acceptPurchaseTerms") : cartT("acceptTerms")}</span>
              </label>
            </>
          )}

          {error && <Callout tone="err" title={t("errorTitle")}>{error}</Callout>}

          <div className={styles.nav}>
            {step !== "customer" && (
              <button type="button" disabled={busy} onClick={() => (step === "review" ? void backFromReview() : goTo(saleSteps[saleSteps.indexOf(step) - 1]))}>
                {t("back")}
              </button>
            )}
            {step === "review" ? (
              <button type="button" className="primary" disabled={busy || !accepted || !order} aria-describedby={!accepted ? ids.reason : undefined}
                onClick={() => void submit()}>
                {busy ? t("sending") : t("submit")}
              </button>
            ) : (
              <button type="button" className="primary" disabled={busy || reason != null || (step === "customer" && customers.length === 0)}
                aria-describedby={reason ? ids.reason : undefined}
                onClick={() => (step === "customer" ? goTo("product") : step === "product" ? toQuantity() : void toReview())}>
                {busy ? t("adding") : step === "quantity" ? t("toReview") : t("continue")}
              </button>
            )}
          </div>
          {step === "review" && !accepted && <p id={ids.reason} className="muted small">{t("blocked.accept")}</p>}
          {step !== "review" && reason && customers.length > 0 && <p id={ids.reason} className="muted small">{t(blockedKey[reason])}</p>}
        </section>

        <SummaryAside title={t("summary.title")} labelId={ids.summary} rows={summaryRows}
          total={step === "review" ? undefined : { label: t("summary.estimate"), value: estimate == null ? "—" : `${format.usd(estimate)} ${labels.perPeriod(item?.billingCycle ?? null)}` }}>
          {step === "review" && order && (
            <>
              <h3 className={styles.subTitle}>{t("summary.orderTotal")}</h3>
              <CartSummary order={order} />
            </>
          )}
          <p className={`muted small ${styles.flush}`}>{t("summary.note")}</p>
        </SummaryAside>
      </div>
    </div>
  );
}
