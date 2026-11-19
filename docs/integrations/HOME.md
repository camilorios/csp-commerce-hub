# Inicio del cliente (HOME-01)

Portado de portal-soporte (inicio del cliente y `EstadoServicios.cs`) sobre el modelo del Hub. En `/portal`, sección
**«Tu servicio con nosotros»** con cuatro tarjetas:

| Tarjeta | Fuente |
|---|---|
| **Plan de servicios administrados** (Microsoft 365 y Azure, o «Sin plan» con enlace a los planes) | `ManagedServicePlans.ActiveAsync` (MANAGED-01). Al fusionar MANAGED-02/PLAN-TAGS-01 se toma de las inscripciones. |
| **Licencias** (total de licencias en suscripciones activas, número de suscripciones activas, las 5 con más licencias, si tiene plan de Azure) | Suscripciones sincronizadas de Partner Center (`customer_subscriptions`). Las licencias **asignadas** requieren leer el directorio del cliente (Graph/GDAP) y quedan fuera de este PR; decisión de Alber (18/11/2026): se agregan después de GDAP-01, cuando la lectura GDAP esté activa. |
| **Casos de soporte activos** (nuevos, en curso o esperando al cliente; los 5 más recientes) | `support_cases` con los filtros vigentes: cada usuario ve sus casos (y, con SUPPORT-04, el admin los de su organización). |
| **Estado de los servicios Microsoft** (Microsoft 365, Power Platform, Microsoft Azure + hasta 3 eventos activos) | Feeds públicos, ver abajo. |

API: `GET /api/v1/organizations/{id}/home` (miembros; otro usuario recibe 404) y `GET /api/v1/service-status`
(cualquier usuario autenticado).

## Estado de servicios

`ServiceStatusMonitor` (servicio en segundo plano de la API) lee cada `ServiceStatus:RefreshMinutes` (5) los feeds
públicos, sin credenciales ni datos del cliente:

- Microsoft 365: `https://status.cloud.microsoft/api/feed/mac`
- Power Platform: `https://status.cloud.microsoft/api/feed/ppac`
- Azure: `https://rssfeed.azure.status.microsoft/en-us/status/feed/`

Reglas (las de portal-soporte): XML sin DTD ni entidades externas, máximo 1 MB y 20 ítems por feed; «Available»,
«Operational», «Resolved», «Restored» y «Normal» no son incidentes; «Interruption»/«Outage» es interrupción, lo demás
degradación; texto sin HTML y recortado; enlaces solo a `status.cloud.microsoft` y `azure.status.microsoft` (si no, la
página de estado de la fuente). Resultado en memoria por réplica (los clientes nunca llaman a Microsoft). Si un feed
falla se conserva su última lectura buena y se marca **desactualizada** después de `ServiceStatus:StaleAfterMinutes` (30).

Configuración: `ServiceStatus:Enabled` (true en `appsettings.json`, false en pruebas), `RefreshMinutes`, `StaleAfterMinutes`.
La API necesita salida HTTPS a esos dos hosts.
