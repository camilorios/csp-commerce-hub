# Insight de licencias y uso de Microsoft 365 (LICENSE-INSIGHT-01)

**Fase 1** (aprobada por Alber el 30/11/2026): API y job. El partner puede relanzar la lectura de un cliente y consultar la
última corrida y sus resúmenes por la API.

**Fase 2**: detalle por usuario paginado, exportación a Excel, sección «Uso de licencias» del portal de autoservicio (solo el
Administrador global del cliente, solo lectura) y vista por cliente en la consola del partner. Ver
[Fase 2](#fase-2-portal-consola-detalle-y-excel).

**Fase 3**: estado del insight de cada cliente en «Portales de autoservicio» (consola) con «Relanzar insight». Ver
[Fase 3](#fase-3-estado-en-portales-de-autoservicio).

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

## Endpoints de la fase 1 (partner)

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

## Fase 2: portal, consola, detalle y Excel

### Endpoints nuevos

Todos leen la **última corrida correcta** (`Succeeded`) de la organización. Con `LicenseInsight:Enabled=false` responden **404**.

| Método y ruta | Política | Respuesta |
|---|---|---|
| `GET /api/v1/organizations/{id}/license-insight/users` | `PartnerStaff` (PlatformAdmin, PartnerOperator, FinanceAnalyst) | `LicenseInsightUserPageDto`: página del detalle por usuario. |
| `GET /api/v1/organizations/{id}/license-insight/export` | `PartnerStaff` | `.xlsx` (`uso-de-licencias-<fecha de corte>.xlsx`); **409** `license-insight-no-report` si no hay lectura correcta. |
| `GET /api/v1/organizations/{id}/license-usage` | `CustomerGlobalAdmin` | `LicenseInsightOverviewDto` del cliente, **sin** `requestedBy` ni `error` (texto técnico del partner). |
| `GET /api/v1/organizations/{id}/license-usage/users` | `CustomerGlobalAdmin` | Igual que el del partner. |
| `GET /api/v1/organizations/{id}/license-usage/export` | `CustomerGlobalAdmin` | Igual que el del partner. |

Parámetros de `/users`: `segment` (`Inactive`, `Low`, `Medium`, `High`, `NoMeasurableTools`), `sku` (part number exacto, sin
distinguir mayúsculas: `SPB` no coincide con `SPB_EDU`), `search` (UPN, nombre, departamento o cargo; máx. 100 caracteres),
`page` (desde 1) y `pageSize` (25 por defecto, máx. 100). Orden: menor adopción primero, luego UPN. Con nombres ocultos la
página viene vacía y `namesConcealed=true`. Las respuestas llevan `Cache-Control: no-store`.

El cliente **solo ve y exporta**: no hay ruta para relanzar en `/license-usage`, y `POST …/license-insight/runs` sigue en
`ManageOrganizations` (el cliente recibe 403).

### Cómo se identifica al Administrador global

El portal ya tenía el mecanismo (ACCESS-AUTO-01): un usuario de un tenant de cliente solo entra si su token trae en la claim
**`wids`** el rol *Administrador global* (`62e90394-69f5-4237-9190-012177145e10`; con PIM debe estar activado) y su tenant
(`tid`) es una organización Active; entonces queda como miembro `CustomerAdmin`. La fase 2 agrega la política
**`CustomerGlobalAdmin`** (`Security/CustomerGlobalAdminPolicy.cs`), que en cada petición vuelve a exigir:

1. usuario autenticado de un tenant **distinto** al del partner (el personal del partner usa los endpoints de la consola y
   recibe 403 en `/license-usage`);
2. el rol Administrador global en `wids` (`CustomerAccessRule.IsGlobalAdmin`, el mismo método de ACCESS-AUTO-01);

y el endpoint, que el usuario sea `CustomerAdmin` de la organización de la ruta (los filtros globales ya exigen que sea
miembro y que su `tid` sea el tenant de esa organización). Cualquier otra organización → **404**. En PostgreSQL, **RLS** aísla
además las tres tablas aunque se ignoraran los filtros de EF (prueba `Customer_NeverReadsAnotherOrganization_…` en
`api-postgres`).

En la UI, `MeDto.features.licenseInsight` dice si la función está encendida; la sección del cliente aparece cuando el usuario
es de un tenant de cliente, con acceso concedido y rol `CustomerAdmin` (que por ACCESS-AUTO-01 equivale a Administrador global).

### Excel

Sin dependencias nuevas: `LicenseInsight/XlsxWriter.cs` escribe un Office Open XML mínimo con `System.IO.Compression` (no hay
librería de Excel en el repo y así se evita una revisión de licencias y de vulnerabilidades como la de PDFsharp). Escribe
cadenas en línea (`inlineStr`), por lo que un valor que empieza por `=`, `+`, `-` o `@` es texto y nunca una fórmula, y quita
los caracteres que XML 1.0 no admite. Hojas, como las del script:

- **Resumen**: cliente, organización de Entra, periodo, fecha de corte, fechas de lectura y generación, usuarios analizados y
  licenciados, Copilot disponible, nombres ocultos; adopción por herramienta (Copilot «Sin datos de uso» si no hay reporte),
  plataformas, segmentos y departamentos.
- **Por usuario**: las columnas de «Detalle usuarios» (UPN, nombre, departamento, cargo, licencias, uso por herramienta,
  incluidas, no utiliza, adopción, segmento, plataformas, correos, Teams, última actividad), con encabezado fijo y autofiltro.
  Con nombres ocultos, una explicación de cómo desactivarlo.
- **Por licencia**: las de «Licencias» (compradas o «Ilimitada», asignadas, disponibles, en advertencia, suspendidas,
  asignadas a deshabilitadas, usuarios analizados, activos, sin actividad, % activos, adopción promedio, herramientas).

### Portal del cliente: «Uso de licencias»

`/portal/license-usage` (grupo «Suscripciones» del menú), solo para el Administrador global y con la bandera encendida:
tarjetas (licencias asignadas de las compradas, usuarios activos y sin actividad, adopción promedio, licencias sin uso =
compradas sin asignar + en usuarios sin actividad + en cuentas deshabilitadas, solo de pago), adopción por herramienta,
segmentos, inventario por licencia, tabla paginada por usuario con filtros y «Exportar a Excel». Siempre muestra la **fecha de
corte** del reporte y que Microsoft publica los datos con ≈ 48 h de retraso.

- **Nombres ocultos**: solo agregados y los pasos para desactivarlo (*Centro de administración de Microsoft 365 →
  Configuración → Configuración de la organización → Servicios → Informes*). El Hub nunca hace `PATCH` a `reportSettings`.
- **`ConsentRequired`**: aviso «Autorizar el insight de licencias» con el enlace adminconsent existente del portal
  (`adminConsentUrl`, tenant del cliente y regreso al portal).
- **Sin reporte de Copilot**: la fila de Copilot dice «Sin datos de uso».

### Consola del partner

`/portal/admin/license-insight` (grupo «Operación»), para todos los roles del partner: buscador de cliente y la misma vista
con exportación. **«Relanzar»** solo para `ManageOrganizations` (PlatformAdmin y PartnerOperator); FinanceAnalyst ve y exporta,
pero no relanza. Con `ConsentRequired` muestra el enlace de autorización del tenant del cliente con un botón para copiarlo y
el detalle técnico del error (solo al partner).

## Fase 3: estado en «Portales de autoservicio»

En la consola del partner (*Clientes y acceso*), con `LicenseInsight:Enabled=true` y `MeDto.features.licenseInsight`:

- **Pestaña «Portales de autoservicio»**: columna **«Insight de licencias»** por cliente con el estado de su última corrida
  (*Lectura correcta*, *En curso*, *Requiere autorización* = `ConsentRequired`, *Fallida* o *Sin lecturas*), la **última
  lectura correcta** (fecha y fecha de corte de los datos), aunque la última corrida haya fallado, y el enlace **«Ver
  insight»** a `/portal/admin/license-insight?org=<id>`. **«Relanzar insight»** (con confirmación) usa el
  `POST …/license-insight/runs` existente y solo aparece con `ManageOrganizations` (PlatformAdmin y PartnerOperator); no se
  ofrece a clientes suspendidos o sin tenant (la API respondería 409) y se deshabilita mientras hay una lectura en curso.
- **Columna «Portal de autoservicio» de la lista de clientes**: el mismo estado y enlace, en versión compacta, sin acciones.
- Con la bandera apagada no se muestra nada del insight.

### API

Sin rutas ni políticas nuevas: un campo opcional `licenseInsight` (`LicenseInsightStatusDto`) en `SelfServicePortalDto`
(`GET /api/v1/self-service-portals`, `PartnerStaff`) y en `OrganizationDto` (`GET /api/v1/organizations`, solo para el
personal del partner). Es `null` con la bandera apagada y para los usuarios de clientes.

| Campo | Significado |
|---|---|
| `state` | `Succeeded`, `InProgress` (`Pending` o `Running`), `ConsentRequired`, `Failed` o `NoRuns`, de la última corrida. |
| `latestRunId`, `latestRequestedAt`, `latestCompletedAt` | La última corrida (cualquier estado). |
| `lastSucceededAt`, `lastSucceededReportRefreshDate` | Fin de la última corrida correcta y su fecha de corte (`Report Refresh Date`). |

`LicenseInsightStatusReader` resuelve **una página en una sola consulta**: en PostgreSQL, dos `ROW_NUMBER() OVER (PARTITION BY
"OrganizationId" ORDER BY …)` sobre `license_insight_runs` (la última corrida por `CreatedAt` y la última correcta por
`CompletedAt`, el mismo orden que `GET …/license-insight`), apoyadas en el índice `(OrganizationId, CreatedAt)`. SQLite (pruebas
locales) no ordena por `DateTimeOffset`: lee las corridas de esas organizaciones (pocas columnas) en la misma consulta y elige
en memoria.

## Pendiente

- Retención del detalle por usuario (hoy se guardan todas las corridas).
- Nombres comerciales oficiales de las licencias (el script descarga el CSV de Microsoft; el Hub usa la lista básica).
