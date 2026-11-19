# CSP Commerce Hub

Plataforma de comercio para un partner **Microsoft CSP Direct Bill**: marketplace de autoservicio para los clientes, consola del partner, ciclo de vida NCE, aprovisionamiento en Partner Center, conciliación de la facturación y soporte con asistente de IA, casos L1 y conector ITSM.

> **Estado: Sprint 6+ (preparación para producción).** La API, el portal y la infraestructura están desplegados en el entorno `dev` de Azure. La producción **no** está habilitada: las escrituras en Partner Center están deshabilitadas por defecto (`Disabled` o `DryRun`; `Live` solo con allowlist de tenants y autorización explícita), y quedan pendientes de seguridad (ver [Pendientes de seguridad](#pendientes-de-seguridad)). Detalle en [PRODUCTION-READINESS.md](docs/operations/PRODUCTION-READINESS.md) y cambios recientes en [CHANGELOG.md](docs/CHANGELOG.md).

## Arquitectura

```mermaid
flowchart LR
    subgraph Usuarios
        C[Cliente<br/>CustomerAdmin / CustomerUser]
        P[Staff del partner<br/>PlatformAdmin · PartnerOperator · FinanceAnalyst]
    end
    subgraph Azure Container Apps
        W[Portal Next.js 16<br/>React 19 · MSAL · TanStack Query]
        A[API ASP.NET Core .NET 10<br/>minimal APIs · monolito modular]
        J[Job de migración<br/>--migrate-only]
    end
    E[(Microsoft Entra ID<br/>multi-tenant)]
    DB[(Azure PostgreSQL 17<br/>auth solo Entra)]
    PC[Partner Center API]
    G[Microsoft Graph<br/>facturación y correo]
    AI[Microsoft Foundry<br/>Claude · asistente de soporte]
    IT[ITSM<br/>webhook o ServiceNow]
    C & P --> W
    W -- token de acceso --> A
    W -. inicio de sesión .-> E
    A -. valida emisor y roles .-> E
    A --> DB
    J --> DB
    A -- sincronización / aprovisionamiento NCE --> PC
    A -- conciliación y notificaciones --> G
    A -- chat de soporte --> AI
    A -- casos L2 / L3 --> IT
```

- `apps/api`: API ASP.NET Core (.NET 10, EF Core + PostgreSQL). Módulos `Organizations`, `Marketplace`, `PartnerCenter`, `Provisioning`, `Billing`, `Notifications`, `Support`, `Security`, `Operations`. Contrato OpenAPI en [`apps/api/openapi/v1.json`](apps/api/openapi/v1.json).
- `apps/web`: portal Next.js 16 (App Router) con MSAL, TanStack Query y cliente TypeScript generado del contrato OpenAPI.
- `infra`: Bicep (Container Apps, PostgreSQL Flexible Server, Key Vault, Log Analytics, alertas).
- `tests/CspCommerce.Api.Tests`: pruebas de la API con SQLite y, en CI, contra PostgreSQL real con las migraciones.
- `.github/workflows`: CI (formato, build, pruebas, lint, tipos, auditorías), validación de infraestructura y despliegues.

## Capacidades

**Clientes (portal)**
- Marketplace con variantes agrupadas por producto, detalle, comparador y recomendaciones por caso de uso; estado en la URL.
- Carrito por usuario con subtotales por ciclo de facturación y estimado mensual; envío con resumen final.
- Flujo de aprobación: el pedido de un usuario lo aprueba un administrador de su empresa y después el partner.
- Suscripciones NCE: subir, bajar o cancelar respetando la ventana de cancelación (con revalidación en vivo de las licencias recientes).
- Estados de cuenta y línea de tiempo de cada pedido.
- **Chat de soporte flotante**: un asistente responde sobre licenciamiento de Microsoft, la administración del tenant de Microsoft 365 (Outlook, Teams, OneDrive, Entra ID, Defender, Purview y DLP, Copilot, Power Platform, Dynamics 365, Power BI, Fabric) y Azure, citando la documentación oficial. Si no lo resuelve, abre un caso y un agente del partner continúa en el mismo chat ([SUPPORT-01](docs/integrations/SUPPORT.md)).

**Partner (consola)**
- Organizaciones y acceso automático de los Administradores globales de cada tenant cliente (ACCESS-AUTO-01, [detalle](docs/integrations/CUSTOMER-ACCESS.md)).
- Catálogo: ítems, categorías, precios por cliente, listas de precios de Partner Center, guarda contra precios bajo costo con justificación auditada.
- Revisión y aprobación de pedidos, aprovisionamiento idempotente (`DryRun`/`Live` con allowlist de tenants).
- **Soporte**: bandeja de los casos que el chat no resolvió (L1), respuesta al cliente en el mismo hilo, notas internas, y escalamiento a L2 y L3 hacia la herramienta ITSM (webhook firmado o ServiceNow).
- Notificaciones por correo (Graph) y Teams de pedidos, estados de cuenta y casos de soporte nuevos.
- Sincronización con Partner Center (clientes, suscripciones, productos), automática y casi en línea para «Mis suscripciones» ([SYNC-ONLINE-01](docs/integrations/ONLINE-SYNC.md)), conciliación de facturación y rentabilidad.

**Plataforma**
- Entra ID multi-tenant con validación explícita del emisor; los roles del partner solo se aceptan del tenant propio y se falla cerrado si falta `tid`.
- Aislamiento por organización con filtros globales de EF y Row-Level Security de PostgreSQL, concurrencia optimista, auditoría e idempotencia.
- Rate limiting por usuario, cabeceras estrictas, recuperación del trabajo interrumpido tras un reinicio.

## Ejecutar en local con Docker Compose

Requisitos: Docker con Compose v2.

```bash
docker compose up --build
```

| Servicio | URL | Notas |
|----------|-----|-------|
| Portal | http://localhost:3000 | `next dev` con recarga en caliente |
| API | http://localhost:5080 | OpenAPI navegable en http://localhost:5080/scalar |
| PostgreSQL 17 | `localhost:5432` | usuario `cspch`, base `cspch_dev`, contraseña solo local en `docker-compose.yml` |

Al arrancar en `Development`, la API aplica las migraciones y carga **datos semilla de desarrollo** (`Database:SeedDevData=true`): la organización *Contoso Demo S.A.*, un catálogo de Microsoft 365 con complementos y los planes de servicios administrados Business, Enterprise y VIP (por porcentaje del estado de cuenta, para Microsoft 365 y Azure), y dos suscripciones (una dentro y otra fuera de la ventana de cancelación). Todos los datos son ficticios. `docker compose down -v` borra la base y la semilla vuelve a cargarse.

### Inicio de sesión simulado (solo Development/Test)

El stack local no necesita Entra ID: la API corre con `Auth:Mode=Dev` y el portal con `PORTAL_AUTH_MODE=dev`. En la portada eliges un usuario de prueba y cada llamada lleva `Authorization: Bearer dev.<usuario>`; la API emite los mismos claims que Entra (`oid`, `tid`, `roles`, y `wids` para los usuarios cliente), así que el aislamiento y los permisos se comportan igual que en producción.

| Usuario | Rol |
|---------|-----|
| `partner-admin` | Partner · PlatformAdmin |
| `partner-operator` | Partner · PartnerOperator |
| `finance` | Partner · FinanceAnalyst |
| `customer-admin` | Contoso Demo · Administradora global (`wids`), `CustomerAdmin` |
| `customer-user` | Contoso Demo · sin Administrador global: ve «No puedes entrar al portal» (ACCESS-AUTO-01) |
| `customer-new` | Contoso Demo · Administradora global sin membresía sembrada: entra automáticamente |

Guardas: la API **no arranca** con `Auth:Mode=Dev` fuera de los entornos `Development`, `Testing` o `Test` (prueba `DevAuthModeTests`), y el portal rechaza `PORTAL_AUTH_MODE=dev|test` en un servidor de producción (`next start` o la imagen del contenedor). La semilla solo corre en `Development`. El portal muestra un aviso permanente mientras el modo simulado está activo.

### Chat de soporte en local

Sin configuración extra el chat funciona como formulario guiado: cada conversación abre un caso que se atiende en **Consola del partner → Soporte** (entra como `partner-operator`). El asistente usa Claude desplegado en un recurso de **Microsoft Foundry**. Para probarlo, pasa el nombre del recurso y su clave al servicio `api`:

```bash
Support__Assistant__FoundryResource=<nombre del recurso> Support__Assistant__ApiKey=<clave del recurso> docker compose up --build
```

(o exporta la variable antes de `dotnet run`). El conector ITSM se prueba con cualquier receptor de webhooks: `Support__Itsm__Enabled=true` y `Support__Itsm__Url=https://…`. Todas las opciones, el formato del webhook y lo que se envía al modelo están en [SUPPORT.md](docs/integrations/SUPPORT.md).

### Sin Docker

Requisitos: .NET 10 SDK, Node.js 22+ y un PostgreSQL 17 local.

```bash
# API (http://localhost:5080)
ASPNETCORE_ENVIRONMENT=Development ASPNETCORE_URLS=http://localhost:5080 \
ConnectionStrings__Postgres="Host=localhost;Port=5432;Database=cspch_dev;Username=cspch;Password=<local>" \
Database__MigrateOnStartup=true Database__SeedDevData=true Auth__Mode=Dev \
Authentication__EntraId__TenantId=00000000-0000-4000-8000-00000000d001 Authentication__EntraId__Audience=api://csp-commerce-hub-local \
dotnet run --project apps/api --no-launch-profile

# Portal (http://localhost:3000)
cd apps/web && npm ci && PORTAL_AUTH_MODE=dev PORTAL_API_BASE_URL=http://localhost:5080 npm run dev
```

Para usar Entra ID real en local, omite `Auth__Mode` y `PORTAL_AUTH_MODE` y sigue [OIDC-SETUP.md](docs/OIDC-SETUP.md).

### Pruebas

```bash
dotnet format CspCommerceHub.slnx --verify-no-changes
dotnet test CspCommerceHub.slnx                      # SQLite; CSPCH_TEST_POSTGRES=<cadena> para PostgreSQL
cd apps/web && npm run lint && npx tsc --noEmit && npx vitest run
cd apps/web && E2E_POSTGRES="Host=localhost;Port=5432;Database=cspch_e2e;Username=cspch;Password=<local>" npm run e2e   # Playwright + axe
```

Estrategia completa en [TEST-STRATEGY.md](docs/testing/TEST-STRATEGY.md).

## Documentación

- Arquitectura: [solución](docs/architecture/SOLUTION-ARCHITECTURE.md), [seguridad](docs/architecture/SECURITY-ARCHITECTURE.md), [modelo de amenazas](docs/architecture/THREAT-MODEL.md), [modelo de datos](docs/architecture/DATA-MODEL.md), [portal](docs/architecture/PORTAL.md) y [ADRs](docs/architecture/adr/README.md).
- Integraciones: [Partner Center](docs/integrations/PARTNER-CENTER.md), [ciclo de vida NCE](docs/integrations/NCE-LIFECYCLE.md), [marketplace](docs/integrations/MARKETPLACE.md), [facturación y FEL](docs/integrations/BILLING-AND-FEL.md), [sincronización en línea](docs/integrations/ONLINE-SYNC.md), [notificaciones](docs/integrations/NOTIFICATIONS.md), [soporte, asistente e ITSM](docs/integrations/SUPPORT.md).
- Despliegue: [Azure](docs/deployment/AZURE-DEPLOYMENT.md), [OIDC](docs/OIDC-SETUP.md), [decisiones](docs/DEPLOYMENT-DECISIONS.md).
- Operación: [preparación para producción](docs/operations/PRODUCTION-READINESS.md), [runbook](docs/operations/RUNBOOK.md).
- Producto: [guía de usuario](docs/USER-GUIDE.md), [roadmap](docs/ROADMAP.md), [backlog](docs/BACKLOG.md), [changelog](docs/CHANGELOG.md).

## Pendientes de seguridad

Siguen abiertos y **no** deben darse por cerrados (fuente: [PRODUCTION-READINESS.md](docs/operations/PRODUCTION-READINESS.md)):

- ❌ App dedicada de **mínimo privilegio** para Partner Center y Graph (hoy se usa una app compartida con permisos amplios).
- ❌ **Identidad de despliegue** con alcance solo al grupo de recursos (hoy tiene Contributor en la suscripción, SEC-04).
- ❌ **Red privada**: PostgreSQL y Key Vault con private endpoints y Container Apps en VNet (requiere recrear el entorno).
- ❌ **Revisores obligatorios** en los environments `dev` y `prod` de GitHub.
- ❌ CodeQL o alternativa (Semgrep OSS) en CI.
- 🟡 CSP del portal con `script-src 'unsafe-inline'`: pasar a nonces y fijar `connect-src` al origen exacto de la API en producción.

Nunca subas secretos de Partner Center, claves de Microsoft Foundry o del ITSM, tokens, identificadores de tenants reales, datos personales de clientes ni exportaciones de facturación.

## Origen

Inspirado en [Partner-Center-Storefront](https://github.com/microsoft/Partner-Center-Storefront). No se ha copiado código de ese repositorio ([ADR 0002](docs/architecture/adr/0002-no-upstream-code-reuse.md)).
