# Changelog

Cambios aplicados a partir del [diagnóstico técnico y de experiencia](reviews/) del 30/10/2026. Cada entrada indica el hallazgo (ID) que resuelve.

## Sin publicar

### Corregido
- **P0-01**: el carrito es por usuario. `POST /organizations/{id}/orders/draft` devuelve o crea el borrador del usuario de forma idempotente, con un índice único parcial por organización y usuario. Los borradores de otros usuarios no se ven ni se pueden editar o enviar.
