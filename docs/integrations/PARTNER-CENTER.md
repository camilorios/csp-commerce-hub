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
| Disponibilidades de un SKU (PROV-AVAIL-01) | `GET /v1/products/{productId}/skus/{skuId}/availabilities?country={cc}`: antes de cada compra y en la sync de productos | App o App+User |

No se usa el SDK .NET de Partner Center (ver ADR 0002).

## Pipeline HTTP

`ReadOnlyGuardHandler` → `RetryHandler` → `PartnerCenterAuthHandler` → red.

- **Solo lectura**: cualquier método distinto de GET lanza excepción antes de salir del proceso.
- **Reintentos**: 429, 408, 500, 502, 503 y 504, y errores de red. Backoff exponencial con *full jitter*; respeta `Retry-After`; tope de `MaxRetryDelay`; `MaxRetries` = 5.
- **Autenticación**: token solo de aplicación (scope `https://api.partnercenter.microsoft.com/.default`) vía Azure.Identity. Usa `DefaultAzureCredential` (identidad gestionada o federación) y, en desarrollo local, `ClientSecret` desde user secrets o Key Vault. Los tokens nunca se registran en logs.
- **Trazabilidad**: `MS-RequestId` nuevo en cada intento; `MS-CorrelationId` = id de la ejecución de sync.
- **Paginación**: sigue `links.next` con sus cabeceras y detecta enlaces repetidos para evitar bucles infinitos.
- **Errores**: `PartnerCenterException` con estado HTTP, código de error de Partner Center, su descripción (PROV-AVAIL-01) y request ID. No incluye el resto del cuerpo de la respuesta.

## Sincronización

| Tipo | Clave de idempotencia | Comportamiento |
|------|------------------------|----------------|
| `customers` | `Organization.PartnerCenterTenantId` = customer id | Crea o renombra; el país se toma de `DefaultCountryCode` porque la lista no lo incluye |
| `subscriptions` | `PartnerCenterSubscriptionId` | Crea o actualiza; marca `MissingFromSourceSince` si desaparece. Un fallo por cliente (p. ej. 403) no detiene el resto → `CompletedWithErrors` |
| `products` | `(ProductId, Country, TargetView)` | Espejo del catálogo, separado del catálogo interno del marketplace |
| `catalog` (CATALOG-SYNC-01) | `(ProductId, SkuId, TermDuration, BillingCycle)` del ítem | Ítems del marketplace: disponibilidad vigente, nombre y costo de Microsoft; marca los que ya no se ofrecen y agrega ofertas nuevas como borradores (CATALOG-SYNC-02: solo los términos y ciclos de `PartnerCenter:CatalogDraftTermCycles`, por defecto `P1Y/monthly,P1M/monthly`). Ver [`MARKETPLACE.md`](MARKETPLACE.md#catálogo-sincronizado-desde-partner-center-catalog-sync-01) |

- Solo una ejecución activa por tipo (409 si ya hay otra en curso).
- Repetir una sync sin cambios no produce escrituras ni entradas de auditoría (verificado por prueba).
- El worker se ejecuta como `SystemActor` (ve todos los tenants, actor nulo en la auditoría).

## Paralelismo de la sync de suscripciones

`PartnerCenter:SubscriptionSyncParallelism` (por defecto 4, máximo 16): las suscripciones de varios clientes se consultan a la vez y las escrituras en la BD siguen siendo secuenciales. Con la latencia observada (unos 4 s por cliente), 878 clientes pasan de unos 42 minutos a unos 11 minutos con paralelismo 4 (estimación lineal, pendiente de medir en vivo). Los 429 se siguen manejando con reintentos y `Retry-After`.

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

## Conexión con el tenant de producción (aprobada por el propietario el 2026-10-19)

El propietario aprobó la opción B: conectar con el tenant CSP de producción en modo **solo lectura**, copiar datos de clientes a dev y validar primero con un **cliente de prueba**.

| # | Paso | Responsable |
|---|------|-------------|
| 1 | `TEST_TENANT_IDS=<tenant-cliente-prueba> bash scripts/setup-partner-center-app.sh`: crea la app `csp-commerce-hub-partnercenter-dev` con el permiso `user_impersonation` de Partner Center y consentimiento, añade la credencial federada que confía en `id-cspch-dev-api` (sin secretos) y define las variables `PARTNER_CENTER_*` (con `ENABLED=false`). | Admin de Entra |
| 2 | Partner Center → Configuración de la cuenta → Administración de aplicaciones → *Agregar aplicación nativa existente* → la app del paso 1. | Admin global o agente administrador de Partner Center |
| 3 | `gh variable set PARTNER_CENTER_ENABLED -e dev -b true` y ejecutar `deploy-dev.yml`. | Operador |
| 4 | En el portal → **Partner Center**: ejecutar las syncs `Clientes`, después `Suscripciones` (solo del cliente de prueba, por la allowlist) y por último `Catálogo`. | PlatformAdmin / PartnerOperator |
| 5 | Revisar contadores y errores (en la página o en App Insights). Vaciar `PARTNER_CENTER_TEST_TENANT_IDS` para sincronizar las suscripciones de todos los clientes. | Operador |

**Autenticación**: `ClientAssertionCredential`. El token de la identidad administrada (audiencia `api://AzureADTokenExchange`) actúa como aserción del cliente de la app registrada. No se usa el secreto de cliente en Azure: solo se acepta `ClientSecret` en desarrollo local, mediante user secrets.

**Riesgos**:
- La sync de clientes copia **todos** los clientes (nombre y tenant ID) a dev.
- La allowlist solo limita las suscripciones.
- Que la credencial federada funcione con los tokens solo-app de Partner Center está **pendiente de verificar en vivo**. Si falla, la alternativa es un certificado en Key Vault.

## Validación en vivo (2026-10-19)

- Tenant del partner `8df36837-…` (CSP Guatemala, partner ID 2502158), app `45a107f5-…` con credencial federada `csp-commerce-hub-api-dev` para la identidad `id-cspch-dev-api`. Sin secretos.
- Allowlist de suscripciones: cliente de prueba `cdffd03c-b908-4c9a-adeb-d236db4e6614`.
- Ejecuciones lanzadas desde el portal por un PlatformAdmin:

| Sync | Estado | Leídos | Creados | Fallidos |
|------|--------|--------|---------|----------|
| Clientes | Succeeded | 878 | 878 | 0 |
| Suscripciones (solo el cliente de prueba) | Succeeded | 8 | 8 | 0 |
| Productos (CO: OnlineServices y MicrosoftAzure) | Succeeded | 223 | 223 | 0 |

- Logs del API: sin reintentos, sin throttling (429) y sin excepciones.
- Pendiente: el catálogo se sincronizó para **CO** (valor por defecto). Para Guatemala hay que añadir `PartnerCenter:CatalogCountries = GT` y la moneda local (GTQ) en precios. Lo mismo aplica a `DefaultCountryCode` de las organizaciones creadas (hoy `CO`).
