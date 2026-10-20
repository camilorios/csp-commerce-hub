# Changelog

## [Unreleased] — Sprint 6 (enterprise readiness)

### Added
- Startup recovery of work interrupted by restarts (sync runs, provisioning, invoice ingestion) — safe and idempotent.
- Security headers on API (CSP none, HSTS, nosniff, DENY, no-store) and portal (CSP, HSTS, frame-ancestors none).
- .NET security analyzers (`AnalysisModeSecurity=All`) in the build; MD5 replaced by SHA-256 in derived request IDs.
- Dependabot (NuGet, npm, Actions, Docker); alerts (API 5xx, restarts, PostgreSQL CPU) with an Owners action group.
- `deploy-prod.yml`: tag-only, CI-verified, approval-gated production release (not yet executed).
- Load probe script; docs: SOLUTION-ARCHITECTURE, RUNBOOK (rollback, reconciliation, backup/restore), PRODUCTION-READINESS.

## [Unreleased] — Customer self-service (multi-tenant)

### Added
- ADR 0005: customers sign in with their own Entra tenant (multi-tenant apps).
- API: issuer allowlist (partner + synced customer tenants), partner roles trusted only from the partner tenant,
  tenant-matched membership in every tenant filter, self-service access requests approved by the partner.
- Portal: pending/rejected access messages; access request approval panel in Organizations.
- Bicep/workflow `CUSTOMER_SELF_SERVICE`; `scripts/enable-customer-self-service.sh`. Migration `CustomerAccessRequests`.
- Tests: 117 API (incl. mutation-checked role stripping and tenant matching), 22 web.

## [Unreleased] — Sprint 5 (billing)

### Added
- ADR 0003: native re-billing engine; ERP and FEL (Guatemala SAT) by contract; DIAN out of scope.
- Billed reconciliation v2 ingestion from Microsoft Graph (export → poll → SAS gzip JSONL blobs), replace-per-invoice,
  customer → organization resolution; SAS-safe blob client without logging.
- Re-billing: revenue proportional to Microsoft's prorated cost via catalog/customer prices; fallback margin for unmapped.
- Customer statements: draft (rebuildable, keeps adjustments) → approved (frozen) → issued (FEL only via a configured
  certifier; refused otherwise); profitability per customer; reconciliation summary; ERP export contract.
- Portal: Finance "Facturación" (register, ingest, profitability, statements, adjustments, approve, ERP export) and
  customer "Estados de cuenta" (no cost or margin). Migration `BillingReconciliation`. Tests: 111 API, 22 web.

## [Unreleased] — Admin screens

### Added
- Portal: **Organizaciones** (search the synced customers by name or tenant ID, list and add members, "use my ID") and
  **Catálogo (admin)** (create categories; create items from a synced Partner Center product by choosing a live
  SKU/availability/term/billing offer; publish/unpublish with concurrency check).
- API: organization search, `GET /organizations/{id}/members`, `GET /partner-center/products/{id}/offers`
  (live read-only SKUs + availabilities for the partner market).
- Session profile refresh after adding yourself to an organization.
- Tests: 101 API, 22 web.

## [Unreleased] — Sprint 4 (NCE lifecycle)

### Added
- NCE provisioning of approved orders: purchases (cart + idempotent checkout), quantity changes and cancellations (full-resource PATCH).
- `NceRules`: term/billing validation, reductions limited to live `refundableQuantity`, cancellation window from `cancellationAllowedUntilDate`.
- Layered write safety: `PartnerCenter:Writes:Mode` (Disabled/DryRun/Live), tenant allowlist, partner attestation,
  `WriteGuardHandler` replacing the read-only guard, PlatformAdmin-only endpoint with typed order-number confirmation.
- Idempotency: persisted operations with stable `MS-RequestId`, cart reuse on retry, writes retried only on 429,
  interrupted PATCHes flagged `NeedsReconciliation`.
- Order statuses Provisioning/Provisioned/ProvisioningFailed; cancellation order lines; migration `NceProvisioning`.
- Portal: provisioning panel (dry run / live) with operation log; cancellation requests from subscriptions.
- Simulator: carts, checkout, subscription GET/PATCH. Tests: 98 API, 17 web.

## [Unreleased] — Guatemala

### Changed
- Market GT for Partner Center catalog and organizations; customer sync aligns country of linked organizations.
- Local currency is optional (`Marketplace:LocalCurrency`); Guatemala runs USD-only. `PriceQuote` and orders expose
  `localCurrency`/`unitPriceLocal`/`totalLocal` (migration `LocalCurrencyGeneralization` renames `TotalCop`).
- Portal formats in es-GT / America/Guatemala and only shows local-currency columns when configured.
- API keeps one replica by default so background syncs complete.

## [Unreleased] — Sprint 3 (portal)

### Added
- Self-service portal (Next.js): Entra sign-in with MSAL (PKCE), runtime config endpoint, white-label brand,
  role-based navigation, catalog with USD/COP prices, draft cart, order history and detail with workflow actions,
  subscription quantity-change requests, partner approval queue.
- API: `GET /api/v1/me`, cross-organization partner review queue, CORS restricted to configured origins, `createdBy` on orders.
- Bicep/workflow: portal runtime settings, API CORS origin, `/api/config` smoke test.
- `scripts/register-portal-app.sh` (SPA registration and API scope; not yet executed).
- Web tests with Vitest (16) in CI; API tests now 65.

## [Unreleased] — Sprint 3

### Added
- Internal marketplace catalog (categories, items) separated from Partner Center identifiers; publishing requires a synced Partner Center mapping.
- Pricing: default and customer-specific margins or fixed prices; USD/COP with immutable, dated exchange rates.
- Orders as purchase requests: draft cart, submit, customer approval (segregation of duties), partner review, reject with reason, cancel.
- Prices and FX frozen at submission; optimistic concurrency on every transition.
- Self-service quantity-change requests with NCE reduction-window pre-check.
- Policies ManageCatalog and ManageFinance; migration `MarketplaceCatalogAndOrders`.
- 61 tests (pricing and workflow unit tests, marketplace API tests).

## Sprint 2

### Added
- Read-only Partner Center REST client (customers, subscriptions, products) with continuation paging,
  retry/backoff honoring Retry-After, MS-RequestId/MS-CorrelationId, and a GET-only guard.
- App-only auth via Azure.Identity (managed identity / federation; client secret only for local dev).
- Idempotent sync of customers → organizations, subscriptions and product catalog; background worker; sync run tracking.
- Endpoints: start/list/get sync runs, organization subscriptions (tenant-isolated), Partner Center product search.
- Migration `PartnerCenterReadOnlySync`.
- Partner Center simulator for tests (synthetic data only); 37 tests total.

### Changed
- Tests use a temporary SQLite file per host instead of a shared in-memory connection.

## Sprint 1

### Added
- Entra ID JWT authentication (config validated at startup) and authenticated-by-default fallback policy.
- RBAC: PlatformAdmin, PartnerOperator, FinanceAnalyst app roles; CustomerAdmin/CustomerUser via memberships.
- Tenant isolation through EF Core global query filters (cross-tenant reads return 404).
- PostgreSQL persistence (EF Core 10 / Npgsql), `InitialCreate` migration: organizations, memberships, audit entries.
- Audit trail, soft delete and optimistic concurrency (409 on stale updates).
- Organizations API: list (paged), get, create, update, soft delete, add member.
- `/health/ready` database readiness check, correlation IDs, JSON logging, per-user rate limiting.
- 22 integration tests; CI job running them on PostgreSQL 17 with migrations and pending-model-change check.

### Changed
- `/api/v1/catalog` now requires authentication.

## Sprint 0

### Fixed
- `infra/main.bicep`: syntax error (BCP236) that broke infrastructure validation.
- `infra/main.bicep`: Key Vault name exceeded 24-character limit.
- Web lint: added ESLint 9 flat config.

### Added
- API integration test project (xUnit + WebApplicationFactory), 3 tests.
- `CspCommerceHub.slnx`, `global.json` (.NET 10), `nuget.config`, `.editorconfig`, `.gitattributes`.
- `apps/web/package-lock.json` for reproducible builds.
- CI: format check, tests, vulnerable package audit, lint, typecheck, production npm audit.
- Docs: baseline assessment, backlog, threat model, ADR log.
