# Delivery roadmap

## Sprint 0 — Foundation
- [x] Repository skeleton, sample read-only API, basic portal, CI workflow
- [ ] Validate CI results and add automated tests
- [ ] Audit upstream source and licenses
- [ ] Threat model, tenant boundaries, authorization design

## Sprint 1 — Identity and data
- Entra ID authentication, roles, tenant isolation
- PostgreSQL schema and migrations
- Observability and integration test harness

## Sprint 2 — Partner Center read-only
- Secure delegated authentication, throttling, pagination
- Customer and subscription synchronization
- No production mutations without approval and safeguards

## Sprint 3 — Marketplace
- Catalog, price rules, cart, customer approvals

## Sprint 4 — NCE orders
- Idempotent provisioning, renewal restrictions, cancellation windows

## Sprint 5 — Reconciliation and invoicing
- Azure usage ingestion, invoice matching, ERP/DIAN connector

## Sprint 6 — Production readiness
- Load testing for 1,000+ customers, disaster recovery, security review
