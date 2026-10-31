// Mirrors the API contracts (apps/api). Enums are serialized as strings.

export type OrganizationRole = "CustomerUser" | "CustomerAdmin";
export type PartnerRole = "PlatformAdmin" | "PartnerOperator" | "FinanceAnalyst";

export interface MyOrganization {
  id: string;
  name: string;
  role: OrganizationRole;
}

export type AccessRequestStatus = "Pending" | "Approved" | "Rejected";

export interface AccessRequest {
  id: string;
  organizationId: string;
  organizationName: string;
  userObjectId: string;
  tenantId: string;
  displayName: string | null;
  userPrincipalName: string | null;
  status: AccessRequestStatus;
  createdAt: string;
}

export interface Me {
  objectId: string | null;
  name: string | null;
  tenantId: string | null;
  isHomeTenant: boolean;
  accessRequest: { id: string; organizationName: string; status: AccessRequestStatus } | null;
  isPartnerStaff: boolean;
  partnerRoles: PartnerRole[];
  organizations: MyOrganization[];
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export interface PriceQuote {
  unitPriceUsd: number;
  localCurrency: string | null;
  unitPriceLocal: number | null;
  exchangeRate: number | null;
  exchangeRateDate: string | null;
}

export type CatalogItemKind = "Microsoft365License" | "AzurePlan" | "AzureReservation" | "Software" | "ManagedService";

export interface Category {
  id: string;
  name: string;
  slug: string;
  sortOrder: number;
  group: CategoryGroup;
}

export type CategoryGroup = "Plan" | "AddOn";

/** Merchandising fields shared by the customer and admin views of an item. */
export interface Merchandising {
  badge: string | null;
  bestFor: string | null;
  highlights: string[];
  isFeatured: boolean;
  /** Priced per engagement: customers request a quote instead of buying online. */
  isQuoteOnly: boolean;
}

export interface CatalogItem extends Merchandising {
  id: string;
  sku: string;
  name: string;
  description: string | null;
  categoryId: string;
  kind: CatalogItemKind;
  termDuration: string | null;
  billingCycle: string | null;
  minQuantity: number;
  maxQuantity: number;
  price: PriceQuote | null;
}

export type OrderStatus =
  | "Draft"
  | "PendingCustomerApproval"
  | "PendingPartnerReview"
  | "Approved"
  | "Rejected"
  | "Cancelled"
  | "Provisioning"
  | "Provisioned"
  | "ProvisioningFailed";

export type OrderLineKind = "NewSubscription" | "QuantityChange" | "Cancellation";

/** Licenses a customer can still remove: recent additions inside their own refundable window. */
export interface Refundable {
  currentQuantity: number;
  reducibleQuantity: number;
  windows: { quantity: number; allowedUntil: string }[];
}

export type ProvisioningStatus = "Pending" | "InProgress" | "Succeeded" | "Accepted" | "DryRunCompleted" | "Failed" | "NeedsReconciliation";

export interface ProvisioningOperation {
  id: string;
  orderLineId: string;
  kind: OrderLineKind;
  mode: "DryRun" | "Live";
  status: ProvisioningStatus;
  attempts: number;
  partnerCenterOrderId: string | null;
  partnerCenterSubscriptionId: string | null;
  requestPayload: string | null;
  error: string | null;
  createdAt: string;
  completedAt: string | null;
}

export interface OrderLine {
  id: string;
  kind: OrderLineKind;
  catalogItemId: string;
  targetSubscriptionId: string | null;
  quantity: number;
  previousQuantity: number | null;
  unitPriceUsd: number;
  lineTotalUsd: number;
  /** Snapshot of the catalog item when the line was added or submitted. */
  itemName: string | null;
  sku: string | null;
  termDuration: string | null;
  billingCycle: string | null;
}

export type BillingCycleCode = "monthly" | "annual" | "triennial" | "none";

export interface Order {
  id: string;
  organizationId: string;
  number: string;
  status: OrderStatus;
  lines: OrderLine[];
  totalUsd: number;
  localCurrency: string | null;
  totalLocal: number | null;
  exchangeRateUsed: number | null;
  exchangeRateDate: string | null;
  createdAt: string;
  createdBy: string | null;
  submittedAt: string | null;
  submittedBy: string | null;
  customerApprovedBy: string | null;
  partnerReviewedBy: string | null;
  rejectionReason: string | null;
  concurrencyStamp: string;
  /** Totals per billing cycle: charges of different cycles are never summed into one figure. */
  totalsByCycle: { billingCycle: BillingCycleCode; totalUsd: number }[];
  /** Monthly-equivalent estimate across cycles (one-time charges excluded). */
  estimatedMonthlyUsd: number;
}

export interface Subscription {
  id: string;
  partnerCenterSubscriptionId: string;
  offerId: string | null;
  offerName: string | null;
  friendlyName: string | null;
  productType: string | null;
  quantity: number;
  status: string | null;
  billingCycle: string | null;
  termDuration: string | null;
  autoRenewEnabled: boolean;
  isTrial: boolean;
  commitmentEndDate: string | null;
  cancellationAllowedUntilDate: string | null;
  lastSyncedAt: string;
  missingFromSourceSince: string | null;
  /** Limits of the catalog item mapped to this offer; null when the offer is not in the catalog. */
  minQuantity: number | null;
  maxQuantity: number | null;
}

export type SyncKind = "Customers" | "Subscriptions" | "Products";
export type SyncStatus = "Pending" | "Running" | "Succeeded" | "CompletedWithErrors" | "Failed";

export interface SyncRun {
  id: string;
  kind: SyncKind;
  status: SyncStatus;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  itemsRead: number;
  itemsCreated: number;
  itemsUpdated: number;
  itemsFailed: number;
  error: string | null;
}

export interface OrganizationSummary {
  id: string;
  name: string;
  countryCode: string;
  partnerCenterTenantId: string | null;
  status: "Active" | "Suspended";
  concurrencyStamp: string;
  createdAt: string;
}

export interface Member {
  id: string;
  userObjectId: string;
  role: OrganizationRole;
}

export interface CatalogItemAdmin extends Merchandising {
  id: string;
  sku: string;
  name: string;
  description: string | null;
  categoryId: string;
  kind: CatalogItemKind;
  termDuration: string | null;
  billingCycle: string | null;
  minQuantity: number;
  maxQuantity: number;
  costUsd: number;
  defaultMarginPercent: number;
  isPublished: boolean;
  partnerCenterProductId: string | null;
  partnerCenterSkuId: string | null;
  partnerCenterAvailabilityId: string | null;
  concurrencyStamp: string;
  listPrice: PriceQuote;
  fixedListPriceUsd: number | null;
  publishToAllCustomers: boolean;
  audience: { organizationId: string; name: string }[];
}

export interface PriceListSummary {
  market: string;
  currency: string;
  rows: number;
  products: number;
  importedAt: string;
}

export interface PriceListOffer {
  productId: string;
  skuId: string;
  productTitle: string;
  skuTitle: string;
  termDuration: string | null;
  billingCycle: string | null;
  segment: string | null;
  costUsd: number;
  erpPriceUsd: number | null;
  suggestedCategorySlug: string | null;
  isAddOn: boolean;
  isRecommended: boolean;
  catalogItemId: string | null;
}

export interface ApplyCostsResult {
  updated: number;
  unchanged: number;
  notInPriceList: number;
  /** Prices that are now below the new cost. */
  belowCost: number;
}

export type QuoteStatus = "New" | "InProgress" | "Won" | "Lost";

export interface QuoteRequest {
  id: string;
  organizationId: string;
  organizationName: string;
  subject: string;
  details: string | null;
  userCount: number | null;
  source: string | null;
  status: QuoteStatus;
  requestedByName: string | null;
  createdAt: string;
}

export interface BelowCostPrice {
  catalogItemId: string;
  itemName: string;
  costUsd: number;
  priceUsd: number;
  organizationId: string | null;
  organizationName: string | null;
  justification: string | null;
}

export interface CustomerPriceRow {
  organizationId: string;
  organizationName: string;
  marginPercent: number | null;
  fixedUnitPriceUsd: number | null;
  price: PriceQuote;
}

export interface UpsertCatalogItem {
  sku: string;
  name: string;
  description: string | null;
  categoryId: string;
  kind: CatalogItemKind;
  termDuration: string | null;
  billingCycle: string | null;
  costUsd: number;
  defaultMarginPercent: number;
  minQuantity: number;
  maxQuantity: number;
  isPublished: boolean;
  partnerCenterProductId: string | null;
  partnerCenterSkuId: string | null;
  partnerCenterAvailabilityId: string | null;
  concurrencyStamp?: string | null;
  fixedListPriceUsd?: number | null;
  publishToAllCustomers?: boolean;
  badge?: string | null;
  bestFor?: string | null;
  highlights?: string[];
  isFeatured?: boolean;
  isQuoteOnly?: boolean;
  /** Required (PlatformAdmin only, with a justification) when the fixed list price is below cost. */
  allowBelowCost?: boolean;
  justification?: string | null;
  /** Replaces the audience when present; omitted keeps it. */
  audienceOrganizationIds?: string[];
}

export interface PartnerCenterProduct {
  productId: string;
  country: string;
  targetView: string;
  title: string | null;
  productType: string | null;
  publisherName: string | null;
}

export interface ProductOffer {
  skuId: string;
  skuTitle: string | null;
  minimumQuantity: number;
  maximumQuantity: number;
  isTrial: boolean;
  availabilityId: string;
  catalogItemId: string | null;
  termDuration: string | null;
  billingCycle: string | null;
  termDescription: string | null;
}

export type InvoiceIngestStatus = "NotIngested" | "Ingesting" | "Ingested" | "Failed";
export type StatementStatus = "Draft" | "Approved" | "Issued" | "Voided";

export interface PartnerInvoice {
  id: string;
  invoiceNumber: string;
  ingestStatus: InvoiceIngestStatus;
  lineCount: number;
  totalCharges: number;
  currency: string | null;
  ingestedAt: string | null;
  error: string | null;
  createdAt: string;
}

export interface ReconciliationSummary {
  lines: number;
  subtotal: number;
  tax: number;
  total: number;
  statementsCost: number;
  variance: number;
  byChargeType: { chargeType: string; lines: number; subtotal: number }[];
  unassignedCustomers: { customerTenantId: string; customerName: string | null; lines: number; subtotal: number }[];
}

export interface ProfitabilityRow {
  organizationId: string;
  organizationName: string;
  statementId: string | null;
  status: StatementStatus | null;
  cost: number;
  revenue: number;
  margin: number;
  marginPercent: number | null;
  unmappedLines: number;
}

export interface StatementLine {
  id: string;
  kind: "Charge" | "Adjustment";
  category: StatementLineCategory;
  description: string;
  subscriptionId: string | null;
  quantity: number;
  revenue: number;
  cost: number | null;
  pricingBasis: string | null;
  chargeStartDate: string | null;
  chargeEndDate: string | null;
}

export interface Statement {
  id: string;
  number: string;
  organizationId: string;
  microsoftInvoiceNumber: string;
  status: StatementStatus;
  currency: string;
  revenue: number;
  cost: number | null;
  margin: number | null;
  unmappedLines: number | null;
  fiscalAuthorizationNumber: string | null;
  concurrencyStamp: string;
  lines: StatementLine[];
  periodStart: string | null;
  periodEnd: string | null;
  totals: { licenses: number; azureConsumption: number; adjustments: number } | null;
  issuedAt: string | null;
}

export type StatementLineCategory = "License" | "AzureConsumption" | "Adjustment";

export interface GenerationResult {
  created: number;
  rebuilt: number;
  skippedNotDraft: number;
  unassignedLines: number;
}

export interface ProblemDetails {
  title?: string;
  status?: number;
  errors?: Record<string, string[]>;
}
