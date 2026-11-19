# Modelo de datos

PostgreSQL + EF Core 10 (Npgsql). Migraciones en `apps/api/Persistence/Migrations`.

```mermaid
erDiagram
  organizations ||--o{ organization_memberships : has
  organizations {
    uuid Id PK
    varchar Name "<=200"
    char CountryCode "ISO alpha-2"
    uuid PartnerCenterTenantId "UNIQUE, nullable"
    varchar Status "Active|Suspended"
    uuid ConcurrencyStamp
    bool IsDeleted
  }
  organization_memberships {
    uuid Id PK
    uuid OrganizationId FK
    uuid UserObjectId "Entra oid"
    varchar Role "CustomerAdmin|CustomerUser"
    varchar Origin "Manual|AutoGlobalAdmin (ACCESS-AUTO-01)"
    timestamptz LastSignInAt
    bool IsGlobalAdmin
    varchar RevokedReason
  }
  audit_entries {
    bigint Id PK
    timestamptz OccurredAt
    uuid ActorObjectId
    varchar Action
    varchar EntityType
    uuid EntityId
    varchar ChangedProperties
    varchar CorrelationId
    uuid TenantId "ACCESS-AUTO-01"
    varchar Reason "ACCESS-AUTO-01"
  }
```

## Sprint 2 — Partner Center (solo lectura)

| Tabla | Clave única | Notas |
|-------|-------------|-------|
| `customer_subscriptions` | `PartnerCenterSubscriptionId` | Pertenece a un tenant (`OrganizationId`, filtro por membresía); `MissingFromSourceSince` |
| `partner_center_products` | `(ProductId, Country, TargetView)` | Global, solo para el personal del partner |
| `sync_runs` | — | Estado, contadores, error saneado |

## Sprint 3 — Marketplace

| Tabla | Clave única | Notas |
|-------|-------------|-------|
| `product_categories` | `Slug` | |
| `catalog_items` | `Sku` | Costo y margen (decimal 18,4 / 9,4); mapeo a Partner Center interno |
| `customer_prices` | `(OrganizationId, CatalogItemId)` | Tenant-owned; margen o precio fijo |
| `exchange_rates` | `(From, To, EffectiveDate)` | Inmutable por fecha |
| `orders` | `Number` | Tenant-owned; estados del flujo; totales y TRM congelados al enviar |
| `order_lines` | — | `NewSubscription` / `QuantityChange` (FK a `customer_subscriptions`) |

## Convenciones

- Todas las entidades heredan de `Entity`: `Id`, `ConcurrencyStamp` (token de concurrencia), `CreatedAt/By`, `UpdatedAt/By`, `IsDeleted`, `DeletedAt/By`.
- **Soft delete**: `Remove()` se convierte en `IsDeleted = true`; filtros globales ocultan las filas borradas.
- **Integridad**: FK `organization_memberships → organizations` con `RESTRICT`; únicos en `PartnerCenterTenantId` y `(OrganizationId, UserObjectId)`.
- **Auditoría**: escrita en la misma transacción que el cambio.
- Enums persistidos como texto.

## Gestión de migraciones

```bash
dotnet tool restore
dotnet ef migrations add <Nombre> -p apps/api -o Persistence/Migrations
dotnet ef migrations script --idempotent -p apps/api
```

CI verifica que no haya cambios de modelo sin migración (`has-pending-model-changes`) y aplica las migraciones sobre PostgreSQL 17 antes de ejecutar las pruebas.

## Limitaciones conocidas

- El índice único de membresías incluye filas eliminadas: el acceso automático (ACCESS-AUTO-01) reactiva la misma fila cuando un Administrador global vuelve; la fila guarda `Origin` (`Manual`/`AutoGlobalAdmin`), `LastSignInAt`, `IsGlobalAdmin` y `RevokedReason`.
- Cifrado de columnas sensibles y procedimiento de backup/restore: Sprint 6 / INF-01.
