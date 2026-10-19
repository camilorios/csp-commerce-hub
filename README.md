# CSP Commerce Hub

Modern open-source foundation for Microsoft CSP Direct Bill commerce, customer self-service, and reconciliation.

> Status: Sprint 0 foundation. No live Partner Center provisioning, billing, or production deployment is enabled.

## Architecture
- `apps/api`: ASP.NET Core API with health and read-only sample catalog.
- `apps/web`: Next.js customer portal starter.
- `docs`: roadmap, migration analysis, and deployment plan.
- `.github/workflows`: build and security checks.

## Local development
Prerequisites: .NET 10 SDK and Node.js 22+.

```bash
dotnet test CspCommerceHub.slnx
dotnet run --project apps/api/CspCommerce.Api.csproj
cd apps/web && npm ci && npm run dev
```

API: http://localhost:5080 (configure with ASPNETCORE_URLS if necessary). Web: http://localhost:3000.

## Security
Never commit Partner Center secrets, tokens, tenant identifiers, customer PII, or billing exports. Production integrations require Entra ID auth, tenant isolation, least privilege, audit logs, and idempotency.

## Upstream
Inspired by https://github.com/microsoft/Partner-Center-Storefront. No upstream source code has been copied into this repository yet. Audit its licensing and dependencies before reuse.
