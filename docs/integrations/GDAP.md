# GDAP — relación de administración delegada (GDAP-01)

Portado de portal-soporte (`Partner/Models.cs` «GdapCalculo», `PartnerCenterService.ObtenerGdapAsync`, tarjeta «Soporte Gestionado» y columna GDAP de `Admin.cs`).

## Qué hace

- **Lectura** (solo lectura) de `GET https://graph.microsoft.com/v1.0/tenantRelationships/delegatedAdminRelationships?$top=300` con la misma credencial de aplicación sin secretos (identidad administrada federada) y el mismo `GraphAuthHandler` que la facturación (`Billing/GraphBillingClient.cs`). Sigue `@odata.nextLink` solo en el host de Graph configurado y como máximo `Gdap:MaxPages` páginas.
- **Cuándo**: al terminar cada sincronización de **Clientes** (la diaria programada de SYNC-ONLINE-01 o la manual de la consola «Sincronización»). Un fallo de Graph **nunca** hace fallar la sincronización de clientes.
- **Tablas** (migración `Gdap01`):
  - `gdap_relationships`: una fila por relación (`GraphId` único), con el tenant del cliente, la organización del Hub (si existe), estado de Graph en minúsculas, fechas y `autoExtendDuration`. `LastReadId` indica la última lectura que la devolvió; solo cuentan las de la última lectura buena (las demás quedan como historial). Refrescar solo `LastReadId`/`LastSyncedAt` no genera auditoría ni nuevo sello de concurrencia. Filtro de EF y **RLS** por organización: un cliente solo ve las relaciones de su organización; las de tenants sin organización en el Hub solo las ve el partner.
  - `gdap_reads`: cada intento (inicio, fin, éxito, relaciones y clientes leídos, error saneado: código HTTP y código de error de Graph, nunca el mensaje ni el cuerpo).
- **Control de coherencia** (como portal-soporte): si Graph responde sin ninguna relación con cliente, la lectura no se considera confiable (probable falta de permiso o de visibilidad) y se registra como fallida.
- **Vigencia**: si la última lectura buena tiene más de `Gdap:StaleAfterHours` (72 h por defecto), todos los clientes aparecen «Sin verificar». Una lectura fallida posterior no borra el último estado bueno mientras esté vigente.

## Cálculo del estado (igual que «GdapCalculo»)

Se toma la mejor relación del cliente:

| Estado | Regla |
|---|---|
| `Active` (Activo) | Alguna relación `active`/`expiring` sin fin o con fin futuro. |
| `Expiring` (Por vencer) | Como la anterior, pero vence en ≤ `Gdap:ExpiringDays` (30) días y ninguna se renueva sola (`autoExtendDuration` vacío, `PT0S` o `P0D`). |
| `Pending` (Pendiente de aprobación) | Ninguna activa y alguna `approvalpending`, `approved` o `activating`. |
| `Expired` (Vencido / No activo) | Solo relaciones pasadas (cualquier otro estado salvo `created`); se muestra la fecha de fin más reciente. |
| `None` (Sin relación) | Sin relaciones, o solo `created` (aún no enviada al cliente). |
| `Unverified` (Sin verificar) | Sin una lectura buena y vigente de Graph. |

## API

- `GET /api/v1/organizations/{id}/gdap` (miembros de la organización; 404 a otros): `{ enabled, state, endsAt, autoExtends, checkedAt }`. Con `Gdap:Enabled=false` responde `enabled=false` y el portal oculta la tarjeta.
- `GET /api/v1/gdap/summary` (personal del partner): últimas lecturas, si el dato está verificado, último error y clientes por estado.
- `GET /api/v1/organizations?gdap=<Estado>`: el personal del partner filtra por estado; cada organización trae `gdap` (nulo para clientes o con la lectura apagada).

## Portal

- **Inicio del cliente** (`/portal`): tarjeta «Soporte Gestionado {marca}» con el estado (activo, por vencer, pendiente de aprobación, no activo, sin verificar), vigencia, renovación automática y a quién contactar. Con HOME-01, la tarjeta pasa al bloque «Tu servicio con nosotros».
- **Consola → Organizaciones**: columna GDAP con la fecha, filtro por estado y resumen con la última lectura, el aviso de «Sin verificar» y los conteos por estado (cada conteo filtra la lista).

## Configuración (`Gdap`)

| Clave | Defecto | Descripción |
|---|---|---|
| `Enabled` | `false` | **Apagado** hasta el consentimiento del permiso. Apagado: no se llama a Graph y el portal oculta todo lo de GDAP. |
| `GraphBaseUrl` | `https://graph.microsoft.com/v1.0/` | Debe ser https. |
| `ExpiringDays` | `30` | Días para «Por vencer». |
| `StaleAfterHours` | `72` | Antigüedad máxima de la última lectura buena. |
| `MaxPages` | `60` | Límite de páginas (300 relaciones cada una). |

Infra: parámetro Bicep `gdapEnabled` (→ `Gdap__Enabled`) y variable de GitHub `GDAP_ENABLED` en `deploy-dev.yml`/`deploy-prod.yml`.

## Para activar

1. En la app registrada del partner (la misma de Partner Center y facturación), conceder el permiso de **aplicación** de Microsoft Graph `DelegatedAdminRelationship.Read.All` con **consentimiento de administrador**.
2. Poner `GDAP_ENABLED=true` (o `Gdap__Enabled=true`) y desplegar.
3. Lanzar una sincronización de **Clientes** desde la consola o esperar la diaria; revisar el resumen GDAP en «Organizaciones».

Salida HTTPS necesaria: `graph.microsoft.com` (ya usada por facturación y notificaciones).
