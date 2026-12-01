# Ciclo de vida NCE (Sprint 4)

Estado: implementado y probado **solo contra el simulador**. En dev `PartnerCenter:Writes:Mode = Disabled`. **Ninguna escritura real en Partner Center sin autorización explícita del propietario.**

## Operaciones

| Línea del pedido | Llamadas a Partner Center (verificadas en Microsoft Learn, 2026-10-20) |
|------------------|------------------------------------------------------------------------|
| Nueva suscripción | `POST /v1/customers/{c}/carts` (con `partnerOnRecordAttestationAccepted`) → `POST /v1/customers/{c}/carts/{cartId}/checkout` |
| Cambio de cantidad | `GET /v1/customers/{c}/subscriptions/{id}` → `PATCH` con el **recurso completo** y `quantity` actualizado |
| Cancelación | `GET` → `PATCH` con el recurso completo y `status: "deleted"` |

Fuentes: [Create a cart](https://learn.microsoft.com/en-us/partner-center/developer/create-a-cart), [Checkout a cart](https://learn.microsoft.com/en-us/partner-center/developer/checkout-a-cart), [Change the quantity of a subscription](https://learn.microsoft.com/en-us/partner-center/developer/change-the-quantity-of-a-subscription), [Cancel a new commerce subscription](https://learn.microsoft.com/en-us/partner-center/developer/cancel-an-azure-marketplace-subscription), [Subscription lifecycle](https://learn.microsoft.com/en-us/partner-center/customers/subscription-lifecycle).

## Reglas NCE (`NceRules`, funciones puras)

Se evalúan justo antes de escribir, sobre el **recurso vivo** de Partner Center, nunca sobre datos sincronizados:

- **Compra**: el mapeo debe estar completo (producto, SKU y disponibilidad); combinaciones de término y ciclo válidas: P1M→mensual; P1Y→mensual/anual; P3Y→mensual/anual/trienal. La cantidad debe estar en el rango del ítem.
- **Aumento**: suscripción activa y que no sea de prueba.
- **Reducción**: solo hasta la `refundableQuantity` cuyo `allowedUntilDateTime` − margen siga vigente (SUBS-QTY-01: el portal cierra 24 h antes que Microsoft). Así se cubre la regla de los 6 días del portal (7 de Microsoft) desde la compra, la renovación o las altas a mitad de término. Nunca por debajo de 1.
- **Cancelación**: suscripción activa y plazo del portal posterior a ahora (ver «Plazo de 6 días»).
- Partner Center tiene la última palabra (p. ej. el error 800090 al reducir); estas comprobaciones evitan enviar peticiones que se sabe que fallarán.

## Compuertas de seguridad (en capas)

1. **Modo** `PartnerCenter:Writes:Mode`:
   - `Disabled` (por defecto): el endpoint responde 503.
   - `DryRun`: valida y registra el payload exacto, **sin enviarlo**.
   - `Live`: envía.
2. **Allowlist** `Writes:TenantAllowlist`: obligatoria en Live; el arranque falla si falta. Con `Writes:AllowActiveSelfServicePortals` (PROV-AUTO-03) la allowlist **efectiva** suma los clientes con portal de autoservicio activo; ver [más abajo](#portal-de-autoservicio-activo--cliente-autorizado-prov-auto-03).
3. **Atestación** `Writes:PartnerOnRecordAttestationAccepted`: debe activarla el partner de forma deliberada.
4. **`WriteGuardHandler`** en el pipeline HTTP: bloquea cualquier método que no sea GET si el modo no es Live o si el cliente de la URL no está en la allowlist efectiva (la misma de `ProvisioningGate`). Es defensa en profundidad, independiente de los endpoints.
5. **Endpoint** `POST /api/v1/organizations/{org}/orders/{id}/provision`:
   - Solo PlatformAdmin.
   - Pedido `Approved` (o `ProvisioningFailed` para reintentar).
   - `confirmOrderNumber` tiene que coincidir con el número del pedido.
   - `dryRun: true` por defecto.

## Idempotencia y recuperación

- Cada `ProvisioningOperation` se persiste **antes** de enviar nada, con un `RequestId` estable que se usa como `MS-RequestId` en todos los reintentos de esa escritura. Las lecturas usan un ID nuevo por intento.
- **Compras**: el `CartId` se guarda nada más crear el carrito. Un reintento, aunque sea desde una operación nueva tras un fallo, hace checkout del **mismo carrito**, y Microsoft documenta el checkout como idempotente. Así un reintento no puede comprar dos veces (lo cubre una prueba y una mutación de control).
- **Reintentos HTTP**: las escrituras solo se reintentan ante un 429. Un 5xx o un error de red no se reenvían, porque el resultado es desconocido.
- **PATCH interrumpido** (reinicio del proceso o error de red): queda en `NeedsReconciliation` y no se reenvía hasta que alguien lo verifique en Partner Center.
- Un `PATCH` que responde 202 queda en `Accepted` (Partner Center lo completa de forma asíncrona). La siguiente sync de suscripciones refleja el resultado.
- Estados del pedido: `Approved → Provisioning → Provisioned | ProvisioningFailed`. El dry run no cambia el estado.

## Portal

- **Detalle del pedido**: panel *Aprovisionamiento en Microsoft* con "Simular (sin cambios)" y "Aprovisionar en Microsoft". El botón real exige escribir el número del pedido. Incluye el registro de operaciones con su payload.
- **Suscripciones**: botón "Cancelar suscripción", habilitado mientras el plazo de 6 días esté abierto, y selector de licencias con confirmación (SUBS-QTY-01).

## Pruebas (98 API / 17 web)

- `NceRulesTests`: combinaciones de término y ciclo, reducción limitada por `refundableQuantity`, ventana de cancelación y parseo del recurso.
- `PartnerCenterClientTests`: compuerta en Disabled/DryRun/Live con allowlist; escrituras sin reintento ante 5xx y con reintento ante 429 manteniendo el mismo `MS-RequestId`; atestación en el body.
- `ProvisioningTests`:
  - el dry run no envía nada;
  - la compra crea un solo carrito y hace un solo checkout, y no se puede repetir;
  - un reintento tras un checkout fallido reutiliza el carrito;
  - una reducción que excede lo reembolsable se rechaza **antes** de enviar;
  - la cancelación envía un `PATCH` completo con `deleted`;
  - un 202 queda como `Accepted`;
  - roles, confirmación tecleada, allowlist, atestación y modo.
- Mutaciones de control: sin reutilizar el carrito → falla una prueba; sin allowlist en la compuerta → falla una prueba.

## Para una prueba real (requiere tu autorización explícita)

1. Elegir **un pedido pequeño** del cliente de prueba `cdffd03c-…` (por ejemplo, +1 licencia mensual o una suscripción P1M).
2. Configurar las variables del environment `dev`:
   - `PARTNER_CENTER_WRITE_MODE=DryRun` y desplegar; revisar el payload en el portal.
   - Después, `PARTNER_CENTER_WRITE_MODE=Live`, `PARTNER_CENTER_WRITE_TENANT_IDS=<cliente de prueba>` y `PARTNER_CENTER_ATTESTATION_ACCEPTED=true`, y volver a desplegar.
3. Aprovisionar desde el portal escribiendo el número del pedido. Verificar en Partner Center y cancelar dentro de la ventana si se quiere revertir.

## Aprovisionamiento automático al aprobar (PROV-AUTO-01)

Con `PARTNER_CENTER_AUTO_PROVISION=true`, cuando el partner aprueba un pedido («Revisado por tu proveedor») la API guarda en la **misma transacción** la aprobación y las operaciones de aprovisionamiento (`provisioning_operations` hace de outbox) y encola el pedido en el `ProvisioningWorker`. Solo ocurre si **todas** las salvaguardas permiten una escritura real para ese cliente; las mismas que el aprovisionamiento manual (`ProvisioningGate.CheckLiveAsync`):

1. `PartnerCenter:Writes:Mode` = `Live` (el código acepta `Disabled`, `DryRun` y `Live`; solo `Live` envía, y exige una allowlist no vacía, así que es el modo que **limita la escritura a los tenants listados**);
2. `PartnerCenter:Enabled` = `true`;
3. la organización está vinculada a un tenant de Partner Center y ese tenant está en la allowlist efectiva: `PartnerCenter:Writes:TenantAllowlist` o, con `AllowActiveSelfServicePortals`, un portal de autoservicio activo (PROV-AUTO-03);
4. `PartnerCenter:Writes:PartnerOnRecordAttestationAccepted` = `true`.

Luego, al ejecutar cada línea, se validan las reglas NCE (`NceRules`) contra el recurso vivo, igual que en el manual. La idempotencia no cambia: `MS-RequestId` estable por operación, `CartId` persistido antes del checkout (un reintento hace checkout del **mismo** carrito), nada se repite si ya está `Succeeded`/`Accepted`/`NeedsReconciliation`, y un aprovisionamiento manual posterior responde 409. Los 429 y 5xx de lectura se reintentan con backoff (`RetryHandler`); un fallo deja la línea `Failed` y el pedido `ProvisioningFailed`, y el partner pulsa «Reintentar aprovisionamiento».

Si algo falta, el pedido queda **«Aprobado, pendiente de aprovisionamiento»**: el partner ve la causa en la línea de tiempo (`GET …/orders/{id}/provisioning/readiness` devuelve `blockedCode`) y el cliente ve «Tu proveedor completará el aprovisionamiento en Microsoft.». El aprovisionamiento manual (escribir el número del pedido) sigue disponible para el administrador de la plataforma.

> Decisión: con la automatización activa, **aprobar** el pedido (rol de operador del partner o administrador) dispara la compra real; el manual sigue reservado al `PlatformAdmin`.

Línea de tiempo del pedido: Revisado por tu proveedor → Aprovisionando en Microsoft (se actualiza sola cada 5 s) → Listo, o Error con «Reintentar aprovisionamiento».

### Errores claros

Cada rechazo del aprovisionamiento lleva un `code` en el ProblemDetails y el portal lo muestra en español con la referencia de correlación (`(ref. …)`; todo ProblemDetails trae ahora `correlationId`, también los 500):

| `code` | Mensaje |
|--------|---------|
| `provisioning-write-disabled` (503) | El modo de escritura de Partner Center está deshabilitado (`PARTNER_CENTER_WRITE_MODE=Disabled`). |
| `provisioning-write-dry-run` | Partner Center está en modo simulación (`DryRun`). |
| `provisioning-partner-center-disabled` | La integración no está habilitada (`PARTNER_CENTER_ENABLED`). |
| `provisioning-tenant-not-linked` | La organización no está vinculada a un cliente de Partner Center. |
| `provisioning-tenant-not-allowed` | El tenant no está en `PARTNER_CENTER_WRITE_TENANT_IDS` ni (con `PARTNER_CENTER_ALLOW_ACTIVE_PORTALS`) tiene el portal de autoservicio activo. |
| `provisioning-attestation-missing` | Falta `PARTNER_CENTER_ATTESTATION_ACCEPTED=true`. |
| `provisioning-already-running`, `provisioning-nothing-to-do`, `provisioning-invalid-order-status` | Estado del pedido. |

Un error de Partner Center durante la ejecución queda en el detalle de la operación (código HTTP, código de error y request ID) y la línea de tiempo muestra «Error» con reintento. Una excepción inesperada (por ejemplo, no se obtiene el token) ya no deja la operación «En curso» para siempre: la compra queda `Failed` (reintentable, mismo carrito) y un cambio `NeedsReconciliation`.

### Guardas contra re-aprovisionamiento (PROV-AUTO-02)

Solo dos caminos encolan una compra: la **aprobación del partner** (con `AutoProvision` y todas las salvaguardas) y el **aprovisionamiento manual** del `PlatformAdmin`. La recuperación al arrancar y su barrido periódico (`StartupRecovery`) solo cierran trabajo huérfano (`Failed` o `NeedsReconciliation`) y nunca reencolan; no hay barridos de pedidos aprobados.

| Regla | Cómo se cumple |
|-------|----------------|
| Solo pedidos nuevos | La API guarda cuándo vio el flag activo por primera vez (`feature_activations`, clave `partner-center-auto-provision`; o `PartnerCenter:Writes:AutoProvisionEnabledAt`). Un pedido enviado antes no se aprovisiona al aprobarlo: `provisioning-auto-order-predates-activation`. Al desactivar el flag se olvida la fecha y al reactivarlo empieza un corte nuevo. |
| Ventana de antigüedad | `PartnerCenter:Writes:AutoProvisionMaxOrderAgeHours` (24 por defecto): un pedido enviado hace más tiempo queda aprobado con `provisioning-auto-order-too-old`. Se mide desde el envío del pedido (`SubmittedAt`; la creación del borrador si no hay envío). |
| Fallidos | Nunca se reintentan solos; solo el reintento manual del `PlatformAdmin`. |
| Idempotencia | `IdempotencyKey` por línea como `MS-RequestId` al crear el carrito; índice único parcial (una operación *Live* activa o completada por línea); reclamo con concurrencia optimista; 409 ante doble aprobación o doble clic. |
| ¿Partner Center ya la tiene? | Antes de recomprar: carrito guardado → `GET …/carts/{id}` (`Ordered`: el checkout idempotente devuelve la orden original; vencido sin enviar: carrito nuevo). Sin carrito y con intento previo → `GET …/customers/{id}/orders` buscando la misma oferta y cantidad desde el primer intento (−15 min, por el retraso del listado). Si aparece, la línea queda `NeedsReconciliation` con el ID de la orden y no se envía nada; el `PlatformAdmin` concilia (`Succeeded` si la orden existe, `Failed` reintentable si no). |

Decisión: la ventana y el corte solo afectan al **automático**; el manual del `PlatformAdmin` es explícito (número de pedido escrito) y no se limita por antigüedad.

### Portal de autoservicio activo = cliente autorizado (PROV-AUTO-03)

`PartnerCenter:Writes:AllowActiveSelfServicePortals` (variable `PARTNER_CENTER_ALLOW_ACTIVE_PORTALS`, Bicep
`partnerCenterAllowActivePortals`, env `PartnerCenter__Writes__AllowActiveSelfServicePortals`): **`false` por defecto y en
`deploy-prod.yml`; `true` por defecto en `deploy-dev.yml`**. Antes, un cliente nuevo que activaba su portal caía en
`provisioning-tenant-not-allowed` y su compra esperaba la revisión del partner aunque `SelfServiceDirectExecution` y
`AutoProvision` estuvieran activos.

**Allowlist efectiva** = `TenantAllowlist` ∪ `PartnerCenterTenantId` de las organizaciones `Active` cuyo portal de
autoservicio está `Active` (`SelfServicePortalEndpoints.StateOf`: organización no suspendida y al menos un acceso registrado
alguna vez; el mismo criterio de «Portales de autoservicio» y de `LicenseInsightService.EligibleAsync`).

- **Un solo punto de decisión**: `IPartnerCenterWriteAllowlist` (`PartnerCenterWriteAllowlist`, singleton). Primero mira la
  variable (sin BD); solo con la bandera y si el tenant no está en ella consulta la BD con un `AppDbContext` propio como
  `SystemActor` (contexto de plataforma, exento de RLS como los workers), leyendo solo tenant, estado y conteo de
  membresías. **Sin caché**: suspender el portal retira la autorización en la siguiente comprobación.
- **La usan todos**: `ProvisioningGate.CheckLiveAsync` (aprobación del partner con `AutoProvision`, aprovisionamiento manual y
  reintento del cliente, `SelfServiceExecution.DecideAsync` del carrito, la aprobación del administrador del cliente y
  «Mis suscripciones», `sync-status.selfServiceDirect`, el `readiness` de la línea de tiempo), el `WriteGuardHandler` (última
  defensa del pipeline HTTP) y `PlanTagService` antes de `ProvisioningWriteGuard.CheckCustomerTags` (PLAN-TAGS-01).
- **Suspender el portal** («Portales de autoservicio» → Suspender, que pone la organización en `Suspended`) deja al
  cliente fuera, salvo que su tenant esté en `TenantAllowlist`. Reactivarlo lo autoriza de nuevo.
- **No cambia nada más**: modo `Live`, Partner Center habilitado, tenant vinculado, atestación, ventana de 6 días, antigüedad y
  corte de PROV-AUTO-02 e idempotencia por línea. Las cancelaciones siguen la regla de umbral de abajo.
- **Validación de arranque sin cambios**: en `Live`, `TenantAllowlist` sigue siendo obligatoria (no vacía) aunque la bandera
  esté activa. Decisión: la variable sigue siendo la señal explícita y deliberada del partner de que va en serio con Live;
  la bandera solo la amplía. En dev ya tiene el tenant de prueba.
- **Consola**: `GET /api/v1/partner-center/write-mode` (PC-MODE-BADGE-01) devuelve `allowlistedTenants` = tamaño de la
  allowlist efectiva (sin repetidos), más `configuredTenants`, `activePortalTenants` y `allowActiveSelfServicePortals`;
  **nunca IDs**. El badge «PC Live · N clientes» cuenta la efectiva y el tooltip dice cuántos entran por portal activo.

### Cancelación de autoservicio por umbral de licencias (PROV-AUTO-03)

`PartnerCenter:Writes:SelfServiceDirectCancellationMaxQuantity` (entero, **100** por defecto; env
`PartnerCenter__Writes__SelfServiceDirectCancellationMaxQuantity`, Bicep `partnerCenterSelfServiceCancelMaxQuantity`, variable
`PARTNER_CENTER_SELF_SERVICE_CANCEL_MAX_QTY`, `'100'` en `deploy-dev.yml` y `deploy-prod.yml`). Solo actúa con
`SelfServiceDirectExecution` activo (en prod está apagado, así que allí todo sigue pasando por el partner).

| Suscripción a cancelar | Resultado |
|------------------------|-----------|
| **≤ 100 licencias** | La confirmación del administrador del cliente la aprueba (`SelfServiceApproved`) y se envía a Microsoft de inmediato (`Trigger = SelfService`). |
| **> 100 licencias** | Queda en revisión del partner con `SelfServiceHoldCode = provisioning-cancellation-needs-partner-approval`; su aprobación la aprovisiona (`AutoProvision`). |

- **Por suscripción, nunca sumado**: un pedido con dos cancelaciones de 60 licencias va directo; si una línea pasa el umbral,
  todo el pedido espera al partner. Cuenta el mayor entre la cantidad guardada en la línea (`PreviousQuantity`) y la actual de
  la suscripción; si no se encuentra la suscripción, espera al partner (falla cerrado).
- **Se mantienen** modo `Live`, tenant autorizado (allowlist efectiva), atestación, ventana de 6 días, un cambio pendiente
  a la vez, idempotencia y que la solicitud de un **usuario del cliente** espere a su administrador (se ejecuta cuando él la
  aprueba, con la misma regla).
- **Doble control**: `SelfServiceExecution.CancellationsWithinThresholdAsync` decide al confirmar, y el worker lo vuelve a
  comprobar antes de enviar (`ProvisioningWriteGuard.CheckOrder`): una cancelación aprobada solo por el cliente que ya no
  cumple el umbral no envía nada.
- **Decisión: reemplaza la bandera booleana `SelfServiceDirectCancellation`** (QTY-REJECT-01, `false` por defecto y nunca
  mapeada en Bicep). Un interruptor maestro adicional sería redundante: **`0` apaga las cancelaciones directas** (todas
  esperan al partner, el comportamiento anterior) y `SelfServiceDirectExecution` sigue siendo el interruptor general. Quien
  tuviera `PartnerCenter__Writes__SelfServiceDirectCancellation` definido verá que ya no se lee; con `true` el equivalente
  es un umbral alto.
- **Portal del cliente**: `GET …/subscriptions/sync-status` devuelve `selfServiceCancelMaxQuantity` (0 si no hay ejecución
  directa). Antes de confirmar, el diálogo dice «Se aplica en Microsoft de inmediato al confirmar (suscripciones de hasta 100
  licencias)…» o «Requiere aprobación de tu proveedor: con más de 100 licencias, la solicitud va a tu proveedor…»; después,
  «Solicitud de cancelación … enviada. Requiere aprobación de tu proveedor: se aplicará en Microsoft cuando la apruebe.».

### Disponibilidad vigente y error 400019 (PROV-AVAIL-01)

El `catalogItemId` de una compra NCE es `producto:SKU:disponibilidad`. Microsoft retira disponibilidades y publica otras para el mismo producto, SKU, término y ciclo; un carrito que referencia una retirada falla con **400019** («Availability … referenced by line item 0 was not found.», en `lineItems[].error`), y el checkout responde 400.

| Paso | Comportamiento |
|------|----------------|
| Antes del carrito (*Live*) | `GET /v1/products/{p}/skus/{s}/availabilities?country={país del cliente}` (solo lectura). Se elige la disponibilidad comprable con `terms[].duration` = término del ítem y `terms[].billingCycle` = ciclo del ítem: la guardada si sigue; si no, la comercial (o sin segmento) de menor ID. Si cambió, se actualiza el ítem (auditado). |
| Ninguna coincide | `Failed`, `failureCode = availability-not-found`, sin carrito. Hay que revisar el mapeo del ítem. |
| La consulta falla | `Failed`, `failureCode = availability-lookup-failed`, sin enviar nada. Reintentable. |
| 400019 al crear o al pagar el carrito | Se lee el carrito (sus errores de línea), se vuelve a consultar la disponibilidad descartando la rechazada y se reintenta **una vez** con un carrito nuevo. Un segundo 400019 → `Failed`, `availability-retired`, sin tercer intento. Solo se reemplaza un carrito no enviado (`Active`). |
| Reintento de un pedido fallido | El carrito heredado se lee: si su línea tiene error o referencia otra disponibilidad, se reemplaza; si está `Ordered`, el checkout idempotente devuelve la orden original. |
| Detalle | `failureCode` y `partnerCenterError` (estado, código, descripción, request ID, `lineItems[].error`) en `GET …/provisioning`; el portal muestra el motivo en español o inglés y el detalle técnico. |

La sincronización del catálogo (`POST /api/v1/partner-center/sync/catalog` y la programada, CATALOG-SYNC-01) también renueva la disponibilidad de los ítems existentes. El país de la consulta es el de la organización (`CountryCode`), o el primero de `PartnerCenter:CatalogCountries` si no es un código ISO válido; la sync usa el del catálogo. No se envía `targetSegment`: el catálogo no guarda segmento, así que se prefiere la disponibilidad comercial o sin segmento.

### Variables para los tenants de prueba (environment `dev` de GitHub)

| Variable | Valor |
|----------|-------|
| `PARTNER_CENTER_ENABLED` | `true` |
| `PARTNER_CENTER_WRITE_MODE` | `Live` (solo escribe en los tenants de la lista; `DryRun` nunca envía y `Disabled` no hace nada) |
| `PARTNER_CENTER_WRITE_TENANT_IDS` | IDs de tenant de los clientes de prueba, separados por comas (p. ej. `cdffd03c-b908-4c9a-adeb-d236db4e6614`) |
| `PARTNER_CENTER_ATTESTATION_ACCEPTED` | `true` |
| `PARTNER_CENTER_AUTO_PROVISION` | `true` (por defecto `false`) |
| `PARTNER_CENTER_AUTO_PROVISION_MAX_ORDER_AGE_HOURS` | `24` (por defecto; 1–720) |

Bicep: parámetro `partnerCenterAutoProvision` (bool, `false`) → `PartnerCenter__Writes__AutoProvision`. Se aplica al volver a desplegar. **Revertir**: `PARTNER_CENTER_AUTO_PROVISION=false` (vuelve al manual) o `PARTNER_CENTER_WRITE_MODE=DryRun`.

## Compras recién aprovisionadas y ventana de cancelación (SUBS-NEW-01, CART-TERMS-01)

- **Aceptación de condiciones**: `POST …/orders/{id}/submit` con licencias de término (nuevas o aumentos) exige `acceptPurchaseTerms: true`; el pedido guarda `PurchaseTermsAcceptedAt/By/Version`. Sin aceptación: 400 `order-purchase-terms-required`. Azure plan, cancelaciones y reducciones no la requieren.
- **Visibles de inmediato**: al terminar el checkout, `PurchasedSubscriptions.RecordAsync` crea la suscripción local desde el pedido (`PendingSourceSince`, `PurchasedAt`, `SourceOrderId/LineId`, `PartnerCenterOrderId`) con el `subscriptionId` de la respuesta; si no llegó, usa `pending:<orderId>` y la sincronización la concilia por `orderId`. Microsoft puede tardar hasta 4 horas en listarla.
- **Confirmación**: `PendingSubscriptionWorker` lee por ID (GET, solo lectura) las compras pendientes cada `PartnerCenter:PendingSubscriptionCheckInterval` (10 min) y la sincronización de suscripciones también las confirma. Durante 24 h una compra no listada no se marca como «No encontrada en Microsoft».
- **Ventana de cancelación**: desde SUBS-QTY-01 es el plazo de 6 días del portal (ver abajo); antes, `cancellationAllowedUntilDate` o compra + 168 h. Se valida al agregar al carrito, enviar, aprobar (cliente y partner), aprovisionar a mano y, sobre el recurso vivo, al aprovisionar. Fuera de plazo: `subscription-cancel-window-closed`. Sin ID aún: `subscription-not-yet-synced`. La cancelación es un PATCH del recurso completo con `status: "deleted"` y pasa por `ProvisioningGate` como cualquier escritura.

## Plazo de 6 días (SUBS-QTY-01)

Microsoft permite cancelar o reducir durante 7 días (168 h) tras la compra, la renovación o una alta. El portal cierra antes, a las **144 h** (`PartnerCenter:Writes:CancellationWindowHours`, 1–168), para que una solicitud aprobada al final del plazo todavía llegue a Partner Center a tiempo.

- **Regla** (`CancellationWindow.Deadline`): `plazo = min(cancellationAllowedUntilDate − margen, compra por el portal + ventana)`, con `margen = 168 h − ventana` (24 h por defecto). Si Partner Center no da fecha, cuenta solo la compra; si la suscripción no se compró por el portal, solo la fecha de Partner Center. Sin término (Azure plan): sin plazo. Ejemplos: compra a las 10:00 del día 1 → cierre a las 10:00 del día 7; renovación con `cancellationAllowedUntilDate` el día 20 a las 12:00 → cierre el día 19 a las 12:00.
- Las altas recientes (`refundableQuantity.details`) usan el mismo margen sobre su `allowedUntilDateTime`.
- Se comprueba al agregar al carrito, al enviar, en cada aprobación (la aprobación debe ocurrir antes del cierre), al aprovisionar a mano y sobre el recurso vivo al aprovisionar. Códigos: `subscription-cancel-window-closed` y `subscription-quantity-window-closed`.
- La versión de condiciones aceptadas pasa a `nce-6d-2026-11`.

## Cambio de licencias desde «Mis suscripciones» (SUBS-QTY-01)

1. El cliente elige la nueva cantidad y confirma (aumento: acepta las condiciones de compra; reducción: confirma las licencias que quedan).
2. `POST /api/v1/organizations/{org}/subscriptions/{sub}/quantity-change` crea un pedido con **una línea `QuantityChange`** (las mismas reglas que el carrito) y lo envía en el mismo guardado: `PendingPartnerReview` si lo pide un administrador del cliente, `PendingCustomerApproval` si lo pide un usuario.
3. El partner lo aprueba. Con `AutoProvision` y todas las guardas (modo `Live`, allowlist, atestación, corte de activación, antigüedad ≤ `AutoProvisionMaxOrderAgeHours`), la aprobación guarda la operación y la encola; si falta alguna, queda «Aprobado» para el aprovisionamiento manual.
4. `ProvisioningService` lee el recurso vivo, exige que la cantidad viva sea la aprobada como base (si cambió, falla sin escribir), valida con `NceRules` y envía el **PATCH del recurso completo con `quantity`** (`MS-RequestId` = la operación). 200 → `Succeeded` y `customer_subscriptions.Quantity` se actualiza; 202 → `Accepted`; 5xx/408/red → `NeedsReconciliation` sin reintento ciego.
5. La tarjeta muestra el estado (`quantityChange`): `PendingApproval`, `Applying`, `Applied` o `Failed` con `code` (`subscription-quantity-apply-failed`, `-needs-reconciliation`, `-rejected`).

Reglas: aumento siempre (activa, no de prueba); reducción solo dentro del plazo o de altas recientes; mínimo 1 (`-below-minimum`); máximo del plan (`-above-maximum`); distinta de la actual (`-unchanged`); sin otro cambio abierto (`-change-pending`: pendiente, aprobado, aplicándose, 202 sin reflejar o por conciliar); solo licencias NCE mapeadas (`-not-supported`); sincronizada (`subscription-not-yet-synced`). Partner Center sigue teniendo la última palabra.

## Sincronización en línea y ejecución directa (SYNC-ONLINE-01)

Lectura inmediata tras cada escritura, reconciliador de 202, sincronización periódica, «Actualizar» del cliente,
ejecución directa del autoservicio (`PARTNER_CENTER_SELF_SERVICE_DIRECT`) y registro de cambios append-only: ver
[`ONLINE-SYNC.md`](ONLINE-SYNC.md).

## Pendiente

- Upgrades y cambios de SKU, conversión de pruebas a pago, y activar o desactivar la renovación automática.
- Consultar `provisioningstatus` del pedido para obtener el ID de suscripción cuando el checkout es asíncrono.
- Recuperar operaciones `InProgress` al arrancar el proceso (hoy se reanudan al volver a pedir el aprovisionamiento).
- Cola en Service Bus (PC-03).

## Autorización de escrituras reales (2026-10-20)

El propietario autorizó **explícitamente** escrituras **Live** únicamente para el cliente de prueba `cdffd03c-b908-4c9a-adeb-d236db4e6614` y aceptó la atestación partner-of-record.

Configuración del environment `dev`:
- `PARTNER_CENTER_WRITE_MODE=Live`
- `PARTNER_CENTER_WRITE_TENANT_IDS=cdffd03c-…` (allowlist de un solo cliente)
- `PARTNER_CENTER_ATTESTATION_ACCEPTED=true`

Para el resto de los clientes no cambia nada:
- el `WriteGuardHandler` bloquea cualquier escritura fuera de la allowlist;
- la sync, la facturación y la rentabilidad siguen en **solo lectura**;
- los estados de cuenta solo se generan para el cliente de prueba (`BILLING_STATEMENT_TENANT_IDS`).

**Revertir**: `PARTNER_CENTER_WRITE_MODE=DryRun` y volver a desplegar.
