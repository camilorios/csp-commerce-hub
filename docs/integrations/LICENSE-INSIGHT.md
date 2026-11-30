# Insight de licencias y uso de Microsoft 365 (LICENSE-INSIGHT-01)

**Fase 1** (aprobada por Alber el 30/11/2026): API y job, **sin interfaz**. El partner puede relanzar la lectura de un cliente y
consultar la última corrida y sus resúmenes por la API. El portal del cliente queda para la fase 2.

Todo viene **apagado** (`LicenseInsight:Enabled=false`): sin la bandera no se llama a Microsoft Graph, el job no hace nada y los
endpoints responden **404**.

## Qué hace

Por cada cliente (organización `Active`, vinculada a un tenant y con el **portal de autoservicio activo**, es decir, con al
menos un acceso registrado, como lo cuenta «Portales de autoservicio»), una vez por semana:

1. Pide un token **app-only** (`client_credentials`) de la app multi-tenant del portal (`ed6c0188-…` en dev) **en el tenant del
   cliente**.
2. Lee de Microsoft Graph, solo con `GET`:
   - `v1.0/reports/getM365AppUserDetail`, `getEmailActivityUserDetail`, `getTeamsUserActivityUserDetail` y
     `getOffice365ActiveUserDetail` (`period` = `LicenseInsight:Period`: D7, D30, D90 o D180; CSV).
   - `v1.0/users?$select=id,userPrincipalName,displayName,department,jobTitle,city,country,companyName,accountEnabled,assignedLicenses,userType`
     con paginación (`@odata.nextLink`, solo en el host de Graph).
   - `v1.0/subscribedSkus` y `v1.0/organization` (se comprueba que el tenant leído es el del cliente).
   - Con `LicenseInsight:IncludeCopilot=true` (**activado por defecto**, decisión de Alber del 30/11/2026),
     `beta/reports/getMicrosoft365CopilotUsageUserDetail`. Si el endpoint beta falla (no disponible, sin licencia de
     Copilot, 4xx/5xx o error de red), Copilot se marca como **no medible** (`copilotAvailable=false`) y **la corrida
     sigue**. Se apaga con `LicenseInsight:IncludeCopilot=false` (`LICENSE_INSIGHT_INCLUDE_COPILOT=false`).
3. Calcula, con la misma lógica que `Reporte-Adopcion-M365.ps1` (líneas 1-700, portada a C# en
   `apps/api/LicenseInsight/LicenseInsightCalculator.cs`):
   - **Herramientas incluidas** por usuario: catálogo `$ToolCatalog` (regex sobre el nombre del plan de servicio), solo planes
     con `appliesTo = User` que el administrador **no** deshabilitó (`disabledPlans`).
   - **Uso por herramienta** en el periodo (Word, Excel, PowerPoint, OneNote, correo = Outlook o correos enviados/leídos,
     Teams = mensajes, llamadas o reuniones, OneDrive/SharePoint/Copilot = última actividad desde la fecha de corte).
   - **Segmentos**: *Inactivo* (no usa ninguna), *Bajo* (< 40 %), *Medio* (40 % a < 80 %), *Alto* (≥ 80 %), y «sin
     herramientas medibles».
   - **Resúmenes** por herramienta, plataforma (Windows, Mac, Web, Móvil), segmento y departamento.
   - **Inventario por licencia**: compradas, asignadas, disponibles, en advertencia, suspendidas, asignadas a cuentas
     deshabilitadas, usuarios analizados, activos y sin actividad, adopción promedio y herramientas incluidas. 10 000 o más
     unidades = **ilimitada** (licencias gratuitas o de prueba).
   - Como el script: solo usuarios `Member`, sin cuentas deshabilitadas (`LicenseInsight:IncludeDisabled=false`),
     comparaciones sin distinguir mayúsculas y redondeo a un decimal.
4. Guarda la corrida (`license_insight_runs`), el detalle por usuario (`license_insight_users`) y el resumen por licencia
   (`license_insight_licenses`), todas con `OrganizationId`, filtros globales de EF y **Row-Level Security** en PostgreSQL.

### Nombres ocultos

Si el tenant tiene activado «Mostrar nombres ocultos de usuarios, grupos y sitios en todos los informes», los UPN de los
reportes llegan como *hashes* (sin `@`). El Hub **nunca** cambia esa configuración (no hace `PATCH` a
`admin/reportSettings`, a diferencia del script): guarda solo los agregados por licencia y herramienta (licenciados por
herramienta, inventario de licencias), **no** guarda detalle por usuario y marca `namesConcealed=true`. El uso, los
segmentos, las plataformas y los departamentos quedan vacíos o en `null` porque no se pueden cruzar con los usuarios. Para
tener el detalle, el administrador del cliente desactiva la opción en *Centro de administración de Microsoft 365 →
Configuración → Configuración de la organización → Servicios → Informes*.

### Estados de la corrida

| Estado | Significado |
|---|---|
| `Pending` / `Running` | En cola o en curso (una sola activa por cliente, en cualquier réplica). |
| `Succeeded` | Leída y guardada. |
| `ConsentRequired` | Graph o Entra respondió **401/403**, o un código AADSTS de falta de consentimiento (p. ej. AADSTS700016, AADSTS65001, AADSTS7000229): el cliente no ha autorizado los permisos nuevos. Hay que enviarle de nuevo el enlace de consentimiento. |
| `Failed` | Otro error (Graph no disponible o limitado, credencial mal configurada, red). El mensaje guardado solo lleva el estado HTTP y el código de error de Graph, nunca cuerpos ni tokens. Una corrida «Running» de una réplica que se detuvo se cierra como fallida tras `StaleRunAfter` (2 h). |

## Endpoints (solo partner en la fase 1)

| Método y ruta | Política | Respuesta |
|---|---|---|
| `GET /api/v1/organizations/{id}/license-insight` | `PartnerStaff` (PlatformAdmin, PartnerOperator, FinanceAnalyst) | `LicenseInsightOverviewDto`: última corrida (cualquier estado) y el informe de la última corrida correcta (resúmenes por herramienta, plataforma, segmento y departamento, e inventario por licencia). |
| `POST /api/v1/organizations/{id}/license-insight/runs` | `ManageOrganizations` (PlatformAdmin, PartnerOperator), como el paso de sincronización del «Relanzar» de PORTAL-SS-ADMIN-01 | **202** con la corrida en cola. **409** `license-insight-not-linked` (sin tenant), `license-insight-organization-inactive` (no está Active) o `license-insight-already-running` (con `runId`). |

Clientes → **403**. Sin `LicenseInsight:Enabled` → **404** en ambos.

## Permisos que hay que agregar a la app del portal

Permisos de **aplicación** (no delegados) de Microsoft Graph en la app del portal (`ed6c0188-0a1a-4053-b307-788e5452229c` en dev):

| Permiso | ID (app role) | Para qué |
|---|---|---|
| `Reports.Read.All` | `230c1aed-a721-4c5d-9cb4-a90514e508ef` | Reportes de uso de Microsoft 365 (y Copilot). |
| `User.Read.All` | `df021288-bdef-4463-88db-98f22de89214` | Usuarios, departamento y licencias asignadas (`assignedLicenses`, `disabledPlans`). |
| `Organization.Read.All` | `498476ce-e0fe-48b0-b801-37ba7e2685c6` | `subscribedSkus` y `organization`. |

No se pide `ReportSettings.ReadWrite.All`: el Hub no revela nombres ocultos.

Con los scripts (no se ejecutan solos; la opción viene **apagada**):

```bash
LICENSE_INSIGHT_PERMISSIONS=1 PORTAL_URL=https://<portal> ./scripts/register-portal-app.sh
# o, sobre la app ya multi-tenant:
LICENSE_INSIGHT_PERMISSIONS=1 ./scripts/enable-customer-self-service.sh
```

Ambos llaman a `ensure_license_insight_graph_roles` (`scripts/lib/entra-single-app.sh`), que agrega los tres permisos a
`requiredResourceAccess` de Graph conservando los que ya tiene. A mano: *Entra ID → Registros de aplicaciones → la app del
portal → Permisos de API → Agregar → Microsoft Graph → Permisos de aplicación*.

### Consentimiento de los clientes

El **enlace de adminconsent existente** del portal concede todo lo que lista `requiredResourceAccess`, también estos
permisos:

```
https://login.microsoftonline.com/{tenant-del-cliente}/adminconsent?client_id=ed6c0188-0a1a-4053-b307-788e5452229c
```

Los clientes que **ya autorizaron** el portal antes de este cambio **deben volver a autorizar** (un Administrador global abre
el enlace otra vez): el consentimiento anterior no incluye permisos de aplicación nuevos. Mientras no lo hagan, sus corridas
quedan en `ConsentRequired` y no afectan a nadie más.

## Credencial: federada con la identidad administrada (recomendada)

`LicenseInsight:Credential:Mode = FederatedManagedIdentity` (por defecto). Sin secretos: la identidad administrada de la API
obtiene un token para `api://AzureADTokenExchange` y la app del portal lo acepta como *client assertion* gracias a una
**credencial federada**. Funciona en el tenant de cada cliente porque la app es multi-tenant.

Crear la credencial federada (una vez, en el tenant del partner; `<mi-principal-id>` es el *object (principal) ID* de la
identidad `id-<prefijo>-api`, `<partner-tenant-id>` el tenant del partner):

```bash
az ad app federated-credential create --id ed6c0188-0a1a-4053-b307-788e5452229c --parameters '{
  "name": "cspch-api-license-insight",
  "issuer": "https://login.microsoftonline.com/<partner-tenant-id>/v2.0",
  "subject": "<mi-principal-id>",
  "audiences": ["api://AzureADTokenExchange"],
  "description": "LICENSE-INSIGHT-01: la API (identidad administrada) pide tokens app-only de la app del portal"
}'
```

Configuración que pone Bicep: `LicenseInsight__Credential__ClientId = portalClientId` y
`LicenseInsight__Credential__ManagedIdentityClientId` = client ID de la identidad de la API. Vacíos, se usan
`Authentication:EntraId:Audience` y `PartnerCenter:ManagedIdentityClientId`.

**Alternativa: certificado** (`Mode = Certificate`): `CertificatePath` (PFX/PEM montado, p. ej. desde Key Vault) con
`CertificatePassword` desde un secreto de configuración, o `CertificateThumbprint` (almacén `CurrentUser\My`). La clave
pública se sube a la app del portal (*Certificados y secretos*). Nunca hay secretos en el código.

## Configuración

| Clave | Por defecto | Bicep / variable de deploy |
|---|---|---|
| `LicenseInsight:Enabled` | `false` | `licenseInsightEnabled` / `LICENSE_INSIGHT_ENABLED` (`false`) |
| `LicenseInsight:IncludeCopilot` | `true` | `licenseInsightIncludeCopilot` / `LICENSE_INSIGHT_INCLUDE_COPILOT` (`true`) |
| `LicenseInsight:Period` | `D30` | — |
| `LicenseInsight:IncludeDisabled` | `false` | — |
| `LicenseInsight:GraphBaseUrl` / `GraphBetaBaseUrl` | `https://graph.microsoft.com/v1.0/` / `…/beta/` | — |
| `LicenseInsight:Credential:Mode` | `FederatedManagedIdentity` | — |
| `LicenseInsight:Credential:ClientId` / `ManagedIdentityClientId` | vacíos (ver arriba) | `portalClientId` / identidad de la API |
| `LicenseInsight:Schedule:Enabled` / `DayOfWeek` / `HourUtc` / `CheckInterval` | `true` / `Monday` / `11` / `00:30:00` | — |
| `LicenseInsight:MaxPages` / `StaleRunAfter` | `200` / `02:00:00` | — |

El job corre dentro de la API (como la importación automática de facturación): necesita `apiMinReplicas >= 1`. Una corrida
programada por cliente y semana ISO (clave única entre réplicas), una a la vez por réplica.

## Pendiente para la fase 2

- Vista del cliente en el portal de autoservicio (sus licencias, uso y licencias sin uso) y vista en la consola del partner.
- Endpoint del detalle por usuario (paginado) y exportación.
- Retención del detalle por usuario (hoy se guardan todas las corridas).
- Nombres comerciales oficiales de las licencias (el script descarga el CSV de Microsoft; el Hub usa la lista básica).
