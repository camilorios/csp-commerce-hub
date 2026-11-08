# Changelog

Cambios aplicados a partir del [diagnóstico técnico y de experiencia](reviews/) del 30/10/2026. Cada entrada indica el hallazgo (ID) que resuelve.

## Sin publicar

### Agregado
- **8 — entorno local**: `docker-compose.yml` con PostgreSQL 17, la API y el portal (`next dev`). Datos semilla de desarrollo (`Database:SeedDevData`, solo en `Development` e idempotentes): organización *Contoso Demo S.A.*, catálogo de Microsoft 365 con complementos y un servicio gestionado, y dos suscripciones (dentro y fuera de la ventana de cancelación). Inicio de sesión simulado: `Auth:Mode=Dev` en la API (`DevAuthHandler`, `Authorization: Bearer dev.<usuario>`, mismos claims `oid`/`tid`/`roles` que Entra) y `PORTAL_AUTH_MODE=dev|test` en el portal, que salta MSAL y muestra un aviso permanente. La API no arranca con `Auth:Mode=Dev` fuera de `Development`/`Testing`/`Test` y el portal rechaza el modo simulado en un servidor de producción (`DevAuthModeTests`, `config.test.ts`). La CSP de `next dev` permite la API en `localhost`; la de producción no cambia. README reescrito con el estado real, diagrama, capacidades, Docker Compose, enlaces a `docs/` y los pendientes de seguridad.
- **8 — corrección**: agregar una línea al carrito ya no falla con 500 cuando no hay credenciales de Partner Center (desarrollo local): `AzureIdentityTokenProvider` crea la credencial al pedir el primer token, no al construirse.
- **4.6 — pruebas E2E y accesibilidad automatizada**: Playwright (`apps/web/e2e`) contra la API real y PostgreSQL con el inicio de sesión simulado (`Auth:Mode=Dev` + semilla, `PORTAL_AUTH_MODE=test`). Flujos: catálogo → agregar → carrito → enviar; pedido de un usuario no administrador → aprobación de la administradora (sin autoaprobación); reducción fuera de la ventana de cancelación bloqueada en la UI y en la API; aprobación del partner. `@axe-core/playwright` revisa cada página del cliente y de la consola y falla con violaciones `serious`/`critical`. Nuevo job `e2e` en CI que sube el reporte HTML como artefacto `playwright-report`. Vitest usa `pool: 'vmThreads'` y excluye `e2e/`.

### Corregido
- **4.6 (axe)**: contraste AA del texto de marca sobre fondos tenues (etiqueta de área, ítem activo del menú lateral, control segmentado: nuevo token `--brand-text`) y de las etiquetas de color del marketplace (`--tone-text`); jerarquía de encabezados del detalle de un caso de uso (`h1` → `h2`); el enlace del carrito ya no tiene un `aria-label` distinto del texto visible: su nombre es "Carrito 2 productos" (WCAG 2.5.3, `CartBadge.test.tsx`).
- **P0-01**: el carrito es por usuario. `POST /organizations/{id}/orders/draft` devuelve o crea el borrador del usuario de forma idempotente, con un índice único parcial por organización y usuario. Los borradores de otros usuarios no se ven ni se pueden editar o enviar.
- **P0-02**: el pedido devuelve subtotales por ciclo de facturación (`totalsByCycle`) y un `estimatedMonthlyUsd`. El carrito muestra "Cargo mensual", "Cargo anual (al aprovisionar)", etc., y un estimado mensual cuando hay ciclos mezclados; ya no suma periodos distintos. También explica el prorrateo de los cambios de licencias.
- **BE-01**: cada línea de pedido guarda una instantánea del ítem (nombre, SKU, plazo y ciclo) al agregarse y al enviarse. El carrito y el detalle del pedido ya no descargan el catálogo para mostrar nombres.
- **P0-03**: nuevo componente `QuantityInput`. Guarda el texto mientras se escribe y lo valida contra el mínimo y el máximo sin forzarlo a cada tecla. Muestra el error en línea (`aria-invalid` y `aria-describedby`). Se usa en el marketplace, en suscripciones (con el mínimo y máximo del ítem mapeado, ahora en `SubscriptionDto`) y en el carrito.
- **UX-04**: la cantidad de las compras nuevas se puede editar en el carrito (`PATCH /orders/{id}/lines/{lineId}`).
- **P0-04**: la API rechaza con 422 (`code: below-cost`) un precio de lista fijo o un precio de cliente por debajo del costo. Solo un PlatformAdmin puede autorizarlo, con `allowBelowCost` y una justificación (mínimo 10 caracteres) que se guarda en el precio y queda en la auditoría. `GET /marketplace/admin/below-cost` lista los "precios en pérdida", y `apply-costs` informa cuántos dejó por debajo del nuevo costo. La consola muestra el aviso, el panel y el flujo de autorización.
- **P0-05**: la API falla cerrado si falta el claim `tid`. `IsHomeTenant` y `IsPartnerStaff` son falsos, y la transformación de claims quita los roles de partner a cualquier identidad autenticada que no sea del tenant propio, incluida una sin `tid`. El `TestAuthHandler` de las pruebas emite siempre `tid`, igual que Entra ID.
- **BE-02**: búsquedas sin distinguir mayúsculas con `ILIKE` en PostgreSQL e índices GIN `pg_trgm` en catálogo, organizaciones, lista de precios y productos. `%` y `_` se escapan. La extensión se permite en `azure.extensions` (Bicep).
- **BE-04**: el directorio de tenants clientes se recarga en segundo plano cada 5 minutos y al terminar una sincronización de clientes. La validación del token solo lee un `ImmutableHashSet`, sin bloqueo ni consultas.
- **BE-05**: la cola del partner (`GET /api/v1/orders`) se pagina por cursor y filtra por organización y fechas. Los pedidos de una organización aceptan `before` y `pageSize`.
- **BE-06**: se eliminó el endpoint de muestra `/api/v1/catalog`.
- **BE-07**: las migraciones al arrancar solo corren en Development; los entornos desplegados migran con el job `--migrate-only` (`databaseLeastPrivilege` activo por defecto).
- **BE-11**: limpieza del comentario XML duplicado.
- **BE-12**: el motivo de rechazo exige al menos 10 caracteres y el portal lo indica.
- **BE-09**: la API publica OpenAPI (`AddOpenApi`), navegable con Scalar en Development. Cada endpoint declara su tipo de respuesta y los números son estrictos en JSON. El contrato se guarda en `apps/api/openapi/v1.json`, y una prueba falla si se desincroniza (`UPDATE_OPENAPI=1` para regenerarlo). El portal genera `lib/api-schema.ts` con `openapi-typescript` (`npm run api:types`) y `types.ts` pasa de ~440 a ~150 líneas, con alias a los tipos generados. El CI verifica que el cliente generado esté al día.
- **4.1**: la configuración del portal se lee en el servidor (`layout.tsx` dinámico) y llega a `Providers` como prop, sin la ida y vuelta a `/api/config` antes de pintar. El título viene de la marca, y el color de marca se aplica desde el servidor. Al cargar se muestran skeletons con la marca (`loading.tsx`) en lugar de "Cargando…".
- **4.2**: TanStack Query para catálogo, categorías, carrito y suscripciones: caché compartida (5 min para el catálogo), sin descargas repetidas entre páginas y reintentos solo en lecturas. El badge del carrito cuenta de forma optimista las altas en curso y las mutaciones actualizan o invalidan la caché; se eliminó `notifyCartChanged`/`CART_CHANGED`.
- **4.3**: el estado del Marketplace vive en la URL (`?q=` con debounce de 250 ms, `cat`, `addon`, `sort`) y cada caso de uso tiene su ruta `/portal/solutions/[useCaseId]`.
- **5.x — sistema de diseño**:
  - tokens en `app/styles/tokens.css`: espaciado, radios, sombras, escala tipográfica, `--header-h` para los elementos sticky, escala de marca, acento comercial y colores por familia de producto (con modo oscuro);
  - tipografía Inter con `next/font` sobre base de 16 px y cifras tabulares en importes;
  - iconos de `lucide-react` en lugar de "+", "?", "$" y emojis;
  - "Gratis" en `--success` y cintas comerciales en `--accent` (`--danger` queda solo para errores);
  - eliminado el CSS muerto (`.shell-*`, `.product-*`, `.filters`, etc.);
  - nueva landing con propuesta de valor, beneficios y señales de confianza;
  - componentes base `Dialog`, `Menu`, `Toast`, `EmptyState` y `QuantityInput`.
- **5.1-5 / A11Y-05**: el color de texto sobre la marca se calcula para cumplir AA (contraste de 4.5:1 o más).
- **A11Y-01**: el editor del catálogo usa `<dialog>` nativo (foco atrapado, Escape y devolución del foco) y pide confirmar antes de descartar cambios.
- **A11Y-02**: el menú de usuario es accesible (`aria-expanded`, Escape, cierra al hacer clic fuera o al perder el foco).
- **A11Y-03**: el marketplace anuncia el número de resultados con `aria-live`.
- **A11Y-04**: el precio se lee con texto `.sr-only` en lugar de `aria-label` en un `<p>`.
- **UX-05**: avisos globales en una esquina que se cierran solos a los 5 s, con botón de cerrar.
- **4.5**: la página del catálogo de la consola se dividió en `components/catalog-admin/*` (de 657 a 156 líneas), los 32 `style={{…}}` pasaron a clases, y el locale y la zona horaria vienen de `PORTAL_LOCALE` y `PORTAL_TIMEZONE`.
- **UX-01**: página de detalle `/portal/catalog/[sku]`. Incluye descripción y características completas, todas las opciones de plazo y facturación con precio, precio por mes y ahorro, explicación de los plazos NCE (ventana de 7 días), complementos compatibles, preguntas frecuentes y una caja de compra.
- **UX-02**: las variantes de un producto (mensual, anual con pago mensual, anual con pago por adelantado…) se muestran en una sola tarjeta con selector y ahorro ("ahorra 17 %"). La API expone un `productKey` opaco que no revela identificadores de Partner Center. Los destacados ya no se repiten entre los planes.
- **UX-03**: casilla "Comparar" (hasta 3 planes, guardados en la URL), barra de comparación y tabla `/portal/catalog/compare` con precio por mes, compromiso, "ideal para" y las características en filas.
- **UX-06**: antes de cancelar una suscripción se abre un diálogo con las consecuencias (pérdida de acceso, retención de datos de unos 30 días y reembolso prorrateado) y una casilla de entendido. Antes de enviar el pedido se muestra un resumen final con aceptación de términos.
- **UX-07**: cada suscripción muestra su costo actual y el precio por licencia (`SubscriptionDto.unitPriceUsd`). Al cambiar la cantidad aparece una vista previa: "Nuevo cargo estimado: +US$ 42 al mes".
- **UX-08**: el detalle del pedido muestra una línea de tiempo (Enviado → Aprobado por tu empresa → Revisado por tu proveedor → Aprovisionando → Listo) con fechas y el motivo de rechazo. La API expone `customerApprovedAt` y `partnerReviewedAt`.
