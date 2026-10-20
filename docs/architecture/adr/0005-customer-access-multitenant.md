# ADR 0005: Acceso de los usuarios de clientes (app multi-tenant)

- **Estado:** Aceptado · 2026-10-20 (decisión del propietario)

## Contexto

Los usuarios de los clientes viven en **sus propios tenants de Entra**, que son los 878 clientes CSP de Guatemala. El API y el portal estaban registrados como *single-tenant*, así que solo podían entrar las cuentas del tenant del partner.

Opciones:
1. **App multi-tenant**: los usuarios entran con su cuenta corporativa. El administrador del cliente da consentimiento una sola vez.
2. **Invitados B2B**: hay que invitar a cada usuario al tenant del partner, lo que implica gestionar miles de invitaciones.

## Decisión

Usar una **app multi-tenant** con validación estricta en el API:

1. **Emisores permitidos**: solo el tenant del partner o un tenant de un cliente **sincronizado desde Partner Center** (`Organization.PartnerCenterTenantId`, en caché 5 minutos). Se rechaza cualquier otro tenant y cualquier emisor mal formado o v1.
2. **Roles del partner** (`PlatformAdmin`, `PartnerOperator` y `FinanceAnalyst`): **solo se aceptan desde el tenant del partner** (`PartnerRoleClaimsTransformation`, más `IsPartnerStaff` exige el tenant propio). Sin esto, el administrador de un cliente podría asignarse `PlatformAdmin` en la app empresarial de su propio tenant.
3. **Aislamiento**: un usuario de un tenant cliente solo ve la organización **cuyo tenant coincide con el suyo**, aunque tenga por error una membresía en otra. Esta regla está en todos los filtros globales de EF.
4. **Onboarding**: no se concede nada automáticamente.
   - Un usuario de un cliente sin membresía genera una **solicitud de acceso** (con el nombre y el UPN del token).
   - El partner la aprueba como Administrador o Usuario, o la rechaza, desde *Organizaciones*.

El alcance del autoservicio es **solo suscripciones**: comprar, subir o bajar licencias, cancelar, ver la facturación y el marketplace. La asignación de licencias a usuarios del tenant del cliente (GDAP y Graph en el tenant del cliente) queda fuera de alcance.

## Consecuencias

- Hay que cambiar `signInAudience` a `AzureADMultipleOrgs` en las apps del API y del portal (`scripts/enable-customer-self-service.sh`) y activar `CUSTOMER_SELF_SERVICE=true`.
- El primer usuario de cada cliente ve la pantalla de consentimiento de Microsoft. Si la política de su tenant exige consentimiento de administrador, debe darlo su administrador.
- Las pruebas y las mutaciones de control cubren: roles ignorados desde tenants externos, el aislamiento por tenant y el flujo de solicitudes.
