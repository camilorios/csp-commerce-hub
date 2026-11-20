# Acceso automático de los clientes (ACCESS-AUTO-01)

Decisión de Alber del 19/11/2026: el acceso al portal de autoservicio ya no se habilita a mano (botón «Miembros» de la
consola, solicitudes de acceso, formulario «Solicitar acceso»). Es **automático** y se decide **en cada sesión** con la
misma regla que `camilorios/portal-soporte` (`ControlAcceso.cs`, `OnTokenValidated`).

## La regla

Un usuario de un tenant cliente entra al portal de su organización solo si se cumplen, en este orden:

| # | Condición | Si no se cumple (`CustomerAccessReason`) | Mensaje (es) |
|---|-----------|-------------------------------------------|--------------|
| 1 | Su tenant (`tid`) es una `Organization` sincronizada desde Partner Center (`PartnerCenterTenantId`) o, desde ACCESS-AUTO-03, Partner Center lo reconoce como cliente al iniciar sesión (y se crea su organización) | `TenantNotCustomer` (o `PartnerCenterUnavailable` si Partner Center no responde) | «Tu organización de Microsoft no es cliente de este portal.» |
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
- **Token rechazado antes de la regla (ACCESS-AUTO-02)**: el validador de *issuer* de la API solo acepta el tenant del
  partner y los tenants de organizaciones sincronizadas (`CustomerTenantDirectory`, refrescado cada 5 minutos y tras cada
  sincronización de clientes). Un tenant que **no** está sincronizado nunca llega a la regla: la API responde `401`. Desde
  ACCESS-AUTO-02 ese `401` trae ProblemDetails `{ code, tenantId }` (`TenantNotCustomer`, `CustomerTenantsDisabled`,
  `TokenExpired`, `TokenVersionUnsupported`, `TokenAudienceInvalid`, `TokenInvalid`, `TokenMissing`) y queda en el log como
  advertencia `Entra token rejected on /api/v1/me: <code> (tenant <tid>, issuer <iss>, <excepción>)`. Antes era un `401`
  vacío, sin log (la categoría `Microsoft.AspNetCore` registra desde Warning), y el portal mostraba el texto genérico «No
  se pudo cargar tu perfil».
  Desde ACCESS-AUTO-03, con Partner Center activo, un tenant no sincronizado ya no se rechaza aquí: se consulta en vivo
  (ver [Una sola app y alta en vivo](#una-sola-app-y-alta-en-vivo-access-auto-03)), solo si quien entra es Administrador
  global; códigos nuevos `PartnerCenterUnavailable` y `TokenScopeMissing`, y `NotGlobalAdmin`/`WidsMissing` también como
  `401` para un no administrador de un tenant aún desconocido.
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

## Una sola app y alta en vivo (ACCESS-AUTO-03)

Caso del 19/11/2026: el Administrador global del tenant cliente CCoE (`cdffd03c-b908-4c9a-adeb-d236db4e6614`) no podía
entrar: **AADSTS650052**. El portal (app `ed6c0188-0a1a-4053-b307-788e5452229c`) pedía el token de acceso para **otra**
app, la del API (`260de6b2-077a-4abb-8605-e4c4fd0f8e98`), que no tenía *service principal* en el tenant del cliente.
Crearlo a mano en cada cliente quedó descartado (decisión de Alber). Se copia el modelo de camilorios/portal-soporte.

### Una sola app de Entra

| | Antes (dos apps) | ACCESS-AUTO-03 (`singleAppAuth=true`) |
|---|---|---|
| Token que pide el portal | `api://260de6b2-…/access_as_user` | `api://ed6c0188-…/access_as_user` (el portal pide el token **para sí mismo**) |
| Audiencia que acepta la API | `260de6b2-…` | `ed6c0188-…` y, mientras dure la migración, también `260de6b2-…` (`acceptLegacyApiAudience`) |
| *Service principals* en el tenant del cliente | dos (portal y API); el del API dependía de `knownClientApplications` | **uno**, creado por el primer consentimiento del Administrador global |
| `wids` (`groupMembershipClaims = DirectoryRole`), `requestedAccessTokenVersion = 2` | en la app del API | en la app del portal |
| Roles del partner (`PlatformAdmin`, `PartnerOperator`, `FinanceAnalyst`) | en la app empresarial del API | en la app empresarial del **portal** (el script los copia con sus asignaciones) |

- Configuración: `Authentication:EntraId:Audience` (audiencia principal), `Authentication:EntraId:AdditionalAudiences`
  (transitorias, vacía por defecto) y `Authentication:EntraId:RequiredScope` (`access_as_user`). Con una sola app el ID
  token del portal tiene la misma audiencia que el token de acceso; como no trae `scp`, la API lo rechaza
  (`401 TokenScopeMissing`). En Bicep: `singleAppAuth` (`false` por defecto: todo igual que antes),
  `acceptLegacyApiAudience` (`true`) y `portalClientId`.
- Los scripts `scripts/enable-customer-self-service.sh` y `scripts/register-portal-app.sh` (con
  `scripts/lib/entra-single-app.sh`) dejan la app del portal así; los corre Alber. Pasos: [AZURE-DEPLOYMENT.md](../deployment/AZURE-DEPLOYMENT.md#una-sola-app-access-auto-03-migración).
- El enlace `adminconsent?client_id=<portal>` no cambia: consiente los permisos requeridos del portal, que ahora son su
  propio `access_as_user`, y crea su único *service principal*.

### Tenant de cliente en vivo desde Partner Center

Antes, el validador de *issuer* solo aceptaba tenants ya sincronizados (`CustomerTenantDirectory`). Ahora, con
`PartnerCenter:Enabled = true` y `CustomerAccess:LiveTenantLookup = true` (por defecto), un `tid` que aún no es
organización pasa el *issuer* y se decide justo después de validar la firma (`OnTokenValidated`,
`CustomerTenantOnboarding`), como portal-soporte.

**Solo un Administrador global da de alta al cliente.** La consulta a Partner Center y la creación de la organización solo
ocurren cuando el token trae en `wids` la plantilla de Administrador global (`62e90394-69f5-4237-9190-012177145e10`). Si el
tenant es desconocido y el usuario **no** es Administrador global, no se consulta Partner Center, no se crea nada y la API
responde `401 NotGlobalAdmin` (o `401 WidsMissing` si el token no trae `wids`): el portal muestra la misma pantalla que hoy
ve un no administrador de un cliente ya conocido. Ese rechazo no se guarda en caché: cuando entra un Administrador global
del mismo tenant, se consulta y se crea la organización; desde entonces el resto de usuarios recibe el motivo de la regla
por `/me` como siempre. Para un Administrador global:

| Partner Center (`GET /v1/customers/{tid}`, solo lectura) | Resultado |
|---|---|
| `200` con ese cliente | Se crea la `Organization` (nombre de `companyProfile.companyName` o el dominio, país `PartnerCenter:DefaultCountryCode`, etiquetas de plan) con auditoría `OrganizationOnboarded` (`oid` del usuario, `tid`, motivo `PartnerCenterLiveLookup`) y se encola la sincronización de sus suscripciones (`SyncTrigger.FirstSignIn`; respeta `PartnerCenter:SubscriptionSyncTenantIds`). Luego se aplica la regla de Administrador global de siempre. |
| `404` | `401 TenantNotCustomer` |
| Error (`4xx`/`5xx`, `429`), red, respuesta de otro cliente o sin respuesta en `CustomerAccess:LiveTenantLookupTimeoutSeconds` (10 s) | `401 PartnerCenterUnavailable` (**falla cerrado**) |

- **Caché** de `CustomerAccess:LiveTenantLookupCacheSeconds` (300 s) para las respuestas `200` y `404`; los fallos no se
  guardan, así que el siguiente intento vuelve a consultar. Varios inicios de sesión simultáneos del mismo tenant comparten
  una sola consulta en cada réplica.
- **Idempotente y a prueba de carreras**: antes de consultar se busca la organización en la base (otra réplica o una
  sincronización pudo crearla); si dos réplicas la crean a la vez, el índice único de `PartnerCenterTenantId` deja una y la
  otra usa esa.
- Una organización **borrada** por el partner con ese tenant no se recrea (`TenantNotCustomer`).
- Con `PARTNER_CENTER_ENABLED=false` (o `CustomerAccess:LiveTenantLookup=false`, `CUSTOMER_LIVE_TENANT_LOOKUP`) no se
  consulta nada: solo entran los clientes ya sincronizados, como antes.
- **Emisor estricto** (`EntraIssuer`, como `ValidadorEmisor`): exactamente `https://login.microsoftonline.com/{guid}/v2.0`
  (https, host exacto, puerto por defecto, sin usuario, query, fragmento, barra final ni otros segmentos, GUID 8-4-4-4-12)
  y el GUID debe ser el `tid` del token.
- Log: `Customer tenant <tid> onboarded from Partner Center as organization <id>`, `Live customer lookup of tenant <tid>
  failed: …` y, en cada rechazo, `Entra token rejected on /api/v1/me: PartnerCenterUnavailable (tenant …)`.

### Motivos nuevos en el portal

| Motivo | Cuándo | Qué ve el usuario |
|---|---|---|
| `AppNotFullyAuthorized` | MSAL o Entra devuelven **AADSTS650052** | «Tu organización autorizó el portal, pero Microsoft dice que falta registrar en ella otra aplicación del proveedor… Volver a autorizar no lo resuelve: avisa a tu proveedor». Sin botón «Autorizar como administrador» ni pasos de Administrador global. Con una sola app solo puede pasar si el portal aún pide el scope del API viejo. |
| `NotGlobalAdmin` / `WidsMissing` | `401 NotGlobalAdmin` / `401 WidsMissing`: tenant aún desconocido y el usuario no es Administrador global (no se consulta Partner Center ni se crea la organización) | El mismo texto de la regla que ya ve un no administrador de un cliente conocido. |
| `PartnerCenterUnavailable` | `401 PartnerCenterUnavailable` | «No pudimos confirmar con Microsoft Partner Center que tu organización es cliente… vuelve a intentarlo en unos minutos». Transitorio: «Volver a intentar» primero. |

`401 TokenScopeMissing` se muestra como `PortalMisconfigured`.

## Cómo entra cada tipo de usuario (ACCESS-AUTO-02)

Una sola aplicación web (`https://ca-cspch-dev-web.yellowtree-df56856d.eastus2.azurecontainerapps.io` en dev) con dos
áreas: el **portal de autoservicio** (`/portal`) y la **consola del partner** (`/portal/admin`). El inicio de sesión es
el mismo (MSAL, autoridad `organizations` si `CUSTOMER_SELF_SERVICE=true`, si no la del tenant del partner); qué área ve
cada uno lo decide `GET /api/v1/me`.

| Usuario | Tenant (`tid`) | Rol que necesita | Entra a | Depende de `CUSTOMER_SELF_SERVICE` |
|---------|----------------|------------------|---------|-----------------------------------|
| Personal del partner | Tenant de inicio (`Authentication:EntraId:TenantId`) | Rol de aplicación `PlatformAdmin`, `PartnerOperator` o `FinanceAnalyst` en *Aplicaciones empresariales → csp-commerce-hub-api-dev → Usuarios y grupos* | `/portal/admin` (al entrar a `/portal` sin organizaciones de cliente se le redirige a la consola) | **No**: su token siempre es del tenant de inicio y la regla de Administrador global no se evalúa |
| Cuenta del tenant del partner sin rol | Tenant de inicio | — | Pantalla de acceso con el motivo «sin rol de la consola» | No |
| Administrador global del cliente | Tenant de una organización sincronizada desde Partner Center y `Active` | Administrador global activo en `wids` (con PIM, activado **antes** de entrar) | `/portal` como `CustomerAdmin` | **Sí**: apagado, la API rechaza el token (`401 CustomerTenantsDisabled`) |
| Otro usuario del cliente | Tenant de cliente | — | Pantalla de acceso con el motivo y cómo pedir acceso | Sí |

- **Un usuario de cliente nunca ve la consola**: los roles de partner de un tenant que no es el de inicio se descartan
  (`PartnerRoleClaimsTransformation`, aunque el administrador del cliente se asigne `PlatformAdmin` en su propio tenant),
  la API responde `403` a los endpoints de la consola y el portal envía a `/portal` a quien abra una dirección
  `/portal/admin` sin ser personal del partner (`app/portal/admin/layout.tsx`).
- **El personal del partner no queda en el portal**: sin organizaciones de cliente, `/portal` lo lleva a `/portal/admin`.
  Si además es miembro de un cliente (p. ej. las E2E) conserva ambas áreas con el selector «Portal / Consola».
- Pruebas: .NET `EntraTokenRejectionTests` (con el *pipeline* JWT real: personal del partner con y sin
  `CUSTOMER_SELF_SERVICE`, Administrador global del cliente con `PlatformAdmin` en su token sin acceso a la consola);
  Vitest `app/portal/admin/layout.test.tsx` y `app/portal/page.test.tsx`.

## Pantalla de acceso: todos los errores con salida (ACCESS-AUTO-02)

Cualquier fallo al cargar el perfil (`/me`) o al pedir el token muestra la misma pantalla, nunca el texto genérico:
título, motivo, **«Cómo obtener la vista del portal»** (ser Administrador global con el rol activado en PIM; o pedir a un
Administrador global de la organización que asigne el rol, o al ejecutivo de cuenta del proveedor —`PORTAL_BRAND_NAME`—
que ayude a habilitar el acceso; cerrar sesión y volver a entrar tras cualquier cambio), botones **«Cerrar sesión»** y
**«Volver a intentar»** y **detalles técnicos** (código, tenant, ID de usuario, correlación).

| Respuesta | Motivo en el portal |
|-----------|---------------------|
| `200` con `access.reason` | El de la regla (`NotGlobalAdmin`, `WidsMissing`, `TenantNotCustomer`, `OrganizationSuspended`, `GdapInactive`) |
| `200` sin organizaciones, cuenta del tenant del partner sin rol | `PartnerRoleMissing` |
| `401 TenantNotCustomer` / `CustomerTenantsDisabled` / `TokenExpired` / `PartnerCenterUnavailable` / `NotGlobalAdmin` / `WidsMissing` | El mismo nombre |
| `401 TokenVersionUnsupported` / `TokenAudienceInvalid` | `PortalMisconfigured` |
| Otro `401` | `SessionInvalid` (cerrar sesión y volver a entrar) |
| `403` con código de la regla / sin él | Ese motivo / `Forbidden` |
| `404`, `5xx` | `ServerError` (sin pasos de acceso; «Volver a intentar» primero) |
| Red, DNS, CORS (`TypeError` de `fetch`) | `Network` |
| MSAL no obtiene el token: `consent_required`, AADSTS65001/90094 | `ConsentPending` (puede tardar unos minutos: cerrar sesión, esperar y volver a entrar) |
| AADSTS650052 (ACCESS-AUTO-03) | `AppNotFullyAuthorized` (ajuste del proveedor; reautorizar no lo arregla) |
| `401 PartnerCenterUnavailable` (ACCESS-AUTO-03) | `PartnerCenterUnavailable` (transitorio) |
| Otro error de MSAL | `SignInIncomplete` |

El mapeo está en `apps/web/lib/accessErrors.ts` (pruebas `lib/accessErrors.test.ts`, `lib/session.test.tsx`,
`components/AccessDeniedPanel.test.tsx`).

**Consentimiento del administrador.** La pantalla «Tu organización aún no ha autorizado…» (AADSTS65001, 90094, 90095;
desde ACCESS-AUTO-03, AADSTS650052 tiene su propia pantalla sin enlace) avisa que, tras autorizar, Microsoft puede tardar unos minutos y que hay que cerrar sesión y volver a entrar. El
enlace `adminconsent` lleva ahora `redirect_uri` = la raíz del portal (ya registrada como URI de redirección SPA); sin él,
Entra devuelve al administrador a la **primera** URI registrada de la app, que en dev es `http://localhost:3000/`. Al volver
con `?admin_consent=True&tenant=…` el portal muestra «Autorización registrada» y un botón que borra la caché de MSAL e
inicia una sesión nueva; con `?error=…` muestra la pantalla de error de inicio de sesión con el código.

## Solución de problemas

### Caso reportado (19/11/2026): Administrador global de un cliente autoriza y el portal no abre

Síntoma: «Tu organización aún no ha autorizado CSP Commerce Hub» → «Autorizar como administrador» → login y MFA → no
vuelve al portal; al entrar a `/portal`, «No se pudo cargar tu perfil. Verifica que tu cuenta tenga acceso al portal.»

Diagnóstico (código de `main` @ 89ec310):

1. La pantalla de consentimiento sale por AADSTS650052/65001: la API (`260de6b2-…`) aún no tenía *service principal* en el
   tenant del cliente. Es lo esperado la primera vez.
2. El enlace de consentimiento no tenía `redirect_uri`: Entra regresa a la primera URI registrada del portal
   (`http://localhost:3000/` según `scripts/register-portal-app.sh`), por eso «nunca abre el portal».
3. Al volver a entrar, el token se emitió, pero `/me` no respondió `200`: el portal solo muestra «No se pudo cargar tu
   perfil» cuando `/me` falla (cualquier `401`, `403`, `5xx`, red o token). Con `/me` en `200` (p. ej. `NotGlobalAdmin`,
   `WidsMissing` o PIM sin activar) se habría visto la pantalla de ACCESS-AUTO-01, así que esas hipótesis quedan
   descartadas.
4. **Causa más probable**: el tenant del cliente no es una organización sincronizada desde Partner Center (o la
   organización no tiene `PartnerCenterTenantId`): el validador de *issuer* rechaza el token con `401` antes de la regla,
   sin cuerpo y sin log. En dev `PARTNER_CENTER_ENABLED` es `false` por defecto, así que solo hay organizaciones creadas a
   mano. Alternativas menos probables: `CUSTOMER_SELF_SERVICE` apagado en la API (`401` igual), token v1 (la app del API
   debe tener `requestedAccessTokenVersion = 2`; si no, tampoco entraría el personal del partner) o un `500` (se vería en
   el log como excepción).

Cómo confirmarlo (solo lectura):

```bash
# 1) Respuesta de /me en el navegador: DevTools → Red → /api/v1/me. Con main @ 89ec310: 401 y
#    WWW-Authenticate: Bearer error="invalid_token", error_description="The issuer '(null)' is invalid" ⇒ tenant no aceptado.
#    Con ACCESS-AUTO-02: cuerpo { "code": "TenantNotCustomer", "tenantId": "…" }.

# 2) Logs de la API (Cloud Shell, tenant del partner)
az containerapp logs show -g rg-csp-commerce-hub-dev -n ca-cspch-dev-api --type console --tail 300 --format text \
  | grep -Ei "Entra token rejected|Customer access|AccessGranted|AccessRevoked|WidsMissing|NotGlobalAdmin|TenantNotCustomer"

# 3) Lo mismo en Log Analytics
WS=$(az monitor log-analytics workspace list -g rg-csp-commerce-hub-dev --query "[0].customerId" -o tsv)
az monitor log-analytics query -w "$WS" -t P1D --analytics-query "
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == 'ca-cspch-dev-api'
| where Log_s has_any ('Entra token rejected', 'Customer access', 'AccessRevoked', 'AccessGranted', 'WidsMissing', 'TenantNotCustomer')
| project TimeGenerated, Log_s | order by TimeGenerated desc | take 50" -o table

# 4) Códigos de respuesta de /me (Application Insights)
AI=$(az monitor app-insights component show -g rg-csp-commerce-hub-dev --query "[0].appId" -o tsv)
az monitor app-insights query --app "$AI" --offset 1d --analytics-query "
requests | where url endswith '/api/v1/me' | summarize count() by resultCode, bin(timestamp, 1h) | order by timestamp desc" -o table

# 5) Interruptor y audiencia de la API
az containerapp show -g rg-csp-commerce-hub-dev -n ca-cspch-dev-api \
  --query "properties.template.containers[0].env[?starts_with(name,'Authentication__EntraId')]" -o table

# 6) URIs de redirección del portal (la primera es a donde volvía el consentimiento sin redirect_uri)
az ad app show --id ed6c0188-0a1a-4053-b307-788e5452229c --query "{spa:spa.redirectUris, web:web.redirectUris}"

# 7) Versión de token y wids de la app del API
az rest --method GET --uri "https://graph.microsoft.com/v1.0/applications(appId='260de6b2-077a-4abb-8605-e4c4fd0f8e98')?\$select=groupMembershipClaims,api" \
  --query "{groupMembershipClaims:groupMembershipClaims, tokenVersion:api.requestedAccessTokenVersion, knownClients:api.knownClientApplications}"
```

- **¿El tenant está sincronizado?** En la consola, *Clientes y accesos*, busca el ID del tenant del cliente (la búsqueda
  acepta el tenant). Si no aparece, sincroniza clientes desde Partner Center (o crea la organización con ese
  `PartnerCenterTenantId`); el directorio de tenants se refresca tras la sincronización o en ≤ 5 minutos.
- **El token (jwt.ms)**: en el portal, DevTools → Red → `/api/v1/me` → copia el valor de `Authorization` sin «Bearer » y
  pégalo en <https://jwt.ms>. Comprueba `iss = https://login.microsoftonline.com/<tid>/v2.0`, `ver = 2.0`,
  `aud = 260de6b2-077a-4abb-8605-e4c4fd0f8e98`, el `tid` del cliente y que `wids` contiene
  `62e90394-69f5-4237-9190-012177145e10` (si falta, PIM sin activar o rol no asignado). No compartas el token: es una
  credencial válida hasta que vence.
- **Service principal en el tenant cliente**: no se ve desde el tenant del partner. Un administrador del cliente lo
  comprueba en su Entra (*Aplicaciones empresariales*, buscar `260de6b2-…` y `ed6c0188-…`); ambos aparecen tras el
  consentimiento. Si acaba de autorizar, espera unos minutos, cierra sesión y vuelve a entrar.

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
