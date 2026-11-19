# Arquitectura de seguridad

Estado: Sprint 1 (implementado en código y pruebas; **no desplegado**, sin registro de aplicación Entra creado).

## Autenticación

- API: JWT Bearer emitido por Microsoft Entra ID (v2.0). Configuración `Authentication:EntraId` (`Instance`, `TenantId`, `Audience`), validada al arrancar (`ValidateOnStart`): la API no arranca sin ella.
- Se conservan los nombres de claim de Entra (`MapInboundClaims = false`): `oid` identifica al usuario, `roles` contiene los app roles.
- Política de respaldo (*fallback*): **todo endpoint requiere usuario autenticado** salvo `/health` y `/health/ready`.

## Autorización (RBAC)

| Rol | Origen | Alcance |
|-----|--------|---------|
| `PlatformAdmin` | App role Entra | Todo, incluida eliminación |
| `PartnerOperator` | App role Entra | Gestión de organizaciones y miembros |
| `FinanceAnalyst` | App role Entra | Lectura de todas las organizaciones |
| `CustomerAdmin` / `CustomerUser` | Tabla `organization_memberships` | Solo sus organizaciones, lectura |

| Operación | Política | Roles |
|-----------|----------|-------|
| `GET /api/v1/organizations[/{id}]` | autenticado + filtro de tenant | todos |
| `POST /api/v1/organizations`, `PUT /{id}`, `GET`/`POST /{id}/members` | `ManageOrganizations` | PlatformAdmin, PartnerOperator |
| `DELETE /{id}` (soft) | `PlatformAdmin` | PlatformAdmin |

## Acceso multi-tenant de clientes (ADR 0005)

- **Emisores**: solo el tenant del partner y los tenants de clientes sincronizados (`EntraIssuer`, `CustomerTenantDirectory`).
- **Roles del partner**: se ignoran si el token no viene del tenant del partner (`PartnerRoleClaimsTransformation`).
- **Aislamiento**: una membresía solo cuenta si el tenant del token coincide con el `PartnerCenterTenantId` de la organización.
- **Acceso automático (ACCESS-AUTO-01)**: entra quien inicia sesión desde el tenant de una organización sincronizada y activa con el rol **Administrador global** activo en `wids` (con PIM, activado antes de iniciar sesión), como `CustomerAdmin`; se reevalúa en cada sesión y quien deja de cumplir pierde la membresía. Sin `wids`, falla cerrado. Opcional: GDAP activo (`CustomerAccess:RequireActiveGdap`). Ya no hay solicitudes de acceso. Detalle en [CUSTOMER-ACCESS.md](../integrations/CUSTOMER-ACCESS.md).
- **Activación**: `Authentication:EntraId:AllowCustomerTenants=true` (`CUSTOMER_SELF_SERVICE`) y apps de Entra en `AzureADMultipleOrgs`.
- **Consentimiento combinado (AUTH-01)**: la app del API lista al portal en `api.knownClientApplications`, para que el consentimiento del portal en el tenant del cliente cree también el *service principal* del API (si no, AADSTS650052). El administrador de Microsoft 365 del cliente da el consentimiento una vez en `https://login.microsoftonline.com/{tenant}/adminconsent?client_id={client-id-del-portal}`. El consentimiento solo permite el inicio de sesión: los permisos siguen dependiendo de los emisores permitidos y de la regla de acceso automático (Administrador global).
- **Errores de inicio de sesión**: el portal no muestra el texto crudo de Entra; muestra un mensaje traducido según el código AADSTS y deja el código, el Trace ID, el Correlation ID y la hora plegados para soporte. No se registran tokens ni el `id_token` del error.
- **Riesgo aceptado**: el API de dev está federado a la app compartida `45a107f5`, que tiene permisos de aplicación de Graph `Directory.Read.All`, `GroupMember.ReadWrite.All` y `PartnerBilling.Read.All`. El contenedor de dev puede usarlos; se recomienda una app dedicada con mínimo privilegio antes de producción.

## Aislamiento por tenant

Filtro global de EF Core en `Organization`: el personal del partner ve todo; un cliente solo ve organizaciones donde tiene una membresía activa. Los recursos de otro tenant responden **404** (no 403) para no revelar su existencia. Las pruebas `OrganizationSecurityTests` cubren el aislamiento; una prueba de mutación (eliminar el filtro) hace fallar 2 pruebas.

Segunda capa (Diagnóstico BE-03): Row-Level Security de PostgreSQL en las tablas con `OrganizationId`, con el llamante fijado en la sesión por `RowLevelSecurityInterceptor`. El rol de migración (dueño) y los jobs en segundo plano (`SystemActor`) están exentos de forma explícita; la API debe conectarse con el rol de mínimo privilegio para que la RLS aplique. Detalle en [ADR 0004](adr/0004-postgres-tenant-isolation.md).

Las entidades futuras con `OrganizationId` deben aplicar el mismo patrón de filtro (ver `DATA-MODEL.md`).

## Otros controles

- **Auditoría**: cada alta/modificación/borrado de entidades genera `audit_entries` con actor (`oid`), acción, entidad, nombres de propiedades cambiadas (nunca valores) y correlation ID.
- **Correlation ID**: `X-Correlation-ID` aceptado si cumple `^[A-Za-z0-9-]{8,64}$`, si no se genera; se devuelve en la respuesta y se añade al scope de logs.
- **Logging**: JSON estructurado fuera de Development; no se registran tokens ni cuerpos de solicitudes.
- **Rate limiting**: ventana fija por usuario (`oid`) o IP; `RateLimiting:PermitPerMinute` (120 por defecto), responde 429.
- **Concurrencia optimista**: `ConcurrencyStamp` regenerado en cada actualización; versión obsoleta → 409.

## Pendiente

Registro de aplicaciones Entra (requiere aprobación), modelo de acceso para usuarios de clientes (B2B guest vs. app multi-tenant, ADR 0005), cifrado de datos sensibles a nivel de columna, CodeQL y escaneo de imágenes (SEC-06), rol mínimo de despliegue (SEC-04).
