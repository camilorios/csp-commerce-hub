# ADR 0005: Acceso de los usuarios de clientes (app multi-tenant)

- **Estado:** Aceptado · 2026-10-20 (decisión del propietario) · enmendado el 2026-11-19 (ACCESS-AUTO-03: una sola app y alta en vivo)

## Contexto

Los usuarios de los clientes viven en **sus propios tenants de Entra**, que son los 878 clientes CSP de Guatemala. El API y el portal estaban registrados como *single-tenant*, así que solo podían entrar las cuentas del tenant del partner.

Opciones:
1. **App multi-tenant**: los usuarios entran con su cuenta corporativa. El administrador del cliente da consentimiento una sola vez.
2. **Invitados B2B**: hay que invitar a cada usuario al tenant del partner, lo que implica gestionar miles de invitaciones.

## Decisión

Usar una **app multi-tenant** con validación estricta en el API:

1. **Emisores permitidos**: solo el tenant del partner o un tenant de un cliente **sincronizado desde Partner Center** (`Organization.PartnerCenterTenantId`, en caché 5 minutos). Se rechaza cualquier otro tenant y cualquier emisor mal formado o v1. *Enmienda ACCESS-AUTO-03*: el emisor debe ser exactamente `https://login.microsoftonline.com/{guid}/v2.0` con el `guid` igual al `tid` del token, y un tenant aún no sincronizado se consulta **en vivo** en Partner Center (`GET /v1/customers/{tid}`, solo lectura, caché 5 min) **solo si el token trae el rol de Administrador global en `wids`**
(un no administrador de un tenant desconocido se rechaza con `NotGlobalAdmin`/`WidsMissing` sin consultar ni crear nada):
si es cliente se crea su organización; si responde 404 se rechaza (`TenantNotCustomer`); si falla, se rechaza (`PartnerCenterUnavailable`, falla cerrado).
2. **Roles del partner** (`PlatformAdmin`, `PartnerOperator` y `FinanceAnalyst`): **solo se aceptan desde el tenant del partner** (`PartnerRoleClaimsTransformation`, más `IsPartnerStaff` exige el tenant propio). Sin esto, el administrador de un cliente podría asignarse `PlatformAdmin` en la app empresarial de su propio tenant.
3. **Aislamiento**: un usuario de un tenant cliente solo ve la organización **cuyo tenant coincide con el suyo**, aunque tenga por error una membresía en otra. Esta regla está en todos los filtros globales de EF.
4. **Onboarding** (sustituido el 19/11/2026 por ACCESS-AUTO-01): ~~un usuario sin membresía genera una solicitud de acceso
   que el partner aprueba o rechaza~~. Ahora el acceso es **automático**: entra quien tiene activo el rol Administrador
   global de su tenant (claim `wids`), como Administrador, y se reevalúa en cada sesión; quien deja de serlo pierde el
   acceso. Ver [CUSTOMER-ACCESS.md](../../integrations/CUSTOMER-ACCESS.md).

El alcance del autoservicio es **solo suscripciones**: comprar, subir o bajar licencias, cancelar, ver la facturación y el marketplace. La asignación de licencias a usuarios del tenant del cliente (GDAP y Graph en el tenant del cliente) queda fuera de alcance.

## Consecuencias

- Hay que cambiar `signInAudience` a `AzureADMultipleOrgs` en las apps del API y del portal (`scripts/enable-customer-self-service.sh`) y activar `CUSTOMER_SELF_SERVICE=true`.
- La app del API debe listar al portal en `api.knownClientApplications` (consentimiento combinado, AUTH-01). Así, el consentimiento que se da al portal en el tenant del cliente crea también el *service principal* del API. Sin esto, el usuario del cliente recibe **AADSTS650052** («your organization lacks a service principal for csp-commerce-hub-api-dev»). Lo aplican `scripts/enable-customer-self-service.sh` y `scripts/register-portal-app.sh`, de forma idempotente y conservando los clientes que ya estén listados.
- El primer usuario de cada cliente ve la pantalla de consentimiento de Microsoft. Si la política de su tenant exige consentimiento de administrador (lo habitual), su **administrador de Microsoft 365** lo da una sola vez para toda la organización en:

  ```text
  https://login.microsoftonline.com/{tenant-del-cliente}/adminconsent?client_id={client-id-del-portal}
  ```

  `{tenant-del-cliente}` es el ID o el dominio del tenant del cliente (o `organizations`, si el administrador entra con su propia cuenta); en dev el portal es `ed6c0188-0a1a-4053-b307-788e5452229c`. El portal construye este enlace en su pantalla de error de inicio de sesión cuando Entra responde AADSTS650052 o AADSTS65001, con el tenant que trae el error.
- El portal traduce los códigos AADSTS habituales (consentimiento, cuenta o tenant no permitido, usuario no asignado, acceso condicional, consentimiento cancelado) a mensajes claros en español e inglés, y deja el código, el Trace ID, el Correlation ID y la hora en un bloque plegado para soporte.
- Las pruebas y las mutaciones de control cubren: roles ignorados desde tenants externos, el aislamiento por tenant y (desde ACCESS-AUTO-01) la regla de acceso automático (`CustomerAccessTests`).
- ACCESS-AUTO-01: la app del API debe emitir `wids` en sus tokens de acceso (`groupMembershipClaims = DirectoryRole`, lo aplican los mismos scripts).

## Enmienda ACCESS-AUTO-03 (19/11/2026): una sola app

**Contexto.** Con dos apps (portal SPA `ed6c0188-…` y API `260de6b2-…`), el portal pide el token para el API. En el
tenant del cliente CCoE (`cdffd03c-…`) el *service principal* del API no existía y el Administrador global recibía
**AADSTS650052**; `knownClientApplications` no lo resolvió. Crear el *service principal* del API a mano en cada uno de
los ~878 clientes quedó **descartado** por Alber.

**Decisión.** Como camilorios/portal-soporte, **una sola app multi-tenant**: el portal expone su propio scope
(`api://{portal-client-id}/access_as_user`, tokens v2, `wids` por `groupMembershipClaims = DirectoryRole`, roles del
partner en la misma app) y pide el token para sí mismo; la API acepta como audiencia el client ID del portal
(`Authentication:EntraId:Audience`). La audiencia del API viejo se acepta de forma **configurable y transitoria**
(`Authentication:EntraId:AdditionalAudiences`, Bicep `acceptLegacyApiAudience`) para no romper al personal del partner
durante la migración. Todo token debe traer `scp` con `access_as_user` para que el ID token del portal (misma audiencia)
no valga como token de acceso. Activación por despliegue (`singleAppAuth`, `false` por defecto).

**Consecuencias.**
- El primer consentimiento del Administrador global de cada cliente crea **un solo** *service principal*, automáticamente.
  `knownClientApplications` deja de ser necesario.
- Los roles del partner se asignan en la app empresarial del **portal** (el script copia definiciones y asignaciones).
- El acceso de un cliente ya no depende de que la sincronización de clientes haya corrido: se consulta en vivo y se crea su
  organización (auditada), siempre a partir del primer inicio de sesión de un **Administrador global** del cliente: un
  usuario cualquiera de un tenant ajeno no puede provocar consultas a Partner Center ni crear organizaciones. Hasta que
  entre un Administrador global, los demás usuarios de ese cliente ven `NotGlobalAdmin`, igual que después. Si Partner Center no responde, un cliente **nuevo** no puede entrar hasta que responda (falla
  cerrado); los ya conocidos no dependen de Partner Center para entrar.
- Pasos de migración: [AZURE-DEPLOYMENT.md](../../deployment/AZURE-DEPLOYMENT.md#una-sola-app-access-auto-03-migración).
