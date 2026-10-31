# Changelog

Cambios aplicados a partir del [diagnóstico técnico y de experiencia](reviews/) del 30/10/2026. Cada entrada indica el hallazgo (ID) que resuelve.

## Sin publicar

### Corregido
- **P0-01**: el carrito es por usuario. `POST /organizations/{id}/orders/draft` devuelve o crea el borrador del usuario de forma idempotente, con un índice único parcial por organización y usuario. Los borradores de otros usuarios no se ven ni se pueden editar o enviar.
- **P0-02**: el pedido devuelve subtotales por ciclo de facturación (`totalsByCycle`) y un `estimatedMonthlyUsd`. El carrito muestra "Cargo mensual", "Cargo anual (al aprovisionar)", etc., y un estimado mensual cuando hay ciclos mezclados; ya no suma periodos distintos. También explica el prorrateo de los cambios de licencias.
- **BE-01**: cada línea de pedido guarda una instantánea del ítem (nombre, SKU, plazo y ciclo) al agregarse y al enviarse. El carrito y el detalle del pedido ya no descargan el catálogo para mostrar nombres.
