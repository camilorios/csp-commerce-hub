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
- **Servicios administrados** (en el Marketplace): planes **Business**, **Enterprise** y **VIP**, independientes por línea de servicio. **Microsoft 365** es la administración de tu tenant de licenciamiento y **Microsoft Azure**, la de tus servicios de nube de Azure. No tienen precio fijo: cuestan el **10 %, 15 % o 25 % de tu estado de cuenta mensual** de esa línea (lo facturado de Microsoft 365 y licencias, o lo facturado de Azure, antes de impuestos). Frecuencia de cobro: mensual. Puedes tener uno de Microsoft 365, uno de Azure o ambos, pero solo uno por línea: para cambiar de plan pide a tu proveedor que finalice el actual; en cuanto lo finaliza puedes pedir el nuevo. En el carrito y en el pedido verás el porcentaje; el monto aparece en tu estado de cuenta, en la sección **Servicios administrados**. El porcentaje queda fijo desde que agregas el plan al carrito: si tu proveedor lo cambia antes de que envíes el pedido, el portal te avisa, actualiza el carrito y te pide confirmar enviándolo de nuevo.
- **Mis suscripciones**: cada suscripción muestra sus licencias. Con − / + eliges la nueva cantidad y pulsas **Subir a N** o **Bajar a N**. **Cancelar** solo aparece dentro de la ventana de Microsoft (normalmente 7 días después de la compra o renovación). Fuera de ella solo se puede subir.
- **Carrito**: un borrador de pedido. Quita líneas y pulsa **Enviar pedido**.
- **Pedidos**: estado de cada pedido. El **Administrador** del cliente aprueba los pedidos enviados por un **Usuario**.
- **Facturación**: estados de cuenta mensuales emitidos por el partner.

Flujo de una compra: carrito → envío → aprobación del administrador del cliente (si lo envió un Usuario) → revisión del partner → aprovisionamiento en Microsoft.

### Chat de soporte

En todas las pantallas del autoservicio hay un botón **Soporte** abajo a la derecha. Escribe tu consulta sobre licencias, la administración de tu tenant de Microsoft 365 o tus servicios de Azure y el asistente responde con los pasos y, cuando aplica, el enlace a la documentación de Microsoft. Las respuestas las genera una IA: revisa los pasos antes de aplicar cambios y no escribas contraseñas. El asistente solo atiende temas de Microsoft 365 y Azure, tiene un límite diario de consultas por usuario, y una conversación sin actividad durante 30 minutos se cierra sola.

Si el asistente no lo resuelve, o prefieres a una persona, usa **Hablar con un agente**: se abre un caso con número `SUP-…` y el equipo de soporte te responde en ese mismo chat. El botón muestra un punto cuando hay una respuesta nueva. Con el ícono de reinicio empiezas una conversación nueva (un caso abierto se marca como resuelto).

## Consola del partner

### Soporte

En **Soporte** están los casos que el chat no resolvió. Abre un caso para ver el resumen y la conversación, responde al cliente (lo lee en su chat) o deja una **nota interna** que solo ve tu equipo. Usa **Tomar el caso** para asignártelo, **Escalar a L2 o L3** para enviarlo a la herramienta de tickets con el motivo, y **Marcar resuelto** al terminar. Las insignias de la parte superior indican si el asistente y el conector ITSM están configurados.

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
5. **Servicios administrados**: **Crear servicios administrados** crea la categoría y seis planes en borrador, Business (10 %), Enterprise (15 %) y VIP (25 %) del estado de cuenta mensual, para Microsoft 365 y para Microsoft Azure. Al editarlos eliges **% del estado de cuenta**, la línea de servicio y el porcentaje (o **Por usuario** para un servicio propio con precio fijo). Un plan por porcentaje no admite precios especiales por cliente. Al generar los estados de cuenta, cada plan activo del cliente agrega una línea con el porcentaje de lo facturado en esa línea de servicio, siempre con el porcentaje con que lo compró (editar el catálogo no cambia lo que pagan los clientes que ya lo tienen).
6. **Planes de cada cliente** (Organizaciones → elige el cliente): la lista «Planes de servicios administrados» muestra cada plan con su porcentaje, estado y vigencia.
   - **Finalizar**: deja de cobrarse al fin del mes en curso (configurable) y la línea queda libre para que el cliente pida otro plan, que se cobra desde el periodo siguiente.
   - **Confirmar**: los planes comprados antes de este cambio aparecen como «Pendiente de confirmar» y **no se cobran** hasta que los confirmes; desde entonces se cobran desde el mes en curso, con el porcentaje que se les fijó (nunca meses anteriores). Si no corresponde cobrarlos, usa **Finalizar**.

El marketplace del cliente muestra los destacados arriba, luego **Planes** con pestañas por familia y al final **Add-ons**.

Guía de prueba de punta a punta (también en la portada de la consola):

1. **Partner Center**: sincroniza clientes, suscripciones y productos (solo lectura).
2. **Catálogo y precios**: publica productos y define margen.
3. **Clientes y accesos**: el acceso de los clientes es automático (entran los Administradores globales de su tenant; con PIM, con el rol activado al iniciar sesión). «Ver miembros» muestra, en solo lectura, quién entró, su última sesión y si sigue siendo Administrador global.
4. **Portal cliente**: compra o cambia licencias y envía el pedido.
5. **Aprobaciones**: revisa, simula (DryRun) y aprovisiona. Las escrituras reales (Live) solo se permiten para los tenants de la lista permitida.
6. **Facturación**: importa la conciliación de Microsoft, genera y aprueba estados de cuenta.
