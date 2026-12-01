# Sincronización en línea de suscripciones (SYNC-ONLINE-01)

Antes, «Mis suscripciones» solo cambiaba cuando un administrador pulsaba **Sincronizar** en la consola. Ahora el portal
sigue a Partner Center casi en línea, **solo leyendo** (no hay escrituras nuevas a Partner Center), y lo que el cliente
confirma puede aplicarse sin la revisión del partner cuando se activa la ejecución directa.

## Cómo se mantiene al día

| Pieza | Qué hace | Dónde |
|---|---|---|
| **Lectura inmediata tras escribir** | Después de cada escritura exitosa (compra, `QuantityChange`, cancelación; manual, automática o de autoservicio) lee esa suscripción por ID (`GET /customers/{id}/subscriptions/{sid}`) y la copia con el mismo mapeo de la sincronización (`PartnerCenterSyncService.ApplyResource`), en el mismo `SaveChanges` que la operación. Si la lectura falla o aún no refleja el cambio, la escritura no se toca: se programa el reconciliador. | `ProvisioningService.ConfirmFromSourceAsync` |
| **Reconciliador de pendientes** | Para un 202 (asíncrono), una lectura que aún muestra el valor anterior o una compra que Microsoft no devuelve, relee la suscripción con *backoff* (30 s, 1, 2, 5, 10, 15 min… hasta 1 h). Cuando Partner Center la muestra: actualiza la BD, un 202 pasa de `Accepted` a `Succeeded` y añade la fila «Aplicado» del registro (si no la añadió antes otro proceso); al agotar la ventana, «No confirmado». Cada operación se reclama con un `UPDATE` condicional (`SourceCheckDueAtMs`), así dos réplicas nunca la leen a la vez. Pasada 1 h la deja a la sincronización periódica; las compras siguen además con la comprobación lenta de SUBS-NEW-01 (`PendingSubscriptionCheckInterval`, 10 min). | `PendingChangesReconciler`, `PendingChangesWorker` |
| **Sincronización periódica** | Cada 15 min sincroniza las suscripciones de los clientes con actividad en el portal (al menos un miembro) o de la lista `SubscriptionSyncTenantIds` si está definida; clientes y catálogo, cada 24 h. Respeta `SubscriptionSyncParallelism`, los reintentos y el *throttling* de `RetryHandler`. Cada ejecución queda en `sync_runs` con `Trigger = Scheduled` (la consola la muestra como «Automática» y la próxima programada). | `OnlineSyncScheduler`, `SyncRunner` |
| **Botón «Actualizar»** | `POST /api/v1/organizations/{id}/subscriptions/refresh` sincroniza solo esa organización (filtros de EF + RLS: un cliente solo ve la suya). Una vez cada 2 min por organización, en todas las réplicas (clave única por ventana); si no, **429** con `Retry-After` y `code = subscription-refresh-too-soon`. Sin Partner Center o sin tenant vinculado: **503** `subscription-refresh-unavailable`. | `OnlineSyncEndpoints` |
| **Portal** | `GET …/subscriptions/sync-status` da «Actualizado hace X», si hay cambios pendientes, cuándo se puede volver a actualizar, los minutos de propagación y si la ejecución directa aplica. Mientras haya algo pendiente (cambio por aprobar o aplicándose, compra sin listar, actualización en curso) la página relee cada 10 s, como máximo 5 min, y se detiene sola. | `app/portal/subscriptions/page.tsx` |

**Varias instancias**: un índice único parcial en `sync_runs (Kind, Scope)` para `Status IN ('Pending','Running')`
impide dos ejecuciones activas del mismo tipo y alcance (manual, programada o de cliente) y `ScheduleKey` único deja una
sola ejecución por franja. Las ejecuciones huérfanas las cierra `StartupRecovery` como antes.

**Auditoría**: una sincronización que solo renueva `LastSyncedAt` ya no crea una fila en `audit_entries` ni cambia el
`ConcurrencyStamp` (con la sincronización cada 15 min habría sido una fila por suscripción y franja).

## Lo que Partner Center no lista (QTY-GUARD-01)

- La **lista** de suscripciones de Microsoft se retrasa (una NCE recién comprada puede tardar horas). Una suscripción que la lista no devuelve **no se marca** por eso: se lee por ID (`GET /customers/{tenant}/subscriptions/{id}`, solo lectura, hasta 50 por cliente y ejecución).
  - La responde → se copia tal cual (estado y cantidad de Microsoft mandan): sigue activa, o vuelve a activa si localmente estaba marcada como no encontrada o con otro estado.
  - 404 → `MissingFromSourceSince` («No encontrada en Microsoft») y una entrada `StatusChange` con código `subscription-missing-in-partner-center` en el registro.
  - Otro error → no se cambia nada; la siguiente ejecución lo intenta de nuevo.
- Una sincronización por cliente («Actualizar», reconciliador) solo considera las suscripciones de ese cliente.
- Rechazar o retirar una solicitud nunca toca la suscripción ni envía nada a Partner Center; el registro lo anota como «Rechazado — sin cambios en la suscripción» o «Retirado — sin cambios en la suscripción».
- Guardas de escritura (`ProvisioningWriteGuard`): solo pedidos aprobados explícitamente; la operación coincide con su línea; el destino es la suscripción de la línea, de la misma organización, y Partner Center la devuelve con el mismo ID y producto; un cambio de cantidad solo envía `quantity >= 1` y nunca un `status`; solo una línea de cancelación aprobada **por el partner**, o por la confirmación del cliente dentro del umbral (`PartnerCenter:Writes:SelfServiceDirectCancellationMaxQuantity`, 100 licencias por suscripción; 0 = la ejecución directa nunca cancela, PROV-AUTO-03), envía `status = deleted`.

## Ejecución directa del autoservicio

`PartnerCenter:Writes:SelfServiceDirectExecution` (variable `PARTNER_CENTER_SELF_SERVICE_DIRECT`, Bicep
`partnerCenterSelfServiceDirect`): **`false` por defecto y en prod; `true` por defecto en `deploy-dev.yml`**.

Con el flag activo, lo que confirma un **administrador del cliente** (compra desde el carrito, aumento, reducción,
cancelación desde «Mis suscripciones») se aprueba con esa confirmación (`orders.SelfServiceApproved`, sin
`PartnerReviewedBy`) y se encola para Partner Center. La solicitud de un usuario del cliente sigue esperando a su
administrador y se ejecuta cuando este la aprueba. Se mantienen todas las guardas:

- escritura `Live`, Partner Center habilitado, tenant vinculado y en la allowlist efectiva (`TenantAllowlist`, o portal de
  autoservicio activo con `AllowActiveSelfServicePortals`, PROV-AUTO-03), atestación (`ProvisioningGate.CheckLiveAsync`);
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
object id), rol (cliente/operador/admin/sistema), origen, acción, suscripción/producto, cantidad y estado antes/después,
resultado (con código y detalle legible), MS-RequestId, pedido, correlation id, IP y user agent.

### Un cambio, paso a paso (CHANGELOG-APPLIED-01)

Cada escritura del portal deja varias filas **del mismo pedido** (mismo `orderNumber`/`orderId`), cada una con su paso en
`result`:

| Paso (`result`) | Etiqueta es / en | Quién / origen | Cantidad antes → después | Notas |
|---|---|---|---|---|
| `Requested` | Solicitado / Requested | El usuario que lo pidió (rol según su token), con IP y user agent | actual → **solicitada** | Detalle «Solicitado: 1 → 2 licencias». |
| `Sent` | Enviado a Microsoft / Sent to Microsoft | La misma persona y **el mismo rol** que «Solicitado»; origen del disparador (portal, consola, automático) | actual → **solicitada** (nunca el valor leído antes de que Microsoft lo aplique) | MS-RequestId del PATCH (o del checkout); código `partner-center-accepted` (202) o `partner-center-not-reflected` (200 aún no visible). |
| `Applied` | Aplicado / Applied | Sistema; origen = proceso que leyó Microsoft: `ProvisioningReadBack` (lectura tras el envío), `PendingReconciler`, `PartnerCenterSync` (periódica o consola), `CustomerRefresh` («Actualizar») o `AdminConsole` (reconciliación manual) | cantidad previa real → **confirmada por Microsoft** | Una sola por operación. Mismos pedido, correlation id y MS-RequestId que «Enviado». Detalle «Aplicado en Microsoft: 1 → 2 licencias». |
| `NotConfirmed` | No confirmado / Not confirmed | Sistema, `PendingReconciler` | antes → lo que muestra Microsoft | Una sola por operación, al agotar `PendingMaxAge` (1 h). Si luego una sincronización lo ve, añade «Aplicado». |
| `Failed` | Error | Igual que «Enviado» | antes → lo que sigue habiendo | Escritura fallida o de resultado incierto (`NeedsReconciliation`). |
| `Rejected` / `Withdrawn` | Rechazado / Retirado | Quien rechazó o retiró | sin cambios | QTY-REJECT-01. |
| `Detected` | Detectado en Microsoft | Sistema, origen de la sincronización | lo local → lo de Microsoft | Cambio hecho **fuera** de la plataforma (ver abajo). |

`Pending` y `Succeeded` solo aparecen en filas anteriores a CHANGELOG-APPLIED-01 («Pendiente/Completado (registro
anterior)»); ya no se escriben. Los valores se guardan como texto: no hizo falta migrar el enum.

**Una sola fila «Aplicado» por operación**, aunque la confirmen a la vez el reconciliador, la periódica, «Actualizar» o dos
réplicas: confirmar marca la operación (`SourceConfirmedAt`) en el mismo `SaveChanges` que la fila, así que el segundo
confirmador falla por el `ConcurrencyStamp` de la operación; además la fila lleva `IdempotencyKey = op:{id}:applied`
(`op:{id}:not-confirmed` para «No confirmado») con índice único (migración `ChangeLogApplied01`). La periódica y
«Actualizar» confirman las escrituras pendientes cuya suscripción **leyeron de Microsoft** en esa ejecución, y también las
que el reconciliador dejó como «No confirmado» durante `LateConfirmationWindow` (7 días); el reconciliador, si encuentra la
operación ya confirmada, no vuelve a leer.

**Detectado en Microsoft** (la sincronización solo lee: `GET` de la lista y por ID; nunca envía un `PATCH`):

- Microsoft devuelve la suscripción con `status = deleted` y localmente no lo estaba → `StatusChange`, `Detected`, código
  `detected-deleted-in-partner-center`, detalle «Detectado en Microsoft: eliminada (Partner Center la reporta con estado
  deleted; la plataforma no envió esta cancelación)». **Nunca** `action = Cancellation`: esa acción queda para las
  cancelaciones que la plataforma solicitó y envió.
- Microsoft no la lista y responde 404 por ID → `StatusChange`, `statusAfter = missing`, código
  `subscription-missing-in-partner-center`, detalle «No encontrada en Microsoft: …».
- Otra cantidad u otro estado → `Increase`/`Decrease`/`StatusChange` con código `detected-in-partner-center`.

Las filas anteriores a este cambio que dicen `PartnerCenterSync` + `Cancellation` + `Succeeded` (p. ej. la de las 08:26 del
11/11/2026 en dev) son exactamente el primer caso: Microsoft ya la reportaba eliminada.

- Solo inserción: la API no tiene endpoints para editarlo ni borrarlo y en PostgreSQL un *trigger* rechaza `UPDATE`,
  `DELETE` y `TRUNCATE`. RLS: el cliente solo lee su organización.
- Consola: **Registro de cambios** (`/portal/admin/changes`, `PlatformAdmin` y `PartnerOperator`) con filtros por cliente,
  fechas, acción, usuario, origen, resultado y **pedido** (`order` = número o ID), paginación, «Agrupar por pedido» (los
  pasos de cada pedido juntos, del más antiguo al más reciente: «Solicitado → Enviado a Microsoft → Aplicado»; pulsar el
  número de pedido muestra todos sus pasos) y **Exportar CSV** (`GET /api/v1/subscription-changes/export`, hasta 10 000
  filas, neutralización de fórmulas). En el CSV, `result` lleva la etiqueta en el idioma del portal (`lang=es|en`) y
  `resultValue` el valor estable (`Applied`, `Sent`…). El cliente ve su historial en «Mis suscripciones» (sin IPs ni
  identidades del partner).

## Configuración (`PartnerCenter:OnlineSync`)

| Clave | Por defecto | Notas |
|---|---|---|
| `SubscriptionIntervalMinutes` | `15` | 0 = apagado. Bicep `partnerCenterSubscriptionSyncMinutes`, variable `PARTNER_CENTER_SUBSCRIPTION_SYNC_MINUTES`. |
| `CustomersIntervalHours` / `ProductsIntervalHours` | `24` | 0 = apagado. |
| `CatalogIntervalHours` | `24` | CATALOG-SYNC-01: ítems del catálogo del marketplace desde Partner Center. 0 = apagado. Los borradores nuevos se limitan a `PartnerCenter:CatalogDraftTermCycles` (CATALOG-SYNC-02, por defecto `P1Y/monthly,P1M/monthly`; ver [`MARKETPLACE.md`](MARKETPLACE.md#términos-y-ciclos-de-los-borradores-catalog-sync-02)). |
| `ActiveTenantsOnly` | `true` | La periódica solo lee clientes con miembros. |
| `SchedulerTick` | `00:01:00` | Cada cuánto comprueba si toca una ejecución. |
| `PendingReconcilerEnabled` | `true` | |
| `PendingPollInterval` | `00:00:30` | Sustituye al antiguo `PendingSubscriptionWorker`; `PendingSubscriptionCheckInterval` (10 min) queda para la cola larga de compras. |
| `PendingBackoff` | `00:00:30,00:01:00,00:02:00,00:05:00,00:10:00,00:15:00` | Lista separada por comas; el último valor se repite. |
| `PendingMaxAge` | `01:00:00` | Al agotarlo, una fila «No confirmado» por operación. |
| `LateConfirmationWindow` | `7.00:00:00` | Tras «No confirmado», la periódica o «Actualizar» aún registran «Aplicado» si ven el resultado. |
| `CustomerRefreshCooldown` | `00:02:00` | «Actualizar» por organización. |
| `ExpectedPropagationMinutes` | `5` | Texto al cliente. |
| `PortalPollSeconds` / `PortalPollMaxMinutes` | `10` / `5` | Polling del portal. |

La periódica y el reconciliador corren dentro de la API: con `apiMinReplicas = 0` se detienen mientras la API esté en cero.

## Mejora futura: webhooks de Partner Center

Partner Center puede notificar eventos (`subscription-updated`, `subscription-renewed`…) a un endpoint registrado
(`POST /webhooks/registration`). Registrarlo **toca Partner Center real**, así que no se hizo: queda como mejora. Con un
webhook, el evento dispararía la misma lectura por ID (`RefreshSubscriptionAsync`) y la sincronización periódica podría
espaciarse. Requiere validar la firma del evento, idempotencia por `eventId` y un endpoint público.
