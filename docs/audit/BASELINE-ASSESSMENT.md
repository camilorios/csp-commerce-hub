# Evaluación de línea base — Sprint 0

- **Fecha:** 2026-10-19
- **Repositorio:** `alberperez/csp-commerce-hub` (privado), rama por defecto `main`
- **Commit base auditado:** `2b65f683785b9cbf749c2b152432c57a33ecfe77`
- **Rama de trabajo:** `chore/sprint-0-baseline-audit`

## 1. Resumen ejecutivo

El repositorio es un **esqueleto inicial** (21 archivos versionados): una API ASP.NET Core mínima (`/health` y un catálogo de muestra), una página Next.js estática, Bicep parcial y tres workflows. No existe lógica de negocio, autenticación, persistencia, integración con Partner Center ni pruebas automatizadas.

Hallazgos más relevantes:

| # | Severidad | Hallazgo | Estado |
|---|-----------|----------|--------|
| F-01 | Alta | `infra/main.bicep` no compila (error BCP236, línea 13). El workflow *Validate Azure infrastructure* falla desde su creación (run 39095460163). | **Corregido** en esta rama |
| F-02 | Alta | El nombre del Key Vault (`kv-cspch-dev-<13 chars>` = 26) excede el máximo de 24 caracteres; el despliegue habría fallado. | **Corregido** (`take(uniqueSuffix, 8)`) |
| F-03 | Media | Sin pruebas automatizadas; CI solo compila. | **Corregido**: proyecto xUnit con 3 pruebas de integración |
| F-04 | Media | `apps/web` sin `package-lock.json`; builds no reproducibles (`npm install` con rangos `^`). | **Corregido**: lockfile versionado, CI usa `npm ci` |
| F-05 | Media | ESLint 9 sin configuración flat: `npm run lint` fallaba. | **Corregido**: `eslint.config.mjs` |
| F-06 | Media | `npm audit`: 5 vulnerabilidades *high* (cadena `eslint-config-next → fast-glob → micromatch → braces`, GHSA-vfj7-8cjw-p6xm). | **Riesgo aceptado temporalmente**: solo dependencias de desarrollo, no hay versión corregida de `braces`; `npm audit --omit=dev` = 0. Revisar en Sprint 1. |
| F-07 | Media | La API desplegable es pública y sin autenticación (documentado en `docs/OIDC-SETUP.md`). | Pendiente Sprint 1 (Entra ID) |
| F-08 | Media | `scripts/bootstrap-azure.sh` asigna **Contributor** al identity de GitHub sobre el RG y usa imagen `:latest` de muestra. | Pendiente: rol mínimo personalizado (backlog SEC-04) |
| F-09 | Baja | El Container Apps Environment usa `log.listKeys().primarySharedKey`; aceptable en Bicep, pero preferible migrar a Azure Monitor con identidad gestionada. | Backlog INF-05 |
| F-10 | Baja | Sin formato/estilo de código común. | **Corregido**: `.editorconfig`, `.gitattributes`, `dotnet format` en CI |
| F-11 | Baja | Sin `global.json`/`nuget.config`: SDK y feeds no fijados (la máquina de auditoría no tenía feed NuGet configurado). | **Corregido** |
| F-12 | Info | Falta PostgreSQL, Service Bus, App Insights, presupuesto y alertas en Bicep. | Backlog INF-01..04 |

## 2. Inventario del repositorio

| Ruta | Contenido |
|------|-----------|
| `apps/api` | ASP.NET Core `net10.0`, minimal API, `ProblemDetails`, Dockerfile multi-stage no-root |
| `apps/web` | Next.js 16.4.2 / React 19.3.1, App Router, 1 página estática |
| `infra/main.bicep` | Log Analytics, ACR Basic, Container Apps Environment, Key Vault (RBAC) |
| `scripts/bootstrap-azure.sh` | what-if + confirmación `DEPLOY`, Container App, identidad OIDC y roles |
| `.github/workflows` | `ci.yml` (build), `infra-validate.yml` (Bicep), `deploy-dev.yml` (manual, OIDC) |
| `docs/` | Roadmap, decisiones de despliegue, OIDC, plan Azure |

### Workflows (historial real)

- `CI`: todas las ejecuciones en `main` exitosas (solo compilación).
- `Validate Azure infrastructure`: **falló** (BCP236) — corregido.
- `Deploy API to Azure (dev)`: **nunca ejecutado**. No hay environments ni variables configurados en GitHub.

## 3. Herramientas del entorno de auditoría

| Herramienta | Versión | Nota |
|-------------|---------|------|
| .NET SDK | 9.0.100-rc.1 (sistema) + **10.0.402** (instalado en perfil de usuario) | El proyecto requiere .NET 10 (LTS vigente) |
| Node.js / npm | 22.18.0 / 10.9.3 | OK |
| Azure CLI / Bicep | 2.84.0 / 0.47.16 | OK |
| GitHub CLI | 2.101.0 | Autenticado como `alberperez` |
| Docker | **No instalado** | Builds de contenedor solo vía `az acr build` / CI |

## 4. Validación de compilación (local, rama de trabajo)

| Paso | Resultado |
|------|-----------|
| `dotnet build CspCommerceHub.slnx -c Release` | OK, 0 warnings (TreatWarningsAsErrors) |
| `dotnet test` | **3/3 pruebas superadas** |
| `dotnet format --verify-no-changes` | OK |
| `dotnet list package --vulnerable` | Sin paquetes vulnerables |
| `npm ci && npm run lint && tsc --noEmit && npm run build` | OK |
| `npm audit --omit=dev` | 0 vulnerabilidades |
| `az bicep build` / `az bicep lint` | OK, sin diagnósticos |

En el commit base: API compilaba; web compilaba; lint fallaba; Bicep fallaba.

## 5. Estado de Azure (solo lectura)

- Sesión CLI en suscripción `az-ccoetrans-jun01-2026-dev-1000USD-01-gt` (`e466318d-ef62-4f4e-ab2d-2e882deee851`), tenant `8df36837-d765-4300-a5a6-bcaf332575f9`.
- `rg-csp-commerce-hub-dev`: **no existe**. No hay recursos desplegados. Ninguna afirmación previa de despliegue es válida.
- No se creó ni modificó ningún recurso durante esta auditoría.

## 6. Proyecto de referencia: Microsoft Partner-Center-Storefront

| Atributo | Valor |
|----------|-------|
| Licencia | MIT (© Microsoft Corporation) |
| Estado | **Archivado**, último push 2023-07-07 |
| Stack | ASP.NET MVC 5, .NET Framework 4.6.1, `Microsoft.Store.PartnerCenter` SDK 1.15.1, ADAL (`Microsoft.IdentityModel.Clients.ActiveDirectory` 5.2.0), Azure Storage, ARM `azuredeploy.json` |

**Decisión:** no reutilizar código. ADAL está retirado, .NET Framework 4.6.1 sin soporte, y el SDK .NET de Partner Center no debe asumirse vigente; la integración se hará sobre las **REST APIs de Partner Center** con MSAL. Se reutilizan solo *conceptos de dominio* (branding/white-label, ofertas del portal, flujo de compra con pre-aprobación, principal de portal por cliente). Si en el futuro se importa cualquier fragmento, debe preservarse el aviso MIT (ver `LICENSE-NOTICE.md`).

| Componente upstream | Decisión |
|---------------------|----------|
| `BusinessLogic/Branding` | Rediseñar como configuración white-label en BD |
| `BusinessLogic/Offers` | Reemplazar por catálogo interno separado de offer IDs de Microsoft |
| `BusinessLogic/Commerce` | Reemplazar (NCE, idempotencia, aprobaciones) |
| `KeyVaultService`, `GraphClient` | Reemplazar por Azure SDK actual + identidad gestionada / Microsoft Graph SDK |
| `CustomerPortalPrincipal` | Reemplazar por Entra ID + RBAC + aislamiento por tenant |
| Despliegue ARM | Reemplazar por Bicep + GitHub OIDC |

## 7. Brechas arquitectónicas

Identidad (Entra ID/RBAC), persistencia (PostgreSQL/EF Core/migraciones), multi-tenancy, integración Partner Center, mensajería asíncrona, observabilidad (App Insights/OpenTelemetry), frontend Container App, escaneo de imágenes, entornos protegidos en GitHub, presupuesto/alertas. Detalle y priorización en [`docs/BACKLOG.md`](../BACKLOG.md); modelo de amenazas en [`docs/architecture/THREAT-MODEL.md`](../architecture/THREAT-MODEL.md).

## 8. Acciones que requieren aprobación del propietario

1. Crear `rg-csp-commerce-hub-dev` y desplegar infraestructura (costo recurrente; ver estimación pendiente en Sprint 1).
2. Configurar environment `dev` en GitHub con revisores requeridos.
3. Registrar aplicaciones en Entra ID y credenciales de Partner Center (sandbox / integración).
