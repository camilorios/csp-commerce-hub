# Integración con Microsoft Partner Center

Estado: Sprint 2 — **solo lectura**, probada contra un simulador. **No se ha conectado a Partner Center real**: falta un registro de aplicación aprobado.

## Arquitectura

```mermaid
sequenceDiagram
  participant Op as PartnerOperator
  participant API
  participant DB as PostgreSQL
  participant W as SyncWorker
  participant PC as Partner Center REST v1
  Op->>API: POST /api/v1/partner-center/sync/{kind}
  API->>DB: SyncRun (Pending)
  API-->>Op: 202 Accepted + Location
  API->>W: encola run id
  W->>DB: Running
  loop páginas (links.next + MS-ContinuationToken)
    W->>PC: GET (Bearer, MS-RequestId, MS-CorrelationId=run id)
    PC-->>W: colección
    W->>DB: upsert idempotente + auditoría
  end
  W->>DB: Succeeded / CompletedWithErrors / Failed
```

## Operaciones usadas (verificadas en Microsoft Learn el 2026-10-19)

| Operación | Request | Auth |
|-----------|---------|------|
| Listar clientes | `GET /v1/customers?size={n}`; siguiente página por `links.next` con cabecera `MS-ContinuationToken` | App o App+User |
| Suscripciones de un cliente | `GET /v1/customers/{customer-tenant-id}/subscriptions` | App o App+User |
| Productos por país | `GET /v1/products?country={cc}&targetView={view}` (`OnlineServices` incluye NCE; `MicrosoftAzure`) | App o App+User |

No se usa el SDK .NET de Partner Center (ver ADR 0002).

## Pipeline HTTP

`ReadOnlyGuardHandler` → `RetryHandler` → `PartnerCenterAuthHandler` → red.

- **Solo lectura**: cualquier método distinto de GET lanza excepción antes de salir del proceso.
- **Reintentos**: 429, 408, 500, 502, 503 y 504, y errores de red. Backoff exponencial con *full jitter*; respeta `Retry-After`; tope de `MaxRetryDelay`; `MaxRetries` = 5.
- **Autenticación**: token solo de aplicación (scope `https://api.partnercenter.microsoft.com/.default`) vía Azure.Identity. Usa `DefaultAzureCredential` (identidad gestionada o federación) y, en desarrollo local, `ClientSecret` desde user secrets o Key Vault. Los tokens nunca se registran en logs.
- **Trazabilidad**: `MS-RequestId` nuevo en cada intento; `MS-CorrelationId` = id de la ejecución de sync.
- **Paginación**: sigue `links.next` con sus cabeceras y detecta enlaces repetidos para evitar bucles infinitos.
- **Errores**: `PartnerCenterException` con estado HTTP, código de error de Partner Center y request ID. No incluye cuerpos de respuesta.

## Sincronización

| Tipo | Clave de idempotencia | Comportamiento |
|------|------------------------|----------------|
| `customers` | `Organization.PartnerCenterTenantId` = customer id | Crea o renombra; el país se toma de `DefaultCountryCode` porque la lista no lo incluye |
| `subscriptions` | `PartnerCenterSubscriptionId` | Crea o actualiza; marca `MissingFromSourceSince` si desaparece. Un fallo por cliente (p. ej. 403) no detiene el resto → `CompletedWithErrors` |
| `products` | `(ProductId, Country, TargetView)` | Espejo del catálogo, separado del catálogo interno del marketplace |

- Solo una ejecución activa por tipo (409 si ya hay otra en curso).
- Repetir una sync sin cambios no produce escrituras ni entradas de auditoría (verificado por prueba).
- El worker se ejecuta como `SystemActor` (ve todos los tenants, actor nulo en la auditoría).

## Endpoints

| Endpoint | Política |
|----------|----------|
| `POST /api/v1/partner-center/sync/{customers\|subscriptions\|products}` | PlatformAdmin, PartnerOperator |
| `GET /api/v1/partner-center/sync/runs[/{id}]` | PlatformAdmin, PartnerOperator |
| `GET /api/v1/organizations/{id}/subscriptions` | Autenticado + aislamiento de tenant |
| `GET /api/v1/partner-center/products?country&targetView&search&page&pageSize` | Personal del partner |

## Configuración (`PartnerCenter`)

`Enabled` (false por defecto → 503), `TenantId`, `ClientId`, `ClientSecret` (solo en local), `BaseUrl`, `CustomerPageSize`, `MaxRetries`, `RetryBaseDelay`, `MaxRetryDelay`, `RequestTimeout`, `DefaultCountryCode`, `CatalogCountries`, `CatalogTargetViews`.

## Pendiente y riesgos

- **Requiere aprobación**: registro de aplicación en el tenant del partner, consentimiento de Partner Center y primera ejecución contra el entorno real o de integración (sandbox).
- La cola es en proceso (Channel): las ejecuciones `Pending` o `Running` se pierden si el proceso se reinicia. Migrar a Service Bus y recuperar ejecuciones huérfanas (backlog PC-03).
- No se han verificado los límites de throttling reales; los valores de reintento son conservadores.
- La sync de suscripciones recorre los clientes de forma secuencial; con 1000+ clientes conviene añadir paralelismo acotado (PC-04).
- La sincronización programada (cron) está pendiente.
- Escrituras NCE: Sprint 4, con reglas validadas y aprobación explícita.
