# Acceso automático de los clientes (ACCESS-AUTO-01)

Decisión de Alber del 19/11/2026: el acceso al portal de autoservicio ya no se habilita a mano (botón «Miembros» de la
consola, solicitudes de acceso, formulario «Solicitar acceso»). Es **automático** y se decide **en cada sesión** con la
misma regla que `camilorios/portal-soporte` (`ControlAcceso.cs`, `OnTokenValidated`).

## La regla

Un usuario de un tenant cliente entra al portal de su organización solo si se cumplen, en este orden:

| # | Condición | Si no se cumple (`CustomerAccessReason`) | Mensaje (es) |
|---|-----------|-------------------------------------------|--------------|
| 1 | Su tenant (`tid`) es una `Organization` sincronizada desde Partner Center (`PartnerCenterTenantId`) | `TenantNotCustomer` | «Tu organización de Microsoft no es cliente de este portal.» |
| 2 | La organización está `Active` | `OrganizationSuspended` | «El acceso de tu organización a este portal está suspendido…» |
| 3 | El token trae el claim `wids` | `WidsMissing` (falla cerrado) | «No pudimos comprobar tus roles de Microsoft Entra…» |
| 4 | `wids` contiene la plantilla de **Administrador global** `62e90394-69f5-4237-9190-012177145e10` | `NotGlobalAdmin` | «Solo los Administradores globales de tu organización pueden entrar. Si usas PIM, activa el rol antes de iniciar sesión.» |
| 5 | Opcional (`CustomerAccess:RequireActiveGdap`): relación GDAP activa | `GdapInactive` | «Tu organización no tiene una relación de administración delegada (GDAP) activa…» |

Si se cumple, el usuario entra como **`CustomerAdmin`**. El personal del partner (tenant de inicio, roles
`PlatformAdmin`/`PartnerOperator`/`FinanceAnalyst`) y las cuentas del tenant del partner **no se evalúan**: siguen igual.
El interruptor global sigue siendo `CUSTOMER_SELF_SERVICE` (`Authentication:EntraId:AllowCustomerTenants`): apagado,
Entra no acepta tokens de tenants clientes.

## Cómo funciona

- `CustomerAccessMiddleware` (después de `UseAuthorization`) evalúa la regla en cada request autenticado de un usuario de
  un tenant cliente (`CustomerAccessService`). La decisión se reutiliza unos segundos por usuario y claims
  (`CustomerAccess:DecisionCacheSeconds`, 60 por defecto), así que un token nuevo (otro inicio de sesión, PIM activado o
  vencido) se evalúa de nuevo enseguida.
- **Alta just-in-time**: si cumple, crea (o reactiva) su `OrganizationMembership` con `Origin = AutoGlobalAdmin`,
  `Role = CustomerAdmin`, el correo/UPN del token (`email` o `preferred_username`), `IsGlobalAdmin = true` y
  `LastSignInAt` (refrescado como mucho cada `CustomerAccess:LastSignInRefreshMinutes`, 15).
- **Baja automática**: si en una sesión posterior ya no cumple (dejó de ser Administrador global, PIM sin activar, `wids`
  ausente, organización suspendida o sin GDAP cuando se exige), su membresía —automática o manual anterior— se elimina
  (*soft delete*) con `RevokedReason`. Si vuelve a cumplir, se reactiva la misma fila.
- **Denegado**: `GET /api/v1/me` responde `200` con `access = { granted: false, reason, message }` y sin organizaciones;
  el portal muestra la pantalla «No puedes entrar al portal» con el motivo, los pasos de PIM, «Cerrar sesión» y los IDs
  para el proveedor. Cualquier otra llamada a `/api` responde `403` ProblemDetails con `code` = motivo.
- **Auditoría**: cada alta o baja automática deja en `audit_entries` una fila `AccessGranted`/`AccessRevoked`
  (`EntityType = OrganizationMembership`) con el `oid` del usuario (`ActorObjectId`), su `tid` (`TenantId`) y el motivo
  (`Reason`), además del registro normal del cambio de la membresía. Las denegaciones sin membresía solo se registran en
  el log (`Customer access for tenant … -> NotGlobalAdmin`).
- **RLS**: se mantiene igual. La membresía la escribe un actor exento de RLS (`CustomerAccessActor`, como los trabajos en
  segundo plano) pero auditado con el `oid` del usuario; un usuario cliente no puede escribirse una membresía
  (`RowLevelSecurityTests.CustomerTenantUser_CannotGrantThemselvesAMembership_OnlyTheAccessRuleCan`). Los filtros
  globales de EF no cambian.

## `wids` en el token

`wids` lista los roles de directorio **activos** del usuario cuando se emitió el token (plantillas de rol). Microsoft lo
emite en los tokens de acceso v2 de la app de recurso (la del API) solo si su `groupMembershipClaims` incluye
`DirectoryRole` (o `All`). Todo miembro tiene además la plantilla «Usuario» `b79fbf4d-3ef9-4689-8143-76b194e85509`, así que
un token configurado bien nunca llega sin `wids`; si llega sin él, la API **falla cerrado** (`WidsMissing`).

- `scripts/enable-customer-self-service.sh` y `scripts/register-portal-app.sh` llaman a `ensure_wids_claim`
  (`scripts/lib/entra-wids.sh`): ponen `groupMembershipClaims = "DirectoryRole"` en la app del API si está vacío o en
  `None`, aceptan `All` o un valor que ya incluya `DirectoryRole`, y fallan sin tocar nada con otro valor (p. ej.
  `SecurityGroup`), porque cambiarlo alteraría el claim `groups`.
- Comprobación (solo lectura):

  ```bash
  az rest --method GET --uri "https://graph.microsoft.com/v1.0/applications(appId='260de6b2-077a-4abb-8605-e4c4fd0f8e98')?\$select=groupMembershipClaims"
  ```

- Para revisar un token real, decodifícalo (jwt.ms) y busca `wids`.

## PIM (Privileged Identity Management)

Con PIM el rol Administrador global es *elegible* y solo aparece en `wids` mientras está **activado**. El usuario debe
activarlo en Microsoft Entra **antes** de iniciar sesión en el portal; si ya tenía sesión, cerrarla y volver a entrar (o
esperar a que el portal pida un token nuevo). Cuando la activación vence, el siguiente token llega sin el rol y el acceso se
retira en esa sesión.

## GDAP (opcional)

`CustomerAccess:RequireActiveGdap` (variable `CUSTOMER_ACCESS_REQUIRE_ACTIVE_GDAP` del environment, parámetro Bicep
`customerAccessRequireActiveGdap`, `false` por defecto) exige además una relación GDAP **activa y verificada** del cliente
en `gdap_relationships` (lectura de GDAP-01: estado `Active` o `Expiring` en la última lectura correcta y no vencida).
Una lectura vieja o inexistente cuenta como inactiva (falla cerrado).

Solo aplica con `Gdap:Enabled = true` (`GDAP_ENABLED`): con la lectura apagada nadie tendría GDAP verificado y todos
quedarían fuera, así que la opción **se ignora** y la API registra una advertencia al arrancar
(`CustomerAccess:RequireActiveGdap=true is ignored while Gdap:Enabled=false`). Como en portal-soporte, por defecto GDAP no
decide el acceso: solo se muestra su estado.

## Datos existentes y cambio de comportamiento

- Migración `AccessAuto01`: las membresías actuales se conservan con `Origin = Manual`; se añaden `LastSignInAt`,
  `IsGlobalAdmin`, `RevokedReason` (membresías) y `TenantId`, `Reason` (auditoría).
- **Se elimina la tabla `access_requests`** (y su política RLS): ya nada la lee ni la escribe, y la historia de cada
  solicitud queda en `audit_entries`. `Down` la recrea vacía con su política. Se eliminan los endpoints
  `POST /api/v1/me/access-request` y `/api/v1/access-requests[/{id}/approve|reject]`, el evento `AccessRequested` (un
  mensaje pendiente de ese tipo en el outbox queda *parked* como tipo desconocido) y el límite `RateLimiting:AccessRequestPerHour`.
- **Cambio de comportamiento**: en su próxima solicitud, cada usuario de un tenant cliente con una membresía manual
  antigua se evalúa con la regla nueva. Si no es Administrador global activo, **pierde el acceso**; si lo es, la conserva
  como `CustomerAdmin` (`Origin` sigue `Manual`). El rol `CustomerUser` deja de aplicarse a usuarios de tenants clientes.
- `POST /api/v1/organizations/{id}/members` se mantiene para cuentas del tenant del partner (p. ej. personal que abre la
  vista de un cliente, usado por las E2E); la consola ya no lo ofrece y, para un usuario de un tenant cliente, la regla
  automática vuelve a decidir en su siguiente solicitud.

## Consola

«Clientes y accesos» ya no asigna miembros ni muestra solicitudes. «Ver miembros» abre una lista de **solo lectura**:
usuario (correo), rol, origen (Automático / Asignado a mano), última sesión, si su último token traía Administrador global
y, para quienes la regla retiró, desde cuándo y por qué (`GET /api/v1/organizations/{id}/members`, incluye las
retiradas, solo partner).

## Desarrollo local

`Auth:Mode=Dev` emite `wids` para los usuarios cliente: `customer-admin` (Carla) y `customer-new` (Nora) son
Administradoras globales; `customer-user` (Bruno) no, y ve la pantalla de acceso denegado.

## Pruebas

.NET `CustomerAccessTests`: GA entra y se crea la membresía auditada; no-GA rechazado; tenant no cliente rechazado; GA que
pierde el rol pierde el acceso y lo recupera con la misma fila; `wids` ausente falla cerrado; membresía manual antigua de
un no-GA retirada y de un GA conservada; organización suspendida; personal del partner y miembros del tenant de inicio sin
cambios; consola de solo lectura; `RequireActiveGdap` con GDAP activo, vencido, sin lectura y con `Gdap:Enabled` apagado;
regla pura y lectura de `wids`. Además `DevAuthModeTests`, `RowLevelSecurityTests` (PostgreSQL) y Vitest
`AccessDeniedPanel.test.tsx`, `app/portal/page.test.tsx` y `app/portal/admin/organizations/page.test.tsx`; E2E
`customer-access.spec.ts`.
