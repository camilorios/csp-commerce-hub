# Marketplace B2B

Estado: Sprint 3 (backend). Las aprobaciones **solo registran la intención de compra**: nada se aprovisiona en Partner Center hasta el Sprint 4, con reglas NCE validadas y autorización explícita.

## Catálogo

- `CatalogItem` es el catálogo **interno**: SKU propio, nombre, categoría, término, ciclo, costo, margen y publicación.
- La relación con Partner Center (`PartnerCenterProductId`, `SkuId`, `AvailabilityId`) es un mapeo interno que **nunca se expone a clientes**.
- Solo se puede publicar un ítem mapeado a un producto existente en el catálogo sincronizado de Partner Center.

### Catálogo sincronizado desde Partner Center (CATALOG-SYNC-01)

Tipo de sincronización `Catalog` (`POST /api/v1/partner-center/sync/catalog`, «Sincronizar ahora» en la consola de Partner Center y «Sincronizar catálogo ahora» en *Catálogo y precios*; automática cada `PartnerCenter:OnlineSync:CatalogIntervalHours`, 24 h por defecto, con el mismo programador e historial que clientes y suscripciones). Solo lectura: `GET /v1/products/{p}/skus?country=` y `GET …/skus/{s}/availabilities?country=` en el país del catálogo (`CatalogCountries[0]`).

| Caso | Qué hace | Qué nunca toca |
|------|----------|----------------|
| Ítem existente (licencia o software con producto, SKU, término y ciclo) | Disponibilidad vigente para su término y ciclo (PROV-AVAIL-01), `MicrosoftName` (nombre del SKU en Partner Center; `Name` lo sigue solo si el partner no lo renombró) y costo de Microsoft desde la lista de precios importada (comercial, la fila vigente más reciente) | Margen, precio fijo, publicación, audiencia, destacados |
| Ya no se ofrece (producto 404, SKU ausente o sin disponibilidad comprable para su término y ciclo) | `UnavailableSince` + motivo: el cliente no lo ve ni puede comprarlo (`VisibleItems`, `NceRules.ValidatePurchase`); el admin lo ve con «No disponible en Microsoft». Se limpia solo si la oferta vuelve | No se borra |
| Oferta nueva (otro SKU, término o ciclo de un producto que ya está en el catálogo, o de un producto recomendado del espejo de productos) | Borrador sin publicar, margen 0, sin precio fijo, costo de la lista de precios si existe, categoría recomendada / la del mismo producto / «Por clasificar». No se crean pruebas (*trial*) ni términos que el portal no vende; un borrador borrado no se vuelve a crear | — |
| Falla la lectura de un producto o SKU | Sus ítems quedan como estaban, cuentan como fallidos y se nombran en el error (`CompletedWithErrors`); el resto sigue | — |

Una ejecución repetida sin cambios en Partner Center no escribe nada (sin auditoría). Los cambios quedan en `audit_entries` (propiedades cambiadas). La importación manual de la lista de precios y «Aplicar costos» siguen como respaldo; la API de *price sheet* no se usa porque exige App+User. Con precio por margen (sin precio fijo), el precio de venta sigue al costo de Microsoft, como con «Aplicar costos».

#### Términos y ciclos de los borradores (CATALOG-SYNC-02)

Pedido de Alber del 20/11/2026: en dev la primera ejecución creó 44 borradores de 5 productos con P1Y/annual, P1Y/monthly y P1M/monthly. Los borradores nuevos se limitan a las combinaciones término/ciclo que el partner vende:

| Configuración | Variable de entorno | Por defecto |
|---|---|---|
| `PartnerCenter:CatalogDraftTermCycles` | `PartnerCenter__CatalogDraftTermCycles=P1Y/monthly,P1M/monthly` (una lista separada por comas) o `PartnerCenter__CatalogDraftTermCycles__0=P1Y/monthly`, `__1=P1M/monthly` | `P1Y/monthly,P1M/monthly` (contrato anual y contrato mensual, ambos con facturación mensual) |

- Formato `TÉRMINO/ciclo`, sin distinguir mayúsculas, separado por comas o como arreglo (se pueden combinar). Vacía o ausente → el valor por defecto. Una combinación que el portal no vende (p. ej. `P1M/annual`) o mal escrita impide que la API arranque (`ValidateOnStart`), como el resto de las opciones de Partner Center.
- Solo limita la **creación** de borradores. Los ítems existentes (publicados, creados por el partner o borradores) se siguen actualizando igual (disponibilidad, nombre, costo, «no disponible»), sea cual sea su término. Las ofertas nuevas con otra combinación no se crean y se cuentan como **omitidas** (`sync_runs.ItemsSkipped`; no cuenta pruebas ni términos que el portal no vende, que nunca se crean).
- **Limpieza** en cada ejecución: un borrador cuya combinación ya no está permitida se elimina con **borrado lógico** (`IsDeleted`, como cualquier borrado del catálogo; la fila queda para auditoría y se puede recuperar) solo si se cumplen todas: lo creó la propia sincronización, nunca se publicó, margen 0 y sin precio fijo, nadie lo editó y nada lo referencia (líneas de pedido o carrito, precios por cliente, audiencia, planes administrados, casos de uso, solicitudes de cotización `catalog:<sku>`; también los borrados). Se cuenta como **limpiado** (`sync_runs.ItemsCleaned`) y queda en `audit_entries` (`Deleted`, actor sistema, `CorrelationId` = ID de la ejecución) y en el log.
- **Cómo se sabe que lo creó la sincronización** (sin columna nueva): por la auditoría que ya existe. La sincronización corre como actor de sistema con el ID de la ejecución como `CorrelationId`; un ítem es «de la sincronización» solo si su rastro en `audit_entries` tiene su `Created` y **todas** sus entradas con actor nulo y un `CorrelationId` de una ejecución `Catalog`. Cualquier edición de una persona (o de otro proceso) lo excluye para siempre; sin rastro de auditoría no se toca. Esto también reconoce los 44 borradores que creó CATALOG-SYNC-01 en dev.
- Si la combinación vuelve a permitirse, el borrador limpiado se **restaura** (mismo ID y código) en lugar de crear otro. Un borrador que **el partner** borró sigue sin volver a crearse.
- *Catálogo y precios* → «Sincronización con Partner Center» muestra las combinaciones permitidas («Contrato anual con facturación mensual y Contrato mensual con facturación mensual») y, de la última ejecución, «Omitidos (término no permitido)» y «Borradores limpiados» (ES/EN). `GET /api/v1/marketplace/admin/catalog-sync` devuelve `allowedDraftTermCycles`; `SyncRunDto` trae `itemsSkipped` e `itemsCleaned`.

## Precios

> **Guatemala (configuración actual):** precios **solo en USD**. `Marketplace:LocalCurrency` vacío: no hay conversión ni se pueden registrar tipos de cambio (409). Para mostrar una moneda local (p. ej. COP o GTQ), basta con definir el código ISO 4217. Los montos se redondean a unidades enteras en COP/CLP/PYG/JPY y a 2 decimales en el resto.

```
precio_unitario_usd = precio_fijo_cliente
                   ?? redondear(costo × (1 + margen_cliente ?? margen_por_defecto), 2)
precio_cop          = redondear(precio_usd × TRM_vigente, 0)
```

- El margen va de 0 a 300 %. El precio fijo debe ser mayor que 0.
- TRM vigente = la tasa USD/COP con la fecha efectiva más reciente que sea ≤ hoy. Las tasas son inmutables por fecha y las registra Finanzas con su fuente.
- Los clientes ven solo el precio, nunca el costo ni el margen. El personal del partner ve el detalle en `/marketplace/admin/items`.

## Servicios administrados (MANAGED-01)

Planes propios del partner (`Kind = ManagedService`, nunca van a Partner Center), **independientes por línea de servicio** (`ServiceLine`):

| Línea | Qué administra | Base del porcentaje en el estado de cuenta |
|-------|----------------|---------------------------------------------|
| `Microsoft365` | El tenant de licenciamiento | Cargos de la sección **Licencias** (`StatementLineCategory.License`: Microsoft 365 y toda licencia que no sea Azure) |
| `Azure` | Los servicios de nube de Azure | Cargos de **Consumo de Azure** (`StatementLineCategory.AzureConsumption`) |

| Plan | SKU Microsoft 365 | SKU Azure | Precio |
|------|-------------------|-----------|--------|
| Business | `MS-M365-BUSINESS` | `MS-AZURE-BUSINESS` | 10 % |
| Enterprise | `MS-M365-ENTERPRISE` | `MS-AZURE-ENTERPRISE` | 15 % |
| VIP | `MS-M365-VIP` | `MS-AZURE-VIP` | 25 % |

- **Precio**: `PricingModel = PercentOfStatement` con `PercentOfStatement` (0-100) y `PercentBase` opcional (null = la propia línea; configurable por plan). No tienen precio unitario (`Price = null` para el cliente), ni precio fijo, ni cotización, ni precio especial por cliente; cantidad 1 y sin plazo NCE. Frecuencia de cobro: mensual.
- **Un plan abierto por línea y cliente**: al agregar al carrito y al enviar, `409` con `code` `managed-plan-line-taken-microsoft365` o `managed-plan-line-taken-azure` si el cliente ya tiene un plan de esa línea (activo sin fecha de fin o pendiente de confirmar), otra línea del mismo pedido lo pide o hay otro pedido **en curso** con uno (pendiente de aprobación, aprobado o aprovisionándose). Los pedidos rechazados, cancelados y con aprovisionamiento fallido (`ProvisioningFailed`) **ya no bloquean** la línea (MANAGED-02). La regla la garantiza la base de datos (ver inscripciones). Solo aplica a planes por porcentaje.
- **Cambio de plan (MANAGED-02)**: el partner **finaliza** el plan actual en la ficha del cliente; la línea queda libre al instante y el cliente pide el nuevo plan desde el Marketplace. El nuevo plan empieza según D3.
- **El porcentaje se fija al agregar al carrito** (instantánea en la línea). Si al **enviar** el porcentaje o la base del catálogo cambiaron, el envío responde `409` `managed-plan-price-changed` («El porcentaje … cambió … vuelve a enviar el pedido para confirmarlo»): el carrito queda guardado con el porcentaje vigente y el portal lo recarga para que el cliente lo revise y lo confirme enviando de nuevo. Al enviar ya no se toma un porcentaje distinto en silencio.
- **Cálculo** (al generar o regenerar los borradores de estados de cuenta, `ManagedServicePlans.BuildStatementLines`): por cada **inscripción activa** vigente en el periodo, una línea `Charge` de categoría `ManagedService` = `redondear(porcentaje de la inscripción × subtotal de la base, 2)` en la moneda del estado de cuenta, con costo 0 y base de precio `managed-percent`. **Nunca se usa el porcentaje actual del catálogo.** Un cargo de la base cuenta para un plan solo si su periodo (`ChargeStartDate`–`ChargeEndDate`) se cruza con la vigencia del plan (`StartsAt`–`EndsAt`); si dos planes de la misma línea se cruzan con un cargo, lo toma el que empezó después. El subtotal es la suma de esos cargos **antes de impuestos** (los estados de cuenta ya se construyen con el `Subtotal` de Microsoft, sin `TaxTotal`) y **sin ajustes manuales**. Si la base es 0 o negativa (solo créditos), **se omite la línea**. Sin prorrateo dentro de un cargo: un plan entregado después del fin del periodo empieza en el siguiente estado de cuenta. Los estados aprobados o emitidos no se recalculan.

### Inscripciones de planes (MANAGED-02)

Tabla `managed_plan_enrollments` (`ManagedPlanEnrollment`): organización, línea de servicio, ítem, nombre y SKU del plan, **porcentaje y base congelados**, estado, origen (`Purchase`/`Backfill`), `StartsAt`, `EndsAt` (inclusive; null = sin fin), línea y pedido de origen, quién y cuándo confirmó o finalizó, motivo, `ConcurrencyStamp`. Filtro global por tenant y Row-Level Security como las demás tablas de organización; cada cambio queda en `audit_entries`.

| Estado | Qué es | ¿Cobra? | ¿Ocupa la línea? |
|--------|--------|---------|------------------|
| `Requested` | Reserva creada **al enviar** el pedido, en el mismo guardado | No | Sí, mientras el pedido siga en curso; se libera si el pedido se rechaza, se cancela o falla el aprovisionamiento |
| `PendingConfirmation` | Plan entregado antes de MANAGED-02 (backfill) | No, hasta que el partner lo confirme (D2) | Sí |
| `Active` | Entregado en vivo (`Live` + `Succeeded`, nunca DryRun) con el % de su línea de pedido | Sí, en los periodos de su vigencia | Sí mientras no tenga `EndsAt` |
| `Ended` | Reserva liberada o plan sin confirmar finalizado | Nunca | No |

- **Índice único parcial** `IX_managed_plan_enrollments_OrganizationId_ServiceLine_Open` sobre `(OrganizationId, ServiceLine)` `WHERE "Status" IN ('Requested','PendingConfirmation','Active') AND "EndsAt" IS NULL AND NOT "IsDeleted"`: dos envíos (o dos entregas) simultáneos del mismo plan no pueden pasar ambos; la violación se traduce al `409 managed-plan-line-taken-*`. Índice único adicional por `SourceOrderLineId`.
- **Aprovisionamiento**: al entregar en vivo, la reserva pasa a `Active` (o se crea, para pedidos enviados antes del despliegue). Si otro plan ocupa la línea, la operación queda `Failed` con el motivo y no se entrega.
- **Consola** (Organizaciones → elegir cliente): lista «Planes de servicios administrados» con estado, porcentaje y vigencia, y los botones **Finalizar** y **Confirmar** (con diálogo de confirmación que explica desde cuándo rige). Endpoints con la política `ManageOrganizations` (PlatformAdmin y PartnerOperator):
  - `GET /api/v1/organizations/{id}/managed-plans` → planes y la configuración D1-D3.
  - `POST /api/v1/organizations/{id}/managed-plans/{enrollmentId}/end` `{ concurrencyStamp, endsOn?, reason? }` → `EndsAt` según D1; la línea queda libre. Un plan pendiente de confirmar termina hoy, sin cargos. Una reserva de un pedido en curso no se finaliza aquí (se rechaza o cancela el pedido): `409`.
  - `POST /api/v1/organizations/{id}/managed-plans/{enrollmentId}/confirm` `{ concurrencyStamp }` → `PendingConfirmation` pasa a `Active`, cobrando desde el mes en curso (nunca periodos anteriores).

### Etiquetas del cliente en Partner Center (PLAN-TAGS-01)

El plan también se lee y se refleja en las etiquetas `M365 = <Plan>` / `Azure = <Plan>` del cliente en Partner Center
(origen `PartnerCenterTag`, pendiente de confirmación). Al borrar la etiqueta en Partner Center, la sincronización da de
**baja el plan con cobro hasta fin de mes (D1)**: el mes en curso se cobra completo y desde el siguiente no hay cargo
(decisión de Alber del 19/11/2026; `ManagedServices:EndMode = EndOfCurrentMonth`, valor por defecto). La baja se registra
al detectarla, pero el cargo no se corta ese día. Un plan sin confirmar termina sin cobro. La escritura es manual (no hay
API documentada).
Ver [PLAN-TAGS.md](PLAN-TAGS.md).

### Decisiones de negocio parametrizadas (`ManagedServices:*`)

Valores **confirmados por el partner (Alber Pérez) el 19-nov-2026**: los valores por defecto de la tabla son la decisión vigente. Se pueden cambiar en `appsettings` / variables de entorno (`ManagedServices__EndMode`, etc.) sin migraciones:

| Clave | Por defecto | Alternativa | Efecto |
|-------|-------------|-------------|--------|
| `ManagedServices:EndMode` (D1) | `EndOfCurrentMonth`: «Finalizar» fija `EndsAt` = último segundo del mes en curso (UTC). El mes en curso se cobra; el siguiente, no | `ChosenDate`: el partner elige la fecha (`endsOn`, fin de ese día UTC), desde el inicio del mes en curso y no antes del inicio del plan | Cuándo deja de cobrarse |
| `ManagedServices:LegacyPurchases` (D2) | `PendingConfirmation`: las compras previas (backfill) no cobran hasta que el partner las confirme | `ChargeFrozenPercent`: se cobran como activas con el % congelado por la migración (el del catálogo al migrar) | Compras anteriores a MANAGED-02. «No crearlas / no cobrar y liberar la línea» = finalizarlas desde la consola |
| `ManagedServices:NewPlanStart` (D3) | `NextPeriod`: tras finalizar, el plan nuevo de la misma línea empieza el 1.º del mes siguiente al fin del anterior (nunca dos planes de la línea en un periodo) | `SamePeriod`: empieza al entregarse y, en el periodo en que se cruzan, solo se cobra el nuevo | Cambio de plan |

La migración `ManagedEnrollments01` siempre crea las compras previas en `PendingConfirmation` (no cobran); cambiar D2 a `ChargeFrozenPercent` las cobra sin otra migración, y volver a `PendingConfirmation` deja de cobrarlas en los borradores que se regeneren.
- La base por línea (licencias para Microsoft 365, Azure para Azure) es una **inferencia razonable** del pedido de negocio; si se quiere otra, se cambia `PercentBase` del plan.

## Pedidos y aprobaciones

```mermaid
stateDiagram-v2
  [*] --> Draft
  Draft --> PendingCustomerApproval: submit (CustomerUser)
  Draft --> PendingPartnerReview: submit (CustomerAdmin)
  PendingCustomerApproval --> PendingPartnerReview: customer-approval (otro CustomerAdmin)
  PendingCustomerApproval --> Rejected: reject (CustomerAdmin, motivo)
  PendingPartnerReview --> Approved: partner-approval (PlatformAdmin/PartnerOperator)
  PendingPartnerReview --> Rejected: reject (partner, motivo)
  Draft --> Cancelled
  PendingCustomerApproval --> Cancelled
  PendingPartnerReview --> Cancelled
```

- **Segregación de funciones**: quien envía un pedido no puede aprobarlo.
- **Congelación de precios**: al enviar se recalculan las líneas y se guardan el total en USD, el total en COP y la TRM usada. Los cambios de precio posteriores no afectan al pedido.
- Solo los miembros de la organización crean pedidos. El personal del partner los revisa pero no compra en nombre del cliente.
- Concurrencia optimista: cada transición exige el `concurrencyStamp`; si está obsoleto, responde 409.
- Las violaciones de reglas responden 409 y las de validación 400. Un pedido de otra organización responde 404.

## Solicitudes de autoservicio sobre suscripciones

Una línea `QuantityChange` pide una nueva cantidad para una suscripción sincronizada:

- La oferta se mapea al ítem por `productId:skuId` del `offerId`.
- El total de la línea es `precio × (nueva − actual)` y es negativo en reducciones.
- **Pre-chequeo NCE**: una reducción solo se permite si `CancellationAllowedUntilDate` es posterior a ahora. Se volverá a validar al aprovisionar (Sprint 4).

## Endpoints

| Método y ruta | Política |
|---------------|----------|
| `GET /api/v1/marketplace/categories` | autenticado |
| `POST /api/v1/marketplace/categories` | ManageCatalog |
| `GET /api/v1/marketplace/items?organizationId&categoryId&kind&search&page` | miembro de la organización o personal del partner |
| `GET/POST/PUT /api/v1/marketplace/admin/items` | PartnerStaff (lectura) / ManageCatalog (escritura) |
| `PUT /api/v1/organizations/{id}/prices/{itemId}` | ManageCatalog |
| `GET /api/v1/finance/exchange-rates/current`, `POST /api/v1/finance/exchange-rates` | autenticado / ManageFinance |
| `GET/POST /api/v1/organizations/{id}/orders` | miembro (crear) / filtro de tenant (leer) |
| `POST .../orders/{orderId}/lines`, `DELETE .../lines/{lineId}` | miembro, solo en Draft |
| `POST .../submit`, `/customer-approval`, `/partner-approval`, `/reject`, `/cancel` | según el flujo |
| `GET /api/v1/organizations/{id}/managed-plans`, `POST .../managed-plans/{enrollmentId}/end`, `/confirm` | ManageOrganizations |

ManageCatalog = PlatformAdmin y PartnerOperator. ManageFinance = PlatformAdmin y FinanceAnalyst.

## Pendiente

- Interfaz de autoservicio en Next.js con login MSAL.
- Notificaciones de aprobación.
- Totales separados por ciclo de facturación (hoy el total suma por periodo de cada ítem).
- Fuente automática de la TRM.
