# CSPHUB-UI Fase 2 · Nueva venta y búsqueda global (25/11/2026)

Pedido de Alber del 25/11/2026. Continúa la Fase 1 (`docs/design/2026-11-23/`): mismo lenguaje visual (CSS Modules con tokens, componentes de `components/ui/`), sin cambios de API, de rutas existentes ni de permisos. El mockup 02 (Nueva venta) no se recibió como imagen; la pantalla se diseñó con el lenguaje de los mockups 01, 03 y 04.

Capturas: `screens/` (escritorio 1440 px y móvil 390 px, datos ficticios con la API interceptada). `antes-consola-resumen-*` es el Inicio de consola al cierre de la Fase 1 (sin el KPI de renovaciones); `despues-*` son las pantallas de esta fase: Inicio con el KPI, `/portal/admin/renewals`, Nueva venta (pasos 1 a 4, enviado y sin clientes) y la búsqueda global abierta. En la captura de la búsqueda la API simulada devuelve todos los clientes sin filtrar; la API real filtra por nombre. Se apila sobre RENEWALS-30D-01 (KPI de renovaciones en el Inicio y `/portal/admin/renewals`).

## 1. Nueva venta (`/portal/admin/new-sale`)

**Estructura.** Asistente de cuatro pasos con indicador de progreso arriba y un resumen fijo a la derecha (debajo en móvil):

1. **Cliente**: lista con búsqueda por nombre (radio por cliente).
2. **Producto y plan**: productos publicados y con precio para ese cliente, agrupados por producto (variantes de plazo/frecuencia juntas, como en el marketplace), con «desde $X · N opciones»; luego el plan (plazo del compromiso). Máximo 40 productos visibles: el resto se acota escribiendo.
3. **Cantidad y frecuencia de cobro**: frecuencia como radios, cantidad con su rango (mínimo/máximo de la oferta). Los planes por porcentaje del estado de cuenta no llevan cantidad. Aviso de compromiso por todo el plazo en planes anuales/trienales.
4. **Revisión y confirmación**: el pedido borrador real (número, líneas, totales con `CartSummary`), casilla de confirmación de los términos de compra y «Enviar pedido». Después, pantalla de pedido enviado con enlace a Aprobaciones.

**Decisiones.**

- **Solo compone endpoints existentes** del carrito: catálogo del cliente, borrador, agregar línea y enviar con los términos. La lógica de precios, aprobación y aprovisionamiento no cambia.
- **Solo clientes donde el usuario es miembro.** La API solo deja crear pedidos a miembros de la organización; el partner revisa y aprueba, pero no compra en nombre del cliente (MARKETPLACE.md). Por eso el paso 1 lista únicamente esas organizaciones y lo explica en una línea. Si el usuario no es miembro de ningún cliente, un estado vacío lo dice y lleva a «Clientes y accesos». **Vender en nombre del cliente requiere un cambio de API y de permisos (fuera de alcance de esta fase).**
- **Un botón deshabilitado siempre dice por qué** (regla de la Fase 1): debajo de «Continuar» aparece el motivo («Elige un producto para continuar», «La cantidad está fuera del rango permitido»…), enlazado con `aria-describedby`. Las claves de esos mensajes están tipadas (`blockedKey`), así `tsc` detecta un motivo sin texto.
- **La línea se agrega al borrador al pasar a Revisión** («Agregar y revisar»). Si el carrito del cliente ya tenía líneas, la revisión lo dice: se envían juntas. «Atrás» desde Revisión deshace lo que agregó el asistente (borra la línea o devuelve la cantidad anterior), para no dejar el carrito alterado.
- **El resumen lateral** muestra cliente, producto, plan, frecuencia, cantidad y un estimado (precio × cantidad por periodo) mientras se arma; en Revisión muestra el total real del pedido. Nota: precio estimado, el cargo final lo emite Microsoft.
- **Disponibilidad**: se listan los productos publicados con su precio actual; Microsoft confirma la oferta al aprovisionar. Si falla, el pedido queda en «Aprovisionamiento fallido» y se resuelve desde Aprobaciones (no se inventa una verificación previa que la API no tiene).
- **Accesibilidad**: al cambiar de paso el foco va al título del paso («Paso 2 de 4 · Producto y plan»); opciones agrupadas con `fieldset`/`legend`; pasos con el `Stepper` de la Fase 1.
- **Menú**: entrada «Nueva venta» en el grupo Comercial de la consola.

## 2. Búsqueda global (Ctrl K / Cmd K)

**Estructura.** Diálogo modal desde cualquier pantalla de la consola o del portal (atajo de teclado o botón «Búsqueda global» en la barra superior, que muestra «Ctrl K»). Resultados agrupados: *Ir a* (secciones), *Clientes*, *Pedidos*, *Suscripciones*; hasta 5 por grupo.

**Decisiones.**

- **Solo datos que la API ya da al usuario**: secciones filtradas por rol (las mismas del menú), clientes (organizaciones) solo para quien administra el partner, pedidos de la empresa seleccionada y de la cola de aprobación, suscripciones de la empresa seleccionada. Sin endpoint nuevo de búsqueda.
- **Coincidencia por palabras**, sin acentos ni mayúsculas, como el buscador del marketplace; con menos de 2 letras se muestran las secciones.
- **Elegir una empresa propia, o un pedido/suscripción de ella**, cambia la empresa seleccionada antes de navegar.
- **Patrón combobox + listbox ARIA**: `aria-activedescendant`, flechas ↑ ↓ para moverse, Enter para abrir, Esc cierra y devuelve el foco a donde estaba; foco atrapado en el diálogo; el conteo de resultados se anuncia en una región `aria-live`. El botón declara su atajo con `aria-keyshortcuts="Control+K Meta+K"` (nombres de tecla de la especificación ARIA, no se traducen; la prueba `no-literal-text` lo trata como atributo técnico).
- Todos los textos (incluida la ayuda de teclas del pie) vienen de `messages/es.json` y `en.json`.

## 3. Móvil (390 px)

- Asistente en una columna (desde 960 px): pasos arriba, resumen debajo del formulario.
- La búsqueda global ocupa toda la pantalla (desde 768 px) y oculta la ayuda de teclas del pie.

## Pruebas

- Vitest: `lib/newSale` (motivos de bloqueo, plazos y frecuencias), `lib/palette` (coincidencias, grupos, límites por rol), componentes del asistente y de la paleta (teclado, foco, axe sin violaciones), `no-literal-text`.
- e2e: `new-sale-palette.spec.ts`; `/portal/admin/new-sale` en `a11y.spec.ts` (es) e `i18n.spec.ts` (en).
