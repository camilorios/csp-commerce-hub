# Changelog

## [Unreleased] — Sprint 1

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
