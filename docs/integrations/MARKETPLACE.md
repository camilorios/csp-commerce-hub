# Marketplace B2B

Estado: Sprint 3 (backend). Las aprobaciones **solo registran la intención de compra**: nada se aprovisiona en Partner Center hasta el Sprint 4, con reglas NCE validadas y autorización explícita.

## Catálogo

- `CatalogItem` es el catálogo **interno**: SKU propio, nombre, categoría, término, ciclo, costo, margen y publicación.
- La relación con Partner Center (`PartnerCenterProductId`, `SkuId`, `AvailabilityId`) es un mapeo interno que **nunca se expone a clientes**.
- Solo se puede publicar un ítem mapeado a un producto existente en el catálogo sincronizado de Partner Center.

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
- **Un plan activo por línea y cliente**: al agregar al carrito y al enviar, `409` con `code` `managed-plan-line-taken-microsoft365` o `managed-plan-line-taken-azure` si el cliente ya tiene un plan de esa línea entregado, otra línea del mismo pedido lo pide o hay otro pedido en curso con uno. El aprovisionamiento lo vuelve a comprobar. No existe todavía un flujo de **cambio de plan**: se rechaza con mensaje claro hasta que el partner finalice el actual.
- **Plan activo** = línea `NewSubscription` del plan con su operación de aprovisionamiento `Live` en `Succeeded` (no cuenta DryRun). El porcentaje y la base se toman de la instantánea de la línea del pedido (`OrderLine.PercentOfStatement/PercentBase/ServiceLine`); las compras anteriores a MANAGED-01 usan los del catálogo.
- **Cálculo** (al generar o regenerar los borradores de estados de cuenta, `ManagedServicePlans.BuildStatementLines`): por cada plan activo a la fecha de fin del periodo de la factura de Microsoft, una línea `Charge` de categoría `ManagedService` = `redondear(porcentaje × subtotal de la base, 2)` en la moneda del estado de cuenta, con costo 0 y base de precio `managed-percent`. El subtotal es la suma de los cargos de la base **antes de impuestos** (los estados de cuenta ya se construyen con el `Subtotal` de Microsoft, sin `TaxTotal`) y **sin ajustes manuales**. Si la base es 0 o negativa (solo créditos), **se omite la línea**. Sin prorrateo: un plan entregado después del fin del periodo empieza en el siguiente estado de cuenta.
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

ManageCatalog = PlatformAdmin y PartnerOperator. ManageFinance = PlatformAdmin y FinanceAnalyst.

## Pendiente

- Interfaz de autoservicio en Next.js con login MSAL.
- Notificaciones de aprobación.
- Totales separados por ciclo de facturación (hoy el total suma por periodo de cada ítem).
- Fuente automática de la TRM.
