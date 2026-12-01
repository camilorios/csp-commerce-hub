import type {
  ApplyCostsResult, CustomerHome, CustomerPlan, CustomerSupportCase, CustomerSupportCaseDetail, PlanActivities, SupportChat, SupportCase, SupportCaseDetail, SupportCaseStatus, SupportLevel, SupportSettings, BelowCostPrice, CatalogSyncStatus, Refundable, QuoteRequest, QuoteStatus, PriceListOffer, PriceListSummary, CatalogItem, CatalogItemAdmin, Category, CategoryGroup, CustomerPriceRow, PriceQuote, GenerationResult, Me, PartnerInvoice, BillingAutoImportStatus, BillingImportRun, UpdateBillingImportSchedule, ProfitabilityRow, ReconciliationSummary, OpenDifferences, PartnerCenterWriteMode, Statement, LearnCatalogPage, GdapOverview, GdapState, GdapStatus, Member, ManagedPlanEnrollment, ManagedPlanEnrollmentList, PlanTagTask, PlanTagTaskList, OrganizationSummary, SupportDashboard, PartnerCenterProduct, ProductOffer, UpsertCatalogItem, Order, OrderStatus, PagedResult, ProblemDetails, ProvisioningOperation, ProvisioningReadiness, ProvisioningStarted, LicenseActionNotification, Subscription, Renewals, SyncKind, SyncRun, SyncSchedule, SubscriptionSyncStatus, SubscriptionChange, CustomerSubscriptionChange, UpsertUseCase, UseCase, UseCaseAdmin, UseCaseLinkResult, SelfServicePortal, SelfServicePortalOverview, SelfServicePortalState, RelaunchPortalResult,
  LicenseInsightOverview, LicenseInsightRun, LicenseInsightUserPage,
} from "./types";
import type { ServiceLine } from "./managedServices";

export class ApiError extends Error {
  constructor(
    public readonly status: number,
    public readonly problem: ProblemDetails | null,
    public readonly correlationId: string | null,
  ) {
    super(problem?.title ?? `Error ${status}`);
  }
}

/** Key (in messages/*.json, `errors`) of the generic message for an API error status without details. */
/** Provisioning refusal codes (ProblemDetails `code`, PROV-AUTO-01) and their message keys in `errors.provisioning`. */
export const provisioningErrorKeys = {
  "provisioning-write-disabled": "writeDisabled",
  "provisioning-write-dry-run": "writeDryRun",
  "provisioning-partner-center-disabled": "partnerCenterDisabled",
  "provisioning-tenant-not-linked": "tenantNotLinked",
  "provisioning-tenant-not-allowed": "tenantNotAllowed",
  "provisioning-attestation-missing": "attestationMissing",
  "provisioning-auto-off": "autoOff",
  "provisioning-partner-center-error": "partnerCenterError",
  "provisioning-already-running": "alreadyRunning",
  "provisioning-nothing-to-do": "nothingToDo",
  "provisioning-invalid-order-status": "invalidOrderStatus",
  "provisioning-auto-order-too-old": "autoOrderTooOld",
  "provisioning-auto-order-predates-activation": "autoOrderPredatesActivation",
} as const;

export type ProvisioningErrorKey = (typeof provisioningErrorKeys)[keyof typeof provisioningErrorKeys];

/** Order and subscription refusal codes (CART-TERMS-01, SUBS-NEW-01, SUBS-QTY-01) and their message keys in `errors.codes`. */
export const orderErrorKeys = {
  "order-purchase-terms-required": "purchaseTermsRequired",
  "subscription-cancel-window-closed": "cancelWindowClosed",
  "subscription-not-yet-synced": "notYetSynced",
  "subscription-quantity-window-closed": "quantityWindowClosed",
  "subscription-quantity-below-minimum": "quantityBelowMinimum",
  "subscription-quantity-above-maximum": "quantityAboveMaximum",
  "subscription-quantity-unchanged": "quantityUnchanged",
  "subscription-quantity-change-pending": "quantityChangePending",
  "subscription-quantity-not-supported": "quantityNotSupported",
  "subscription-quantity-not-active": "quantityNotActive",
  "subscription-quantity-verification-failed": "quantityVerificationFailed",
  "subscription-quantity-apply-failed": "quantityApplyFailed",
  "subscription-quantity-needs-reconciliation": "quantityNeedsReconciliation",
  "subscription-quantity-rejected": "quantityRejected",
  "subscription-refresh-too-soon": "refreshTooSoon",
  "subscription-refresh-unavailable": "refreshUnavailable",
  // MANAGED-01: one managed-services plan per service line and customer.
  "managed-plan-line-taken-microsoft365": "managedLineTakenMicrosoft365",
  "managed-plan-line-taken-azure": "managedLineTakenAzure",
  // MANAGED-02: the plan's percentage changed in the catalog after it was added to the cart; the cart shows the new one.
  "managed-plan-price-changed": "managedPriceChanged",
} as const;

export type OrderErrorKey = (typeof orderErrorKeys)[keyof typeof orderErrorKeys];

export function orderErrorKey(code: string | null | undefined): OrderErrorKey | null {
  return code && Object.hasOwn(orderErrorKeys, code) ? orderErrorKeys[code as keyof typeof orderErrorKeys] : null;
}

export function provisioningErrorKey(code: string | null | undefined): ProvisioningErrorKey | null {
  return code && Object.hasOwn(provisioningErrorKeys, code) ? provisioningErrorKeys[code as keyof typeof provisioningErrorKeys] : null;
}

export function apiErrorKey(status: number): "sessionExpired" | "forbidden" | "notFound" | "conflict" | "tooManyRequests" | "unexpected" {
  switch (status) {
    case 401: return "sessionExpired";
    case 403: return "forbidden";
    case 404: return "notFound";
    case 409: return "conflict";
    case 429: return "tooManyRequests";
    default: return "unexpected";
  }
}

export type TokenProvider = () => Promise<string>;
type Fetch = typeof fetch;

export function createApi(baseUrl: string, getToken: TokenProvider, fetchImpl: Fetch = fetch) {
  async function send(method: string, path: string, body?: unknown): Promise<Response> {
    const token = await getToken();
    const response = await fetchImpl(`${baseUrl}${path}`, {
      method,
      headers: {
        Authorization: `Bearer ${token}`,
        ...(body === undefined || body instanceof FormData ? {} : { "Content-Type": "application/json" }),
      },
      body: body === undefined ? undefined : body instanceof FormData ? body : JSON.stringify(body),
    });
    if (!response.ok) {
      let problem: ProblemDetails | null = null;
      try {
        problem = (await response.json()) as ProblemDetails;
      } catch {
        // Non-JSON error body.
      }
      throw new ApiError(response.status, problem, response.headers.get("X-Correlation-ID"));
    }
    return response;
  }

  async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
    const response = await send(method, path, body);
    if (response.status === 204) return undefined as T;
    // An empty success body (e.g. a bare 202) is "no content", not a JSON error (PROV-AUTO-01).
    const text = await response.text();
    return (text.trim() === "" ? undefined : JSON.parse(text)) as T;
  }

  const org = (id: string) => `/api/v1/organizations/${encodeURIComponent(id)}`;
  const action = (o: Order, name: string, reason?: string, extra: Record<string, unknown> = {}) =>
    request<Order>("POST", `${org(o.organizationId)}/orders/${o.id}/${name}`, { concurrencyStamp: o.concurrencyStamp, reason, ...extra });

  return {
    me: () => request<Me>("GET", "/api/v1/me"),
    categories: () => request<Category[]>("GET", "/api/v1/marketplace/categories"),
    catalog: (organizationId: string, opts: { search?: string; categoryId?: string; page?: number } = {}) => {
      const q = new URLSearchParams({ organizationId, page: String(opts.page ?? 1), pageSize: "50" });
      if (opts.search) q.set("search", opts.search);
      if (opts.categoryId) q.set("categoryId", opts.categoryId);
      return request<PagedResult<CatalogItem>>("GET", `/api/v1/marketplace/items?${q}`);
    },
    /** Every published item for the organization (pages of 100), for client-side filtering. */
    allCatalog: async (organizationId: string) => {
      const items: CatalogItem[] = [];
      for (let page = 1; page <= 20; page++) {
        const q = new URLSearchParams({ organizationId, page: String(page), pageSize: "100" });
        const result = await request<PagedResult<CatalogItem>>("GET", `/api/v1/marketplace/items?${q}`);
        items.push(...result.items);
        if (items.length >= result.totalCount || result.items.length === 0) break;
      }
      return items;
    },
    orders: (organizationId: string, status?: OrderStatus) =>
      request<Order[]>("GET", `${org(organizationId)}/orders${status ? `?status=${status}` : ""}`),
    order: (organizationId: string, orderId: string) => request<Order>("GET", `${org(organizationId)}/orders/${orderId}`),
    updateLineQuantity: (o: Pick<Order, "id" | "organizationId">, lineId: string, quantity: number) =>
      request<Order>("PATCH", `${org(o.organizationId)}/orders/${o.id}/lines/${lineId}`, { quantity }),
    myDraft: (organizationId: string) => request<Order>("POST", `${org(organizationId)}/orders/draft`),
    addItem: (o: Pick<Order, "id" | "organizationId">, catalogItemId: string, quantity: number) =>
      request<Order>("POST", `${org(o.organizationId)}/orders/${o.id}/lines`, { catalogItemId, quantity }),
    /**
     * SUBS-QTY-01: asks for a new license quantity from "Mis suscripciones". The API submits a one-line order at once
     * (applied in Microsoft when approved); `acceptPurchaseTerms` is required for increases.
     */
    changeSubscriptionQuantity: (organizationId: string, subscriptionId: string, newQuantity: number, acceptPurchaseTerms: boolean) =>
      request<Order>("POST", `${org(organizationId)}/subscriptions/${subscriptionId}/quantity-change`, { newQuantity, acceptPurchaseTerms }),
    /** SYNC-ONLINE-01: cancels a subscription as its own request (applied at once with self-service direct execution). */
    cancelSubscription: (organizationId: string, subscriptionId: string) =>
      request<Order>("POST", `${org(organizationId)}/subscriptions/${subscriptionId}/cancellation`),
    /** SYNC-ONLINE-01: "Actualizar": reads this organization's subscriptions from Microsoft (429 within 2 minutes). */
    refreshSubscriptions: (organizationId: string) => request<SyncRun>("POST", `${org(organizationId)}/subscriptions/refresh`),
    subscriptionSyncStatus: (organizationId: string) => request<SubscriptionSyncStatus>("GET", `${org(organizationId)}/subscriptions/sync-status`),
    subscriptionHistory: (organizationId: string, page = 1) =>
      request<PagedResult<CustomerSubscriptionChange>>("GET", `${org(organizationId)}/subscription-changes?page=${page}&pageSize=10`),
    requestCancellation: (o: Pick<Order, "id" | "organizationId">, subscriptionId: string) =>
      request<Order>("POST", `${org(o.organizationId)}/orders/${o.id}/lines`, { subscriptionId, cancel: true }),
    provision: (o: Order, dryRun: boolean, confirmOrderNumber: string) =>
      request<ProvisioningStarted | undefined>("POST", `${org(o.organizationId)}/orders/${o.id}/provision`, { dryRun, confirmOrderNumber }),
    provisioningReadiness: (o: Pick<Order, "id" | "organizationId">) =>
      request<ProvisioningReadiness>("GET", `${org(o.organizationId)}/orders/${o.id}/provisioning/readiness`),
    /** NOTIFY-EMAIL-01 (partner staff): the license action emails of an order and whether each was sent. */
    licenseNotifications: (o: Pick<Order, "id" | "organizationId">) =>
      request<LicenseActionNotification[]>("GET", `${org(o.organizationId)}/orders/${o.id}/license-notifications`),
    reconcileOperation: (o: Pick<Order, "id" | "organizationId">, operationId: string) =>
      request<ProvisioningOperation>("POST", `${org(o.organizationId)}/orders/${o.id}/provisioning/${operationId}/reconcile`),
    refundable: (organizationId: string, subscriptionId: string) =>
      request<Refundable>("GET", `${org(organizationId)}/subscriptions/${subscriptionId}/refundable`),
    provisioning: (o: Pick<Order, "id" | "organizationId">) =>
      request<ProvisioningOperation[]>("GET", `${org(o.organizationId)}/orders/${o.id}/provisioning`),
    removeLine: (o: Order, lineId: string) => request<Order>("DELETE", `${org(o.organizationId)}/orders/${o.id}/lines/${lineId}`),
    /** `acceptPurchaseTerms`: the customer ticked the purchase conditions (CART-TERMS-01); required for term licenses. */
    submit: (o: Order, acceptPurchaseTerms = false) => action(o, "submit", undefined, { acceptPurchaseTerms }),
    approveAsCustomer: (o: Order) => action(o, "customer-approval"),
    approveAsPartner: (o: Order) => action(o, "partner-approval"),
    reject: (o: Order, reason: string) => action(o, "reject", reason),
    cancel: (o: Order) => action(o, "cancel"),
    subscriptions: (organizationId: string) => request<Subscription[]>("GET", `${org(organizationId)}/subscriptions`),
    /** Partner review queue, oldest first; follow nextCursor for more (the API pages it). */
    partnerQueuePage: (cursor?: string) =>
      request<{ items: Order[]; nextCursor: string | null }>("GET", `/api/v1/orders?${new URLSearchParams({ status: "PendingPartnerReview", pageSize: "100", ...(cursor ? { cursor } : {}) })}`),
    partnerQueue: async () => {
      const all: Order[] = [];
      let cursor: string | undefined;
      for (let i = 0; i < 20; i++) {
        const page = await request<{ items: Order[]; nextCursor: string | null }>("GET",
          `/api/v1/orders?${new URLSearchParams({ status: "PendingPartnerReview", pageSize: "100", ...(cursor ? { cursor } : {}) })}`);
        all.push(...page.items);
        if (!page.nextCursor) break;
        cursor = page.nextCursor;
      }
      return all;
    },
    /** CSPHUB-UI-07: orders in one status across organizations (same partner endpoint as the review queue, first page). */
    ordersInStatus: (status: OrderStatus, pageSize = 100) =>
      request<{ items: Order[]; nextCursor: string | null }>("GET", `/api/v1/orders?${new URLSearchParams({ status, pageSize: String(pageSize) })}`),
    /** RENEWALS-30D-01: subscriptions of every customer renewing (or ending) in the next `days` days, soonest first. */
    renewals: (days = 30, organizationId?: string) =>
      request<Renewals>("GET", `/api/v1/subscriptions/renewals?${new URLSearchParams({ days: String(days), ...(organizationId ? { organizationId } : {}) })}`),
    organizations: (search: string, page = 1, gdap?: GdapState, portal?: SelfServicePortalState) =>
      request<PagedResult<OrganizationSummary>>("GET", `/api/v1/organizations?${new URLSearchParams({ search, page: String(page), pageSize: "25", ...(gdap ? { gdap } : {}), ...(portal ? { portal } : {}) })}`),
    /** PORTAL-SS-ADMIN-01: indicators and customers' self-service portals (partner console). */
    selfServicePortals: (search: string, state?: SelfServicePortalState, page = 1) =>
      request<SelfServicePortalOverview>("GET", `/api/v1/self-service-portals?${new URLSearchParams({ search, page: String(page), pageSize: "25", ...(state ? { state } : {}) })}`),
    /** PORTAL-SS-ADMIN-01: suspends the customer's portal (PlatformAdmin); no data is deleted. */
    suspendPortal: (p: Pick<SelfServicePortal, "organizationId" | "concurrencyStamp">, reason: string) =>
      request<SelfServicePortal>("POST", `${org(p.organizationId)}/portal/suspend`, { reason, concurrencyStamp: p.concurrencyStamp }),
    reactivatePortal: (p: Pick<SelfServicePortal, "organizationId" | "concurrencyStamp">) =>
      request<SelfServicePortal>("POST", `${org(p.organizationId)}/portal/reactivate`, { concurrencyStamp: p.concurrencyStamp }),
    /** PORTAL-SS-ADMIN-01: re-syncs the customer's subscriptions and rebuilds its draft statements from the latest invoice. */
    relaunchPortal: (organizationId: string) => request<RelaunchPortalResult>("POST", `${org(organizationId)}/portal/relaunch`),
    /**
     * LICENSE-INSIGHT-01 (phase 2): the license and usage insight of a customer. `scope` "partner" reads the console's
     * endpoints (`/license-insight`, every partner role); "customer" the self-service ones (`/license-usage`, the
     * customer's Global Administrator only). Both are read-only; only the partner relaunches.
     */
    licenseInsight: (organizationId: string, scope: LicenseInsightScope) =>
      request<LicenseInsightOverview>("GET", `${org(organizationId)}/${licenseInsightPath(scope)}`),
    licenseInsightUsers: (organizationId: string, scope: LicenseInsightScope, filters: LicenseInsightUserFilters = {}, page = 1, pageSize = 25) => {
      const q = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      for (const [key, value] of Object.entries(filters)) if (value) q.set(key, String(value).trim());
      return request<LicenseInsightUserPage>("GET", `${org(organizationId)}/${licenseInsightPath(scope)}/users?${q}`);
    },
    /** The report as an Excel workbook (Resumen, Por usuario, Por licencia). */
    licenseInsightExport: async (organizationId: string, scope: LicenseInsightScope): Promise<Blob> =>
      (await send("GET", `${org(organizationId)}/${licenseInsightPath(scope)}/export`)).blob(),
    /** «Relanzar» (console, ManageOrganizations): queues a new read of the customer's tenant. */
    relaunchLicenseInsight: (organizationId: string) => request<LicenseInsightRun>("POST", `${org(organizationId)}/license-insight/runs`),
    /** GDAP-01: the organization's GDAP state (members only; `enabled=false` while the read is off). */
    gdapStatus: (organizationId: string) => request<GdapStatus>("GET", `${org(organizationId)}/gdap`),
    /** GDAP-01: partner overview of the GDAP reads and customers per state. */
    gdapSummary: () => request<GdapOverview>("GET", "/api/v1/gdap/summary"),
    /** HOME-01: plans, licenses, active cases and Microsoft service status for the customer's home. */
    customerHome: (organizationId: string) => request<CustomerHome>("GET", `${org(organizationId)}/home`),
    /** ACCESS-AUTO-01: read-only list (partner console), including members the automatic rule removed. */
    members: (organizationId: string) => request<Member[]>("GET", `${org(organizationId)}/members`),
    /** MANAGED-02: the customer's managed-services plans (partner console). */
    managedPlans: (organizationId: string) => request<ManagedPlanEnrollmentList>("GET", `${org(organizationId)}/managed-plans`),
    /** "Finalizar plan": `endsOn` (yyyy-mm-dd) only when the platform lets the partner choose the date (D1). */
    endManagedPlan: (e: ManagedPlanEnrollment, endsOn?: string, reason?: string) =>
      request<ManagedPlanEnrollment>("POST", `${org(e.organizationId)}/managed-plans/${e.id}/end`,
        { concurrencyStamp: e.concurrencyStamp, endsOn: endsOn || null, reason: reason || null }),
    /** "Confirmar" a plan delivered before MANAGED-02: it is charged from the current month. */
    confirmManagedPlan: (e: ManagedPlanEnrollment) =>
      request<ManagedPlanEnrollment>("POST", `${org(e.organizationId)}/managed-plans/${e.id}/confirm`, { concurrencyStamp: e.concurrencyStamp }),
    /** PLAN-TAGS-01: «Etiquetas de plan en Partner Center» (open items by default). */
    planTagTasks: (open = true) => request<PlanTagTaskList>("GET", `/api/v1/plan-tag-tasks?${new URLSearchParams({ open: String(open) })}`),
    completePlanTagTask: (task: PlanTagTask) =>
      request<PlanTagTask>("POST", `/api/v1/plan-tag-tasks/${task.id}/done`, { concurrencyStamp: task.concurrencyStamp }),
    adminItems: () => request<CatalogItemAdmin[]>("GET", "/api/v1/marketplace/admin/items"),
    /** CATALOG-SYNC-01: last catalog sync from Partner Center, its schedule and the items left to review. */
    catalogSyncStatus: () => request<CatalogSyncStatus>("GET", "/api/v1/marketplace/admin/catalog-sync"),
    useCases: (organizationId: string) =>
      request<UseCase[]>("GET", `/api/v1/marketplace/use-cases?${new URLSearchParams({ organizationId })}`),
    adminUseCases: () => request<UseCaseAdmin[]>("GET", "/api/v1/marketplace/admin/use-cases"),
    createUseCase: (useCase: UpsertUseCase) => request<UseCaseAdmin>("POST", "/api/v1/marketplace/admin/use-cases", useCase),
    updateUseCase: (id: string, useCase: UpsertUseCase) => request<UseCaseAdmin>("PUT", `/api/v1/marketplace/admin/use-cases/${id}`, useCase),
    deleteUseCase: (id: string) => request<void>("DELETE", `/api/v1/marketplace/admin/use-cases/${id}`),
    linkUseCasesByName: () => request<UseCaseLinkResult>("POST", "/api/v1/marketplace/admin/use-cases/link-by-name"),
    createCategory: (name: string, slug: string, sortOrder = 0, group: CategoryGroup = "Plan") =>
      request<Category>("POST", "/api/v1/marketplace/categories", { name, slug, sortOrder, group }),
    priceListSummary: () => request<PriceListSummary>("GET", "/api/v1/marketplace/admin/price-list").catch((e) => {
      if (e instanceof ApiError && e.status === 404) return null;
      throw e;
    }),
    uploadPriceList: (file: File) => {
      const form = new FormData();
      form.append("file", file);
      return request<PriceListSummary>("POST", "/api/v1/marketplace/admin/price-list", form);
    },
    priceListOffers: (search = "") =>
      request<PriceListOffer[]>("GET", `/api/v1/marketplace/admin/price-list/offers${search ? `?${new URLSearchParams({ search })}` : ""}`),
    applyPriceListCosts: () => request<ApplyCostsResult>("POST", "/api/v1/marketplace/admin/price-list/apply-costs"),
    requestQuote: (organizationId: string, quote: { subject: string; details: string | null; userCount: number | null; source: string | null }) =>
      request<QuoteRequest>("POST", `${org(organizationId)}/quote-requests`, quote),
    organizationQuotes: (organizationId: string) => request<QuoteRequest[]>("GET", `${org(organizationId)}/quote-requests`),
    quoteInbox: (status?: QuoteStatus) => request<QuoteRequest[]>("GET", `/api/v1/quote-requests${status ? `?status=${status}` : ""}`),
    setQuoteStatus: (id: string, status: QuoteStatus) => request<QuoteRequest>("POST", `/api/v1/quote-requests/${id}/status`, { status }),
    // Support (SUPPORT-01): the customer's chat, and the partner's case desk.
    planActivities: () => request<PlanActivities>("GET", "/api/v1/plan-activities"),
    customerPlan: (organizationId: string) => request<CustomerPlan>("GET", `${org(organizationId)}/plan`),
    supportChat: (organizationId: string) => request<SupportChat>("GET", `${org(organizationId)}/support/conversation`),
    sendSupportMessage: (organizationId: string, text: string, technology: ServiceLine | null = null) =>
      request<SupportChat>("POST", `${org(organizationId)}/support/messages`, technology ? { text, technology } : { text }),
    escalateSupportChat: (organizationId: string, reason: string | null) => request<SupportChat>("POST", `${org(organizationId)}/support/escalate`, { reason }),
    customerSupportCases: (organizationId: string, open = false) =>
      request<CustomerSupportCase[]>("GET", `${org(organizationId)}/support/cases${open ? "?open=true" : ""}`),
    customerSupportCase: (organizationId: string, caseId: string) =>
      request<CustomerSupportCaseDetail>("GET", `${org(organizationId)}/support/cases/${caseId}`),
    closeSupportChat: (organizationId: string) => request<SupportChat>("POST", `${org(organizationId)}/support/close`),
    supportSettings: () => request<SupportSettings>("GET", "/api/v1/support/settings"),
    supportCases: (filter: { open?: boolean; status?: SupportCaseStatus; level?: SupportLevel } = {}) => {
      const query = new URLSearchParams();
      if (filter.open) query.set("open", "true");
      if (filter.status) query.set("status", filter.status);
      if (filter.level) query.set("level", filter.level);
      const qs = query.toString();
      return request<SupportCase[]>("GET", `/api/v1/support/cases${qs ? `?${qs}` : ""}`);
    },
    supportCase: (id: string) => request<SupportCaseDetail>("GET", `/api/v1/support/cases/${id}`),
    replyToSupportCase: (id: string, text: string, internal: boolean) =>
      request<SupportCaseDetail>("POST", `/api/v1/support/cases/${id}/reply`, { text, internal }),
    assignSupportCase: (id: string) => request<SupportCaseDetail>("POST", `/api/v1/support/cases/${id}/assign`),
    setSupportCaseStatus: (id: string, status: SupportCaseStatus) =>
      request<SupportCaseDetail>("POST", `/api/v1/support/cases/${id}/status`, { status }),
    escalateSupportCase: (id: string, level: SupportLevel, note: string) =>
      request<SupportCaseDetail>("POST", `/api/v1/support/cases/${id}/escalate`, { level, note }),
    itemPrices: (itemId: string) => request<CustomerPriceRow[]>("GET", `/api/v1/marketplace/admin/items/${itemId}/prices`),
    belowCost: () => request<BelowCostPrice[]>("GET", "/api/v1/marketplace/admin/below-cost"),
    setCustomerPrice: (organizationId: string, itemId: string, price: {
      marginPercent: number | null; fixedUnitPriceUsd: number | null; allowBelowCost?: boolean; justification?: string | null;
    }) =>
      request<PriceQuote>("PUT", `${org(organizationId)}/prices/${itemId}`, price),
    deleteCustomerPrice: (organizationId: string, itemId: string) => request<void>("DELETE", `${org(organizationId)}/prices/${itemId}`),
    createItem: (item: UpsertCatalogItem) => request<CatalogItemAdmin>("POST", "/api/v1/marketplace/admin/items", item),
    updateItem: (id: string, item: UpsertCatalogItem) => request<CatalogItemAdmin>("PUT", `/api/v1/marketplace/admin/items/${id}`, item),
    partnerCenterProducts: (search: string, pageSize = 25) =>
      request<PagedResult<PartnerCenterProduct>>("GET", `/api/v1/partner-center/products?${new URLSearchParams({ search, pageSize: String(pageSize) })}`),
    productOffers: (productId: string) => request<ProductOffer[]>("GET", `/api/v1/partner-center/products/${encodeURIComponent(productId)}/offers`),
    billingInvoices: () => request<PartnerInvoice[]>("GET", "/api/v1/billing/invoices"),
    registerInvoice: (invoiceNumber: string) => request<PartnerInvoice>("POST", "/api/v1/billing/invoices", { invoiceNumber }),
    ingestInvoice: (id: string) => request<PartnerInvoice>("POST", `/api/v1/billing/invoices/${id}/ingest`),
    /** Reconciliation file downloaded from Partner Center; the invoice number is optional (it is read from the file). */
    uploadReconciliation: (file: File, invoiceNumber?: string) => {
      const form = new FormData();
      form.append("file", file);
      if (invoiceNumber?.trim()) form.append("invoiceNumber", invoiceNumber.trim());
      return request<PartnerInvoice>("POST", "/api/v1/billing/invoices/upload", form);
    },
    billingImportRuns: () => request<BillingAutoImportStatus>("GET", "/api/v1/billing/import-runs"),
    startBillingImport: () => request<BillingImportRun>("POST", "/api/v1/billing/import-runs"),
    /** ADMIN-AUTOIMPORT-01: turns the monthly import on or off from the console (null returns a setting to the configuration). */
    updateBillingImportSchedule: (body: UpdateBillingImportSchedule) =>
      request<BillingAutoImportStatus>("PUT", "/api/v1/billing/import-runs/schedule", body),
    reconciliation: (id: string) => request<ReconciliationSummary>("GET", `/api/v1/billing/invoices/${id}/reconciliation`),
    /** BILLING-COUNT-01: light read for the console sidebar (partner roles). */
    openDifferences: () => request<OpenDifferences>("GET", "/api/v1/billing/reconciliation/open-differences"),
    generateStatements: (id: string) => request<GenerationResult>("POST", `/api/v1/billing/invoices/${id}/statements`),
    profitability: (id: string) => request<ProfitabilityRow[]>("GET", `/api/v1/billing/invoices/${id}/profitability`),
    erpExport: (id: string) => request<unknown[]>("GET", `/api/v1/billing/invoices/${id}/erp-export`),
    statement: (id: string) => request<Statement>("GET", `/api/v1/billing/statements/${id}`),
    addAdjustment: (id: string, description: string, amountUsd: number) =>
      request<Statement>("POST", `/api/v1/billing/statements/${id}/adjustments`, { description, amountUsd }),
    approveStatement: (s: Statement) => request<Statement>("POST", `/api/v1/billing/statements/${s.id}/approve`, { concurrencyStamp: s.concurrencyStamp }),
    issueStatement: (s: Statement) => request<Statement>("POST", `/api/v1/billing/statements/${s.id}/issue`, { concurrencyStamp: s.concurrencyStamp }),
    customerStatements: (organizationId: string) => request<Statement[]>("GET", `${org(organizationId)}/statements`),
    /** The monthly statement as a server-rendered PDF (UX-13): same access as the detail, never with cost. */
    statementPdf: async (organizationId: string, statementId: string): Promise<Blob> =>
      (await send("GET", `${org(organizationId)}/statements/${encodeURIComponent(statementId)}/pdf`)).blob(),
    startSync: (kind: SyncKind) => request<SyncRun>("POST", `/api/v1/partner-center/sync/${kind.toLowerCase()}`),
    syncRuns: () => request<SyncRun[]>("GET", "/api/v1/partner-center/sync/runs"),
    /** PC-MODE-BADGE-01: read-only, any partner role. */
    partnerCenterWriteMode: () => request<PartnerCenterWriteMode>("GET", "/api/v1/partner-center/write-mode"),
    syncSchedule: () => request<SyncSchedule[]>("GET", "/api/v1/partner-center/sync/schedule"),
    /** LEARN-01: Microsoft Learn catalog (cached by the API); empty filters are left out. */
    learningCatalog: (filters: LearnFilters = {}, page = 1) => {
      const q = new URLSearchParams({ page: String(page) });
      for (const [key, value] of Object.entries(filters)) if (value) q.set(key, value);
      return request<LearnCatalogPage>("GET", `/api/v1/learning/catalog?${q}`);
    },
    /** ADMIN-SUP-01: follow-up board of the support desk (partner staff). */
    supportDashboard: () => request<SupportDashboard>("GET", "/api/v1/support/dashboard"),
    /** ADMIN-SUP-01: the board as CSV: customers or open cases. */
    supportDashboardCsv: async (view: "customers" | "cases"): Promise<Blob> =>
      (await send("GET", `/api/v1/support/dashboard/export?${new URLSearchParams({ view })}`)).blob(),
    /** SYNC-ONLINE-01: the change log (partner console), newest first. */
    subscriptionChanges: (filters: ChangeLogFilters, page = 1, pageSize = 50) =>
      request<PagedResult<SubscriptionChange>>("GET", `/api/v1/subscription-changes?${changeLogQuery(filters, { page: String(page), pageSize: String(pageSize) })}`),
    /** The same rows as a CSV file; its `result` column carries the labels in `lang` (CHANGELOG-APPLIED-01). */
    subscriptionChangesCsv: async (filters: ChangeLogFilters, lang: "es" | "en" = "es"): Promise<Blob> =>
      (await send("GET", `/api/v1/subscription-changes/export?${changeLogQuery(filters, { lang })}`)).blob(),
  };
}

export type Api = ReturnType<typeof createApi>;

/** LICENSE-INSIGHT-01: which endpoints a view reads (console or self-service portal). */
export type LicenseInsightScope = "partner" | "customer";

export const licenseInsightPath = (scope: LicenseInsightScope) => (scope === "partner" ? "license-insight" : "license-usage");

/** Filters of the per-user detail; empty values are left out of the query. */
export interface LicenseInsightUserFilters {
  segment?: string;
  sku?: string;
  search?: string;
}

/** LEARN-01: filters of the Learn catalog. */
export interface LearnFilters {
  technology?: "" | "m365" | "azure";
  type?: "" | "learningPath" | "module" | "certification" | "exam";
  level?: "" | "beginner" | "intermediate" | "advanced";
  role?: string;
  q?: string;
  sort?: "" | "popular" | "recent";
}

/** Filters of the change log; empty values are left out of the query. */
export interface ChangeLogFilters {
  organizationId?: string;
  from?: string;
  to?: string;
  action?: string;
  source?: string;
  result?: string;
  user?: string;
  /** CHANGELOG-APPLIED-01: every step of one order (number or ID). */
  order?: string;
}

export function changeLogQuery(filters: ChangeLogFilters, extra: Record<string, string> = {}): string {
  const q = new URLSearchParams();
  for (const [key, value] of Object.entries(filters)) if (value) q.set(key, String(value).trim());
  for (const [key, value] of Object.entries(extra)) q.set(key, value);
  return q.toString();
}

/** Returns the draft order for the organization, creating one if none exists. */
/** The caller's own cart: the API returns their draft or creates it (idempotent, one per user and organization). */
export async function ensureDraft(api: Api, organizationId: string): Promise<Order> {
  return api.myDraft(organizationId);
}
