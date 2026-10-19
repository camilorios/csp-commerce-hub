# Changelog

## [Unreleased] — Sprint 0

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
