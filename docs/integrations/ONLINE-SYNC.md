# Sincronización en línea de suscripciones (SYNC-ONLINE-01)

Antes, «Mis suscripciones» solo cambiaba cuando un administrador pulsaba **Sincronizar** en la consola. Ahora el portal
sigue a Partner Center casi en línea, **solo leyendo** (no hay escrituras nuevas a Partner Center), y lo que el cliente
confirma puede aplicarse sin la revisión del partner cuando se activa la ejecución directa.

## Cómo se mantiene al día

| Pieza | Qué hace | Dónde |
|---|---|---|
| **Lectura inmediata tras escribir** | Después de cada escritura exitosa (compra, `QuantityChange`, cancelación; manual, automática o de autoservicio) lee esa suscripción por ID (`GET /customers/{id}/subscriptions/{sid}`) y la copia con el mismo mapeo de la sincronización (`PartnerCenterSyncService.ApplyResource`), en el mismo `SaveChanges` que la operación. Si la lectura falla o aún no refleja el cambio, la escritura no se toca: se programa el reconciliador. | `ProvisioningService.ConfirmFromSourceAsync` |
| **Reconciliador de pendientes** | Para un 202 (asíncrono), una lectura que aún muestra el valor anterior o una compra que Microsoft no devuelve, relee la suscripción con *backoff* (30 s, 1, 2, 5, 10, 15 min… hasta 1 h). Cuando Partner Center la muestra: actualiza la BD, un 202 pasa de `Accepted` a `Succeeded` y se registra en el log. Cada operación se reclama con un `UPDATE` condicional (`SourceCheckDueAtMs`), así dos réplicas nunca la leen a la vez. Pasada 1 h la deja a la sincronización periódica; las compras siguen además con la comprobación lenta de SUBS-NEW-01 (`PendingSubscriptionCheckInterval`, 10 min). | `PendingChangesReconciler`, `PendingChangesWorker` |
| **Sincronización periódica** | Cada 15 min sincroniza las suscripciones de los clientes con actividad en el portal (al menos un miembro) o de la lista `SubscriptionSyncTenantIds` si está definida; clientes y catálogo, cada 24 h. Respeta `SubscriptionSyncParallelism`, los reintentos y el *throttling* de `RetryHandler`. Cada ejecución queda en `sync_runs` con `Trigger = Scheduled` (la consola la muestra como «Automática» y la próxima programada). | `OnlineSyncScheduler`, `SyncRunner` |
| **Botón «Actualizar»** | `POST /api/v1/organizations/{id}/subscriptions/refresh` sincroniza solo esa organización (filtros de EF + RLS: un cliente solo ve la suya). Una vez cada 2 min por organización, en todas las réplicas (clave única por ventana); si no, **429** con `Retry-After` y `code = subscription-refresh-too-soon`. Sin Partner Center o sin tenant vinculado: **503** `subscription-refresh-unavailable`. | `OnlineSyncEndpoints` |
| **Portal** | `GET …/subscriptions/sync-status` da «Actualizado hace X», si hay cambios pendientes, cuándo se puede volver a actualizar, los minutos de propagación y si la ejecución directa aplica. Mientras haya algo pendiente (cambio por aprobar o aplicándose, compra sin listar, actualización en curso) la página relee cada 10 s, como máximo 5 min, y se detiene sola. | `app/portal/subscriptions/page.tsx` |

**Varias instancias**: un índice único parcial en `sync_runs (Kind, Scope)` para `Status IN ('Pending','Running')`
impide dos ejecuciones activas del mismo tipo y alcance (manual, programada o de cliente) y `ScheduleKey` único deja una
sola ejecución por franja. Las ejecuciones huérfanas las cierra `StartupRecovery` como antes.

**Auditoría**: una sincronización que solo renueva `LastSyncedAt` ya no crea una fila en `audit_entries` ni cambia el
`ConcurrencyStamp` (con la sincronización cada 15 min habría sido una fila por suscripción y franja).

## Ejecución directa del autoservicio

`PartnerCenter:Writes:SelfServiceDirectExecution` (variable `PARTNER_CENTER_SELF_SERVICE_DIRECT`, Bicep
`partnerCenterSelfServiceDirect`): **`false` por defecto y en prod; `true` por defecto en `deploy-dev.yml`**.

Con el flag activo, lo que confirma un **administrador del cliente** (compra desde el carrito, aumento, reducción,
cancelación desde «Mis suscripciones») se aprueba con esa confirmación (`orders.SelfServiceApproved`, sin
`PartnerReviewedBy`) y se encola para Partner Center. La solicitud de un usuario del cliente sigue esperando a su
administrador y se ejecuta cuando este la aprueba. Se mantienen todas las guardas:

- escritura `Live`, Partner Center habilitado, tenant vinculado y en `TenantAllowlist`, atestación (`ProvisioningGate.CheckLive`);
- plazo de 6 días (`CancellationWindowHours`) para cancelar o reducir, mínimo 1 licencia, un cambio pendiente bloquea otro,
  aceptación de condiciones (validadas al construir y enviar el pedido, y de nuevo sobre el recurso vivo al aprovisionar);
- PROV-AUTO-02: clave de idempotencia por línea, una operación activa por línea, carrito reutilizado, antigüedad del pedido
  (`AutoProvisionMaxOrderAgeHours`).

Si una guarda de escritura bloquea, el pedido queda en revisión del partner con `SelfServiceHoldCode` (p. ej.
`provisioning-tenant-not-allowed`) y el cliente ve un aviso claro en español. Con el flag apagado el flujo es el de
siempre (aprobación del partner).

El portal confirma con un diálogo («¿Aplicar este cambio en Microsoft?», «Sí, aplicar cambio» / «Cancelar») con el
resumen (producto, cantidad actual → nueva, cobro estimado) y el aviso de que se aplica de inmediato, puede no ser
reversible y que reducir o cancelar solo es posible dentro del plazo. Tras enviarlo: «Tu cambio fue enviado a Microsoft.
Puede tardar hasta X minutos en verse reflejado en tus suscripciones.» (`PartnerCenter:OnlineSync:ExpectedPropagationMinutes`, 5).

## Registro de cambios (append-only)

Tabla `subscription_change_log`: fecha UTC (en el portal, hora local), organización y tenant, usuario (nombre, UPN/correo,
object id), rol (cliente/operador/admin/sistema), origen (Portal autoservicio, Consola admin, Aprovisionamiento automático,
Detectado en sincronización con Partner Center), acción, suscripción/producto, cantidad y estado antes/después,
resultado (pendiente/éxito/fallido con código), MS-RequestId, pedido, correlation id, IP y user agent.

- Se escribe al enviar una solicitud (pendiente), con el resultado de cada escritura en Partner Center, cuando el
  reconciliador confirma un 202, y cuando una sincronización encuentra una cantidad o estado distinto al local (cambio hecho
  fuera del portal; los resultados de las propias escrituras pendientes no cuentan como detectados).
- Solo inserción: la API no tiene endpoints para editarlo ni borrarlo y en PostgreSQL un *trigger* rechaza `UPDATE`,
  `DELETE` y `TRUNCATE`. RLS: el cliente solo lee su organización.
- Consola: **Registro de cambios** (`/portal/admin/changes`, `PlatformAdmin` y `PartnerOperator`) con filtros por cliente,
  fechas, acción, usuario, origen y resultado, paginación y **Exportar CSV** (`GET /api/v1/subscription-changes/export`,
  hasta 10 000 filas, con neutralización de fórmulas). El cliente ve su historial en «Mis suscripciones» (sin IPs ni
  identidades del partner).

## Configuración (`PartnerCenter:OnlineSync`)

| Clave | Por defecto | Notas |
|---|---|---|
| `SubscriptionIntervalMinutes` | `15` | 0 = apagado. Bicep `partnerCenterSubscriptionSyncMinutes`, variable `PARTNER_CENTER_SUBSCRIPTION_SYNC_MINUTES`. |
| `CustomersIntervalHours` / `ProductsIntervalHours` | `24` | 0 = apagado. |
| `ActiveTenantsOnly` | `true` | La periódica solo lee clientes con miembros. |
| `SchedulerTick` | `00:01:00` | Cada cuánto comprueba si toca una ejecución. |
| `PendingReconcilerEnabled` | `true` | |
| `PendingPollInterval` | `00:00:30` | Sustituye al antiguo `PendingSubscriptionWorker`; `PendingSubscriptionCheckInterval` (10 min) queda para la cola larga de compras. |
| `PendingBackoff` | `00:00:30,00:01:00,00:02:00,00:05:00,00:10:00,00:15:00` | Lista separada por comas; el último valor se repite. |
| `PendingMaxAge` | `01:00:00` | |
| `CustomerRefreshCooldown` | `00:02:00` | «Actualizar» por organización. |
| `ExpectedPropagationMinutes` | `5` | Texto al cliente. |
| `PortalPollSeconds` / `PortalPollMaxMinutes` | `10` / `5` | Polling del portal. |

La periódica y el reconciliador corren dentro de la API: con `apiMinReplicas = 0` se detienen mientras la API esté en cero.

## Mejora futura: webhooks de Partner Center

Partner Center puede notificar eventos (`subscription-updated`, `subscription-renewed`…) a un endpoint registrado
(`POST /webhooks/registration`). Registrarlo **toca Partner Center real**, así que no se hizo: queda como mejora. Con un
webhook, el evento dispararía la misma lectura por ID (`RefreshSubscriptionAsync`) y la sincronización periódica podría
espaciarse. Requiere validar la firma del evento, idempotencia por `eventId` y un endpoint público.
