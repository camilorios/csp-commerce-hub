// API data types are generated from the API's OpenAPI contract (apps/api/openapi/v1.json → lib/api-schema.ts,
// `npm run api:types`), so they cannot drift from the backend (Diagnóstico BE-09). Only portal-specific types are
// written by hand here.
import type { components } from "./api-schema";

type S = components["schemas"];

// Mirrors the API contracts (apps/api). Enums are serialized as strings.

export type OrganizationRole = S["OrganizationRole"];
export type PartnerRole = "PlatformAdmin" | "PartnerOperator" | "FinanceAnalyst";

export type MyOrganization = S["MyOrganizationDto"];

/** ACCESS-AUTO-01: whether the automatic rule let a customer-tenant user in, and why not. */
export type CustomerAccess = S["CustomerAccessDto"];
export type CustomerAccessReason = S["CustomerAccessReason"];
export type MembershipOrigin = S["MembershipOrigin"];

export type Me = S["MeDto"];

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
}

export type PriceQuote = S["PriceQuote"];

export type CatalogItemKind = S["CatalogItemKind"];

export type Category = S["CategoryDto"];

export type CategoryGroup = S["CategoryGroup"];

/** Merchandising fields shared by the customer and admin views of an item. */
export interface Merchandising {
  badge: string | null;
  bestFor: string | null;
  highlights: string[];
  isFeatured: boolean;
  /** Priced per engagement: customers request a quote instead of buying online. */
  isQuoteOnly: boolean;
}

export type CatalogItem = S["CatalogItemDto"];

export type OrderStatus = S["OrderStatus"];

export type OrderLineKind = S["OrderLineKind"];

export type Refundable = S["RefundableDto"];

export type ProvisioningStatus = S["ProvisioningStatus"];

export type ProvisioningOperation = S["ProvisioningOperationDto"];
/** CATALOG-SYNC-01: the catalog sync as the catalog screen shows it. */
export type CatalogSyncStatus = S["CatalogSyncStatusDto"];
export type ProvisioningReadiness = S["ProvisioningReadinessDto"];
export type ProvisioningStarted = S["ProvisioningStartedDto"];
/** NOTIFY-EMAIL-01: the email of one license action to the customer's Global Administrators (partner console). */
export type LicenseActionNotification = S["LicenseActionNotificationDto"];

export type OrderLine = S["OrderLineDto"];

export type BillingCycleCode = "monthly" | "annual" | "triennial" | "none";

export type Order = S["OrderDto"];

export type Subscription = S["SubscriptionDto"];
/** RENEWALS-30D-01: cross-customer subscriptions renewing or ending in the next N days (partner console). */
export type Renewal = S["RenewalDto"];
export type Renewals = S["RenewalsDto"];

export type SyncKind = S["SyncKind"];
export type SyncStatus = S["SyncStatus"];

export type SyncRun = S["SyncRunDto"];
export type SyncTrigger = S["SyncTrigger"];
export type SyncSchedule = S["SyncScheduleDto"];

/** SYNC-ONLINE-01: freshness of "Mis suscripciones", whether to keep polling, and the "Actualizar" button. */
export type SubscriptionSyncStatus = S["SubscriptionSyncStatusDto"];

/** SYNC-ONLINE-01: the append-only log of customers' subscription changes. */
export type SubscriptionChange = S["SubscriptionChangeLogDto"];
export type CustomerSubscriptionChange = S["CustomerChangeLogDto"];
export type ChangeAction = S["ChangeAction"];
export type ChangeSource = S["ChangeSource"];
export type ChangeResult = S["ChangeResult"];
export type ChangeActorRole = S["ChangeActorRole"];

export type OrganizationSummary = S["OrganizationDto"];

/** PORTAL-SS-ADMIN-01: customers' self-service portals as the partner's console manages them. */
export type SelfServicePortalState = S["SelfServicePortalState"];
export type SelfServicePortal = S["SelfServicePortalDto"];
export type SelfServicePortalOverview = S["SelfServicePortalOverviewDto"];

/** LICENSE-INSIGHT-01 (phase 2): license and Microsoft 365 usage insight of a customer. */
export type LicenseInsightOverview = S["LicenseInsightOverviewDto"];
export type LicenseInsightReport = S["LicenseInsightReportDto"];
export type LicenseInsightRun = S["LicenseInsightRunDto"];
export type LicenseInsightRunStatus = S["LicenseInsightRunStatus"];
export type LicenseInsightLicense = S["LicenseInsightLicenseDto"];
export type LicenseInsightSegment = S["LicenseInsightSegment"];
export type LicenseInsightUser = S["LicenseInsightUserDto"];
export type LicenseInsightUserPage = S["LicenseInsightUserPageDto"];
export type LicenseInsightTool = S["LicenseInsightToolSummary"];
export type LicenseInsightState = S["LicenseInsightState"];
export type LicenseInsightStatus = S["LicenseInsightStatusDto"];
export type RelaunchPortalResult = S["RelaunchPortalResult"];
export type RelaunchStepStatus = S["RelaunchStepStatus"];

/** LEARN-01: Microsoft Learn catalog cached by the API. */
export type LearnCatalogPage = S["LearnCatalogPageDto"];
export type LearnItem = S["LearnItemDto"];

/** ADMIN-SUP-01: follow-up board of the support desk. */
export type SupportDashboard = S["SupportDashboardDto"];
export type SupportDashboardCustomer = S["SupportDashboardCustomerDto"];

/** GDAP-01: the customer's delegated admin relationship with the partner. */
export type GdapState = S["GdapState"];
export type GdapStatus = S["GdapStatusDto"];
export type GdapOverview = S["GdapOverviewDto"];

export type Member = S["MemberDto"];

/** MANAGED-02: a customer's managed-services plan (enrollment) and the console's list with the D1-D3 settings. */
export type ManagedPlanEnrollment = S["ManagedPlanEnrollmentDto"];
export type ManagedPlanEnrollmentList = S["ManagedPlanEnrollmentListDto"];
/** PLAN-TAGS-01: console items about the customers' plan tags in Partner Center. */
export type PlanTagTask = S["PlanTagTaskDto"];
export type PlanTagTaskList = S["PlanTagTaskListDto"];

export type CatalogItemAdmin = S["CatalogItemAdminDto"];

export type PriceListSummary = S["PriceListSummaryDto"];

export type PriceListOffer = S["PriceListOfferDto"];

export type ApplyCostsResult = S["ApplyCostsResultDto"];

export type QuoteStatus = S["QuoteStatus"];

export type QuoteRequest = S["QuoteRequestDto"];

export type BelowCostPrice = S["BelowCostPriceDto"];

// PLANS-CAT-01: what each managed-services plan includes (versioned matrix) and the customer's plan per service line.
export type PlanActivities = S["PlanActivitiesDto"];
export type PlanActivity = S["PlanActivityDto"];
export type PlanTier = S["ManagedPlanTier"];
export type CustomerPlan = S["CustomerPlanDto"];
export type CustomerPlanLine = S["CustomerPlanLineDto"];

// Support (SUPPORT-01): chat with the assistant, L1 cases and the ITSM connector.
export type SupportChat = S["SupportChatDto"];
export type SupportMessage = S["SupportMessageDto"];
export type SupportMessageRole = S["SupportMessageRole"];
export type SupportCase = S["SupportCaseDto"];
/** HOME-01: the customer's «Inicio» (plans, licenses, active cases, Microsoft service status). */
export type CustomerHome = S["CustomerHomeDto"];
export type ServiceStatusSnapshot = S["ServiceStatusSnapshotDto"];
export type ServiceHealth = S["ServiceHealth"];
export type SupportCaseDetail = S["SupportCaseDetailDto"];
export type SupportCaseStatus = S["SupportCaseStatus"];
export type SupportLevel = S["SupportLevel"];
export type SupportSeverity = S["SupportSeverity"];
export type SupportSettings = S["SupportSettingsDto"];
// SUPPORT-04: «Mis casos», the customer's read-only view of their cases.
export type CustomerSupportCase = S["CustomerSupportCaseDto"];
export type CustomerSupportCaseDetail = S["CustomerSupportCaseDetailDto"];

export type CustomerPriceRow = S["CustomerPriceDto"];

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
  /** MANAGED-01: per unit, or a percentage of the monthly statement of account (managed services only). */
  pricingModel?: S["CatalogPricingModel"];
  serviceLine?: S["ManagedServiceLine"];
  percentOfStatement?: number | null;
  /** Base of the percentage; null means the plan's own service line. */
  percentBase?: S["ManagedServiceLine"];
  /** Required (PlatformAdmin only, with a justification) when the fixed list price is below cost. */
  allowBelowCost?: boolean;
  justification?: string | null;
  /** Replaces the audience when present; omitted keeps it. */
  audienceOrganizationIds?: string[];
}

export type PartnerCenterProduct = S["ProductDto"];

export type ProductOffer = S["ProductOfferDto"];

export type InvoiceIngestStatus = S["InvoiceIngestStatus"];
export type StatementStatus = S["StatementStatus"];

export type PartnerInvoice = S["PartnerInvoiceDto"];

export type BillingAutoImportStatus = S["BillingAutoImportStatusDto"];
export type UpdateBillingImportSchedule = S["UpdateBillingAutoImportSettingsRequest"];

export type BillingImportRun = S["BillingImportRunDto"];

export type ReconciliationSummary = S["ReconciliationSummaryDto"];

/** DIFF-LINE-01: one line of Microsoft's invoice against what the customer is billed. */
export type ReconciliationLineResult = S["ReconciliationLineResultDto"];

/** BILLING-COUNT-01: unresolved lines of the latest ingested invoice (sidebar counter of «Facturación»). */
export type OpenDifferences = S["OpenDifferencesDto"];

/** PC-MODE-BADGE-01: Partner Center write mode for the console's top bar (no tenant IDs). */
export type PartnerCenterWriteMode = S["PartnerCenterWriteModeDto"];

export type ProfitabilityRow = S["ProfitabilityRow"];

export type StatementLine = S["StatementLineDto"];

export type Statement = S["StatementDto"];

export type StatementLineCategory = S["StatementLineCategory"];

export type GenerationResult = S["StatementGenerationResult"];

export interface ProblemDetails {
  title?: string;
  status?: number;
  /** Stable reason code, e.g. `provisioning-tenant-not-allowed` (PROV-AUTO-01). */
  code?: string;
  /** Request correlation ID, shown to the user as "ref." for support. */
  correlationId?: string;
  /** SYNC-ONLINE-01: seconds until "Actualizar" can be used again (429). */
  retryAfterSeconds?: number;
  errors?: Record<string, string[]>;
}

// Licensing recommendations by use case, served by the API (Diagnóstico 4.4).
export type UseCase = S["UseCaseDto"];
export type UseCaseTier = S["UseCaseTierDto"];
export type UseCaseItem = S["UseCaseItemDto"];
export type UseCaseItemRole = S["UseCaseItemRole"];
export type UseCaseAdmin = S["UseCaseAdminDto"];
export type UseCaseTierAdmin = S["UseCaseTierAdminDto"];
export type UseCaseItemAdmin = S["UseCaseItemAdminDto"];
export type UpsertUseCase = S["UpsertUseCaseRequest"];
export type UseCaseLinkResult = S["UseCaseLinkResult"];
