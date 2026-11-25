# Despliegue en Azure — dev

| Parámetro | Valor |
|-----------|-------|
| Suscripción | `az-ccoetrans-jun01-2026-dev-1000USD-01-gt` (`e466318d-ef62-4f4e-ab2d-2e882deee851`) |
| Tenant | `8df36837-d765-4300-a5a6-bcaf332575f9` |
| Resource group | `rg-csp-commerce-hub-dev` (eastus2) |
| PostgreSQL | **centralus**: la suscripción tiene restringido PostgreSQL Flexible Server en eastus2, eastus, southcentralus y westus2 (verificado el 2026-10-19) |
| Identidad de despliegue | `id-csp-` (rg-csp-analytics-dev), **compartida** con csp-regional-analytics por decisión del propietario; credencial federada `github-csp-commerce-hub-dev` |
| App Entra de la API | `csp-commerce-hub-api-dev` (`260de6b2-077a-4abb-8605-e4c4fd0f8e98`), tokens v2, roles PlatformAdmin/PartnerOperator/FinanceAnalyst |
| App Entra del portal | `csp-commerce-hub-portal-dev` (`ed6c0188-0a1a-4053-b307-788e5452229c`); desde ACCESS-AUTO-03 (`singleAppAuth=true`) es la **única** app: expone `api://ed6c0188-…/access_as_user`, tokens v2, `wids` y los roles del partner |
| Workflow | `.github/workflows/deploy-dev.yml` (manual, environment `dev`, OIDC) |

## Arquitectura

```mermaid
flowchart LR
  GH[GitHub Actions env dev] -->|OIDC id-csp-| RG
  subgraph RG[rg-csp-commerce-hub-dev]
    ACR[(ACR Basic)]
    subgraph CAE[Container Apps eastus2]
      API[ca-cspch-dev-api]
      WEB[ca-cspch-dev-web]
    end
    KV[Key Vault]
    LA[Log Analytics + App Insights]
    PG[(PostgreSQL B1ms centralus, solo Entra)]
  end
  API -->|token MI id-cspch-dev-api| PG
  API --> LA
  ACR -->|AcrPull MI| API & WEB
```

## Controles

- Sin secretos: GitHub entra con OIDC y la API accede a PostgreSQL con un token Entra de su identidad administrada (`passwordAuth: Disabled`).
- Imágenes inmutables (`:<sha>`), escaneadas con Trivy antes de subirse.
- Guard de suscripción en el workflow y what-if antes de aplicar.
- Presupuesto del RG de 100 USD/mes, con alertas al 50 %, al 80 % y al 100 % previsto.
- Partner Center deshabilitado.
- Smoke tests: `/health` 200, `/health/ready` 200, `/api/v1/organizations` 401 y la web 200.

## Cambios para Guatemala (2026-10-19)

- `PartnerCenter:DefaultCountryCode` y `CatalogCountries` = **GT**. La sync de clientes alinea el país de todas las organizaciones vinculadas.
- `Marketplace:LocalCurrency` vacío: solo USD.
- API con `minReplicas = 1` (`apiMinReplicas`), para que las syncs en segundo plano no se interrumpan al escalar a cero. Costo adicional estimado de ~10–35 USD/mes según uso. Se podrá volver a 0 cuando las syncs pasen a Service Bus y a un worker dedicado (PC-03).

## Costo mensual estimado (USD, precios de lista)

| Recurso | Estimado |
|---------|----------|
| PostgreSQL B1ms + 32 GB | ~16 |
| ACR Basic | ~5 |
| Container Apps (consumo, min 0) | ~0–5 |
| Log Analytics / App Insights (tope 1 GB/día) | ~0–5 |
| Key Vault, identidades | < 1 |
| **Total** | **~25–30** |

## Configuración inicial (ya ejecutada el 2026-10-19)

`scripts/bootstrap-azure.sh`: RG, registro de app, credencial federada, rol *Role Based Access Control Administrator* sobre el RG para `id-csp-` y variables del environment `dev`.

## Acceso de clientes (multi-tenant, ADR 0005)

> **ACCESS-AUTO-03:** desde este cambio el script deja **una sola app** (la del portal) y los pasos 1-3 de abajo quedan
> como historia del modelo de dos apps. Usa [Una sola app (ACCESS-AUTO-03, migración)](#una-sola-app-access-auto-03-migración).

Modelo anterior (dos apps). `scripts/enable-customer-self-service.sh` hacía (lo ejecuta un administrador de Entra del tenant del partner; es idempotente):

1. Pone `signInAudience = AzureADMultipleOrgs` en las apps del API y del portal.
2. Añade el portal (`ed6c0188-0a1a-4053-b307-788e5452229c`) a `api.knownClientApplications` de la app del API (`260de6b2-077a-4abb-8605-e4c4fd0f8e98`), conservando los clientes que ya estén listados (`PATCH` de Graph `applications(appId='…')` con `az rest`), y lo verifica. Es el **consentimiento combinado**: al consentir el portal, Entra crea también el *service principal* del API en el tenant del cliente. Sin este paso, los usuarios de los clientes reciben **AADSTS650052**.
3. Pone `groupMembershipClaims = DirectoryRole` en la app del API para que sus tokens traigan `wids` (ACCESS-AUTO-01; si ya tiene otro valor que no incluye `DirectoryRole`, falla sin cambiarlo y hay que ajustarlo a mano).
4. Activa `CUSTOMER_SELF_SERVICE=true` en el environment `dev`; después hay que volver a desplegar.

Opcional: `CUSTOMER_ACCESS_REQUIRE_ACTIVE_GDAP=true` exige además GDAP activo (solo con `GDAP_ENABLED=true`; si no, se ignora con una advertencia al arrancar). Ver [CUSTOMER-ACCESS.md](../integrations/CUSTOMER-ACCESS.md).

Comprobación (solo lectura):

```bash
az rest --method GET --uri "https://graph.microsoft.com/v1.0/applications(appId='260de6b2-077a-4abb-8605-e4c4fd0f8e98')?\$select=api" \
  --query "api.knownClientApplications"
```

**Consentimiento del administrador del cliente.** Cada cliente lo da una sola vez para toda su organización. Envía a su administrador de Microsoft 365 (Administrador global, de aplicaciones o de aplicaciones en la nube) este enlace:

```text
https://login.microsoftonline.com/{tenant-del-cliente}/adminconsent?client_id=ed6c0188-0a1a-4053-b307-788e5452229c
```

`{tenant-del-cliente}` es el ID del tenant o su dominio (`contoso.onmicrosoft.com`); con `organizations`, el tenant es el de la cuenta con la que entra el administrador. Si un usuario del cliente intenta entrar antes, el portal le muestra este mismo enlace, construido con el tenant del error. Tras el consentimiento, los Administradores globales del cliente entran automáticamente (con PIM, con el rol activado antes de iniciar sesión); el resto ve el motivo del rechazo.

## Una sola app (ACCESS-AUTO-03, migración)

Objetivo: que el Administrador global de un cliente entre sin **AADSTS650052** y sin crear nada a mano en su tenant. El
portal (`ed6c0188-0a1a-4053-b307-788e5452229c`) pasa a pedir el token para sí mismo y la API acepta esa audiencia; la del
API viejo (`260de6b2-077a-4abb-8605-e4c4fd0f8e98`) sigue aceptada mientras dure la migración. Detalle:
[CUSTOMER-ACCESS.md](../integrations/CUSTOMER-ACCESS.md#una-sola-app-y-alta-en-vivo-access-auto-03) y ADR 0005.

1. **Entra (Cloud Shell, tenant del partner, administrador de Entra).** Idempotente; solo cambia la app del portal:

   ```bash
   git -C csp-commerce-hub pull && cd csp-commerce-hub
   PORTAL_URL=https://ca-cspch-dev-web.yellowtree-df56856d.eastus2.azurecontainerapps.io \
     bash scripts/enable-customer-self-service.sh
   ```

   Deja la app del portal con `AzureADMultipleOrgs`, `api://ed6c0188-…/access_as_user`, `requestedAccessTokenVersion = 2`,
   `groupMembershipClaims = DirectoryRole`, sus permisos requeridos = su propio scope (sin el API viejo), los roles del
   partner copiados del API **con sus asignaciones** (`COPY_ROLE_ASSIGNMENTS=0` para no copiarlas) y el consentimiento en
   el tenant del partner; al final verifica todo. Si `gh` está disponible pone `CUSTOMER_SELF_SERVICE=true` y
   `ENTRA_SINGLE_APP=true` en el environment `dev` (`SET_GH_VARS=0` para no tocarlas). Comprobación (solo lectura):

   ```bash
   az rest --method GET --uri "https://graph.microsoft.com/v1.0/applications(appId='ed6c0188-0a1a-4053-b307-788e5452229c')?\$select=signInAudience,identifierUris,groupMembershipClaims,api,requiredResourceAccess,appRoles" \
     --query "{aud:signInAudience, uris:identifierUris, gmc:groupMembershipClaims, ver:api.requestedAccessTokenVersion, scopes:api.oauth2PermissionScopes[].value, rra:requiredResourceAccess[].resourceAppId, roles:appRoles[].value}"
   ```

2. **Parámetros del despliegue** (variables del environment `dev` o `-p` del `az deployment group create` de Cloud Shell):

   | Variable (GitHub) | Parámetro Bicep | Valor |
   |---|---|---|
   | `ENTRA_SINGLE_APP` | `singleAppAuth` | `true` |
   | `ENTRA_ACCEPT_LEGACY_AUDIENCE` | `acceptLegacyApiAudience` | `true` (por defecto) durante la migración; `false` cuando nadie use el API viejo |
   | `ENTRA_PORTAL_CLIENT_ID` | `portalClientId` | `ed6c0188-0a1a-4053-b307-788e5452229c` (obligatorio con `singleAppAuth`: vacío, la API no arranca) |
   | `ENTRA_API_AUDIENCE` | `apiAudience` | `260de6b2-077a-4abb-8605-e4c4fd0f8e98` (sin cambios: es la audiencia transitoria) |
   | `CUSTOMER_SELF_SERVICE` | `customerSelfService` | `true` |
   | `PARTNER_CENTER_ENABLED` | `partnerCenterEnabled` | `true` para el alta en vivo; con `false` solo entran clientes ya sincronizados |
   | `CUSTOMER_LIVE_TENANT_LOOKUP` | `customerLiveTenantLookup` | `true` (por defecto) |

   Resultado en los contenedores: API `Authentication__EntraId__Audience = ed6c0188-…`,
   `Authentication__EntraId__AdditionalAudiences__0 = 260de6b2-…`, `CustomerAccess__LiveTenantLookup = true`; web
   `PORTAL_ENTRA_API_SCOPE = api://ed6c0188-…/access_as_user`.

3. **Desplegar** la imagen de este cambio (API y web) con esos parámetros (workflow `deploy-dev.yml` o el script de Cloud
   Shell de siempre).

4. **Job de migración con la imagen nueva.** ACCESS-AUTO-03 no trae migraciones, pero el job debe quedar con la imagen
   desplegada (el entorno `Dev` no migra al arrancar):

   ```bash
   RG=rg-csp-commerce-hub-dev; SHA=<sha-desplegado>
   ACR=$(az acr list -g "$RG" --query "[0].loginServer" -o tsv)
   az containerapp job update -g "$RG" -n job-cspch-dev-migrate --image "$ACR/csp-commerce-api:$SHA"
   az containerapp job start -g "$RG" -n job-cspch-dev-migrate
   az containerapp job execution list -g "$RG" -n job-cspch-dev-migrate --query "[0].{status:properties.status, start:properties.startTime}" -o table
   ```

5. **Probar.** Personal del partner: cerrar sesión y volver a entrar (el token nuevo es para el portal y sus roles salen de
   la app empresarial del **portal**). Cliente CCoE (`admin@…`, tenant `cdffd03c-…`): entrar a `/portal`; si su
   organización no estaba sincronizada, el log muestra `Customer tenant cdffd03c-… onboarded from Partner Center` y la
   consola, una sincronización «Primer inicio de sesión». Si la organización no autorizó todavía la app, el portal ofrece
   el enlace `adminconsent` (consiente solo al portal: un único *service principal*). Logs:

   ```bash
   az containerapp logs show -g rg-csp-commerce-hub-dev -n ca-cspch-dev-api --type console --tail 300 --format text \
     | grep -Ei "Entra token rejected|onboarded from Partner Center|Live customer lookup|Customer access"
   ```

6. **Cerrar la migración** (cuando ningún token del API viejo siga en uso, p. ej. al día siguiente): `acceptLegacyApiAudience=false`
   y redeploy. Opcional después: quitar los roles y asignaciones de la app empresarial del API viejo. Volver atrás:
   `singleAppAuth=false` y redeploy (el API viejo no se tocó).

## Catálogo: términos y ciclos de los borradores (CATALOG-SYNC-02)

La sincronización del catálogo solo crea borradores para `PartnerCenter:CatalogDraftTermCycles`. El valor por defecto
(`P1Y/monthly,P1M/monthly`: contrato anual y contrato mensual, ambos con facturación mensual) es el que vende el partner, así
que **no hace falta configurar nada** en dev. Para cambiarlo, variable de entorno de la API:

| Variable | Ejemplo | Notas |
|---|---|---|
| `PartnerCenter__CatalogDraftTermCycles` | `P1Y/monthly,P1M/monthly` | Lista separada por comas. Vacía = el valor por defecto |
| `PartnerCenter__CatalogDraftTermCycles__0`, `__1`… | `P1Y/monthly`, `P1M/monthly` | Mismo valor como arreglo |

Una combinación que el portal no vende (p. ej. `P1M/annual`) impide que la API arranque. Hoy `infra/main.bicep` no la
expone como parámetro: una variable puesta a mano en la Container App se pierde en el siguiente despliegue de Bicep.
La migración `CatalogSync02` (dos columnas enteras en `sync_runs`) va con el job de migración de siempre. En la primera
ejecución tras desplegar, los borradores P1Y/annual que creó CATALOG-SYNC-01 y nadie tocó se eliminan (borrado lógico,
auditado); ver [`MARKETPLACE.md`](../integrations/MARKETPLACE.md#términos-y-ciclos-de-los-borradores-catalog-sync-02).

## Desplegar

```bash
gh workflow run deploy-dev.yml -R personal-org-all/csp-commerce-hub --ref <rama>
```

## Shell del portal (`PORTAL_UI_SHELL`, UI-FLAG-01)

El contenedor web lee `PORTAL_UI_SHELL` en tiempo de ejecución (`apps/web/lib/config.ts`, `app/layout.tsx` es
`force-dynamic`): no hace falta reconstruir la imagen para cambiarlo, solo redesplegar. `v2` activa el rediseño de la
consola y del portal de autoservicio (CSPHUB-UI fase 1); `v1` (por defecto) deja el diseño anterior.

La variable sale del parámetro Bicep `portalUiShell` (`@allowed ['v1','v2']`, por defecto `v1`), que los workflows
toman de la variable de GitHub `PORTAL_UI_SHELL` del environment (`deploy-dev.yml` con environment `dev`,
`deploy-prod.yml` con `prod`; sin variable, `v1`). **No la pongas a mano en el container app**: el siguiente
despliegue la sobrescribe con el valor del parámetro.

```bash
# Activar v2 en dev (y redesplegar)
gh variable set PORTAL_UI_SHELL --env dev --body v2 -R personal-org-all/csp-commerce-hub
gh workflow run deploy-dev.yml -R personal-org-all/csp-commerce-hub --ref main

# Volver a v1
gh variable set PORTAL_UI_SHELL --env dev --body v1 -R personal-org-all/csp-commerce-hub   # o: gh variable delete PORTAL_UI_SHELL --env dev ...
```

Producción queda en `v1` mientras no se defina `PORTAL_UI_SHELL` en el environment `prod`.

## Riesgos aceptados en dev

- Identidad de despliegue compartida y con Contributor en la suscripción (SEC-04: migrar a una identidad dedicada con alcance al RG).
- PostgreSQL público restringido a servicios de Azure; hay que pasar a red privada antes de producción.
- La API es administradora Entra de PostgreSQL y aplica las migraciones al arrancar; en producción, paso de release con aprobación y rol de mínimo privilegio.
- El environment `dev` no tiene revisores obligatorios ni restricción de ramas; conviene añadirlos.
- Latencia entre regiones eastus2 ↔ centralus.
