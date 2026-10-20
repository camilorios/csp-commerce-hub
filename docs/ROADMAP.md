# Delivery roadmap

## Sprint 0 — Foundation
- [x] Repository skeleton, sample read-only API, basic portal, CI workflow
- [x] Validate CI results and add automated tests
- [x] Audit upstream source and licenses (see docs/audit/BASELINE-ASSESSMENT.md)
- [x] Initial threat model (docs/architecture/THREAT-MODEL.md); detailed authorization design in Sprint 1

## Sprint 1 — Identity and data
- [x] Entra ID authentication, roles, tenant isolation (code + tests; app registration pending approval)
- [x] PostgreSQL schema and migrations
- [x] Health checks, correlation IDs, structured logging, rate limiting, integration test harness
- [ ] OpenTelemetry/Application Insights export (needs deployed resource)
- [ ] Web sign-in (MSAL) — moved to Sprint 3 with the self-service UI

## Sprint 2 — Partner Center read-only
- [x] App-only authentication, throttling/retry, pagination, correlation IDs (simulator-tested)
- [x] Customer, subscription and product catalog synchronization (idempotent)
- [x] Read-only guard: no Partner Center mutations possible
- [ ] Live validation against Partner Center (needs approved app registration)
- [ ] Service Bus queue and scheduled sync

## Sprint 3 — Marketplace
- [x] Internal catalog, categories, Partner Center mapping (backend)
- [x] Price rules: margins, customer prices, USD/COP with dated rates
- [x] Cart/order drafts, customer and partner approvals, self-service quantity requests
- [x] Self-service UI (Next.js + MSAL) — sign-in pending SPA registration approval
- [ ] Notifications

## Sprint 4 — NCE orders
- [x] Purchases, quantity changes and cancellations with validated NCE rules (simulator)
- [x] Idempotency, approvals, dry run, write guard and allowlist
- [ ] First live write on the test customer (needs explicit owner authorization)
- [ ] Upgrades, auto-renew toggle, trial conversion, async provisioning status

## Sprint 5 — Reconciliation and invoicing
- [x] ADR 0003 billing engine (native; ERP/FEL by contract; DIAN → FEL Guatemala)
- [x] Billed reconciliation ingestion (Graph v2, simulator), re-billing, statements, profitability, ERP export contract
- [ ] Live ingestion (needs Graph PartnerBilling.Read.All approval)
- [ ] FEL certifier selection and integration; customer tax IDs (NIT)
- [ ] Unbilled / daily usage, notifications

## Sprint 6 — Production readiness
- [x] Security hardening (headers, analyzers, Dependabot), startup recovery, alerts, runbook, backup/restore procedure
- [x] Production release workflow with approvals (not executed)
- [ ] Private networking (requires recreating the Container Apps environment), dedicated least-privilege identities
- [ ] Restore drill, authenticated capacity test, Service Bus workers, subscription-sync parallelism (PC-04)
- See docs/operations/PRODUCTION-READINESS.md
