# Despliegue en Azure — dev

| Parámetro | Valor |
|-----------|-------|
| Suscripción | `az-ccoetrans-jun01-2026-dev-1000USD-01-gt` (`e466318d-ef62-4f4e-ab2d-2e882deee851`) |
| Tenant | `8df36837-d765-4300-a5a6-bcaf332575f9` |
| Resource group | `rg-csp-commerce-hub-dev` (eastus2) |
| PostgreSQL | **centralus**: la suscripción tiene restringido PostgreSQL Flexible Server en eastus2, eastus, southcentralus y westus2 (verificado el 2026-10-19) |
| Identidad de despliegue | `id-csp-` (rg-csp-analytics-dev), **compartida** con csp-regional-analytics por decisión del propietario; credencial federada `github-csp-commerce-hub-dev` |
| App Entra de la API | `csp-commerce-hub-api-dev` (`260de6b2-077a-4abb-8605-e4c4fd0f8e98`), tokens v2, roles PlatformAdmin/PartnerOperator/FinanceAnalyst |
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

`scripts/enable-customer-self-service.sh` (lo ejecuta un administrador de Entra del tenant del partner; es idempotente):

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

## Desplegar

```bash
gh workflow run deploy-dev.yml -R alberperez/csp-commerce-hub --ref <rama>
```

## Riesgos aceptados en dev

- Identidad de despliegue compartida y con Contributor en la suscripción (SEC-04: migrar a una identidad dedicada con alcance al RG).
- PostgreSQL público restringido a servicios de Azure; hay que pasar a red privada antes de producción.
- La API es administradora Entra de PostgreSQL y aplica las migraciones al arrancar; en producción, paso de release con aprobación y rol de mínimo privilegio.
- El environment `dev` no tiene revisores obligatorios ni restricción de ramas; conviene añadirlos.
- Latencia entre regiones eastus2 ↔ centralus.
