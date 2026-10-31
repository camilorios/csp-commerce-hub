# Changelog

Cambios aplicados a partir del [diagnóstico técnico y de experiencia](reviews/) del 30/10/2026. Cada entrada indica el hallazgo (ID) que resuelve.

## Sin publicar

### Corregido
- **P0-01**: el carrito es por usuario. `POST /organizations/{id}/orders/draft` devuelve o crea el borrador del usuario de forma idempotente, con un índice único parcial por organización y usuario. Los borradores de otros usuarios no se ven ni se pueden editar o enviar.
- **P0-02**: el pedido devuelve subtotales por ciclo de facturación (`totalsByCycle`) y un `estimatedMonthlyUsd`. El carrito muestra "Cargo mensual", "Cargo anual (al aprovisionar)", etc., y un estimado mensual cuando hay ciclos mezclados; ya no suma periodos distintos. También explica el prorrateo de los cambios de licencias.
- **BE-01**: cada línea de pedido guarda una instantánea del ítem (nombre, SKU, plazo y ciclo) al agregarse y al enviarse. El carrito y el detalle del pedido ya no descargan el catálogo para mostrar nombres.
- **P0-03**: nuevo componente `QuantityInput`. Guarda el texto mientras se escribe y lo valida contra el mínimo y el máximo sin forzarlo a cada tecla. Muestra el error en línea (`aria-invalid` y `aria-describedby`). Se usa en el marketplace, en suscripciones (con el mínimo y máximo del ítem mapeado, ahora en `SubscriptionDto`) y en el carrito.
- **UX-04**: la cantidad de las compras nuevas se puede editar en el carrito (`PATCH /orders/{id}/lines/{lineId}`).
- **P0-04**: la API rechaza con 422 (`code: below-cost`) un precio de lista fijo o un precio de cliente por debajo del costo. Solo un PlatformAdmin puede autorizarlo, con `allowBelowCost` y una justificación (mínimo 10 caracteres) que se guarda en el precio y queda en la auditoría. `GET /marketplace/admin/below-cost` lista los "precios en pérdida", y `apply-costs` informa cuántos dejó por debajo del nuevo costo. La consola muestra el aviso, el panel y el flujo de autorización.
- **P0-05**: la API falla cerrado si falta el claim `tid`. `IsHomeTenant` y `IsPartnerStaff` son falsos, y la transformación de claims quita los roles de partner a cualquier identidad autenticada que no sea del tenant propio, incluida una sin `tid`. El `TestAuthHandler` de las pruebas emite siempre `tid`, igual que Entra ID.
