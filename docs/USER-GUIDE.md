# Guía de uso del portal

El portal tiene **dos áreas** en la misma URL. El encabezado indica en cuál estás (etiqueta junto al logo). Si tu cuenta pertenece a ambas, aparece el selector **Portal cliente / Consola partner**.

| Área | Quién la usa | Ruta |
|---|---|---|
| **Portal de autoservicio** | Usuarios de cada cliente (su tenant de Entra) | `/portal` |
| **Consola del partner** | Equipo del partner (PlatformAdmin, Operator, Finance) | `/portal/admin` |

Un cliente nunca ve la consola. Un miembro del partner sin cliente asignado no ve el portal de autoservicio.

## Portal de autoservicio (cliente)

Pestañas: **Inicio · Marketplace · Mis suscripciones · Pedidos · Facturación**, más el **Carrito** arriba a la derecha.

- **Marketplace**: tarjetas de producto con precio en USD, filtros por categoría y tipo, búsqueda y orden. Eliges cantidad con − / + y pulsas **Agregar**.
- **Mis suscripciones**: cada suscripción muestra sus licencias. Con − / + eliges la nueva cantidad y pulsas **Subir a N** o **Bajar a N**. **Cancelar** solo aparece dentro de la ventana de Microsoft (normalmente 7 días después de la compra o renovación). Fuera de ella solo se puede subir.
- **Carrito**: un borrador de pedido. Quita líneas y pulsa **Enviar pedido**.
- **Pedidos**: estado de cada pedido. El **Administrador** del cliente aprueba los pedidos enviados por un **Usuario**.
- **Facturación**: estados de cuenta mensuales emitidos por el partner.

Flujo de una compra: carrito → envío → aprobación del administrador del cliente (si lo envió un Usuario) → revisión del partner → aprovisionamiento en Microsoft.

## Consola del partner

Menú lateral: **Resumen · Aprobaciones · Clientes y accesos · Catálogo y precios · Partner Center · Facturación** (cada rol ve solo lo suyo).

### Catálogo y precios

1. La primera vez, pulsa **Crear categorías recomendadas**: familias de planes (Business, Enterprise, Frontline, Office 365, Apps Only, Education, Nonprofit, Government, Azure) y grupos de add-ons (Seguridad, Cumplimiento, Comunicaciones, IA, Dispositivos).
2. **Construir el catálogo desde la lista de precios** (recomendado): en Partner Center ve a *Pricing → Price lists → NCE*, marca *License-based services* y pulsa *Download*. Sube el .zip o .csv en la consola. La plataforma propone las licencias más vendidas (Business, E3/E5, F1/F3, Office 365, Apps, Exchange, Teams, Copilot, Defender, Entra, Intune, Power BI, Visio, Project) con tu **costo real** y el **precio ERP** de Microsoft. Eliges precio ERP o costo + margen y se crean como borradores. Con **Actualizar costos del catálogo** se reprecian los productos existentes cuando subes una lista nueva. La API de precios de Microsoft no admite autenticación solo de aplicación, por eso el archivo se sube a mano.
3. Alternativa: **+ Agregar producto desde Partner Center**: buscas el producto sincronizado, eliges la oferta, indicas costo y margen. Se crea como borrador.
3. **Editar** abre un panel con vista previa en vivo de la tarjeta que verá el cliente:
   - nombre visible, categoría, etiqueta ("Más vendido"), "Ideal para", características (una por línea) y **Destacar en “Más populares”**;
   - precio: costo + **margen** o **precio fijo**, con la ganancia y el margen real calculados al instante;
   - publicación: **todos los clientes** o **clientes seleccionados**;
   - **precios especiales por cliente** (margen o precio fijo solo para ese cliente).
4. **Publicar / Despublicar** desde la tarjeta.

El marketplace del cliente muestra los destacados arriba, luego **Planes** con pestañas por familia y al final **Add-ons**.

Guía de prueba de punta a punta (también en la portada de la consola):

1. **Partner Center**: sincroniza clientes, suscripciones y productos (solo lectura).
2. **Catálogo y precios**: publica productos y define margen.
3. **Clientes y accesos**: vincula usuarios del tenant del cliente como Administrador o Usuario, o aprueba solicitudes.
4. **Portal cliente**: compra o cambia licencias y envía el pedido.
5. **Aprobaciones**: revisa, simula (DryRun) y aprovisiona. Las escrituras reales (Live) solo se permiten para los tenants de la lista permitida.
6. **Facturación**: importa la conciliación de Microsoft, genera y aprueba estados de cuenta.
