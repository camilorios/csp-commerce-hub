# Plan del cliente = Hub + etiquetas de Partner Center (PLAN-TAGS-01)

Decisión de Alber (18/11/2026): el plan de servicios administrados de un cliente es el del Hub (inscripciones de
MANAGED-02, `managed_plan_enrollments`) **más** las etiquetas (tags) del cliente en Partner Center, en ambos sentidos.

## Formato de la etiqueta

Único formato aceptado: **`<Tecnología> = <Plan>`**

| Tecnología | Plan |
|---|---|
| `M365` (Microsoft 365) | `Business`, `Enterprise`, `VIP` |
| `Azure` | `Business`, `Enterprise`, `VIP` |

Se toleran espacios y mayúsculas (`m365=enterprise`, `  Azure  =  VIP `). El Hub escribe y pide siempre la forma
canónica (`M365 = Enterprise`). **Cualquier otra etiqueta se ignora**, incluidas las `Plan-*` del POC portal-soporte
(`Plan-Enterprise`, `Plan-VIP`…): no crean ni terminan planes y nunca se tocan al escribir. Código: `PlanTagParser`
(`apps/api/Marketplace/PlanTags.cs`).

## Qué hace el Hub

| Caso | Qué pasa |
|---|---|
| **(a) Compra en autoservicio** | Cuando el plan administrado queda activo (aprovisionamiento en vivo), el Hub pone la etiqueta de ese nivel y quita la de otro nivel de la misma tecnología, conservando todas las demás. Si la escritura no está permitida (ver abajo), deja en la consola la tarea **«Asignar etiqueta «M365 = Enterprise» en Partner Center (y quitar «M365 = Business»)»**. |
| **(b) Etiqueta sin plan en el Hub** | La sincronización de clientes crea la inscripción con origen `PartnerCenterTag`, en `PendingConfirmation` y al porcentaje vigente del catálogo para ese plan. **No se cobra** hasta que el partner la confirma («Confirmar» en «Planes de servicios administrados»), igual que `LegacyPurchases=PendingConfirmation`; ni siquiera con `ChargeFrozenPercent` (eso solo aplica al backfill). Aviso en consola. |
| **(c) Etiqueta eliminada** | **Baja del plan con cobro hasta fin de mes (D1)** (decisión de Alber del 19/11/2026): si la etiqueta estuvo en el plan (`TagSeenAt`) y desaparece, la sincronización que lo detecta da de baja el plan (no queda solo como aviso): registra la baja (`EndedAt`) y fija `EndsAt` = último segundo del **mes en curso** (UTC). El mes en curso **se cobra completo**; desde el mes siguiente ya no hay cargo. No es una baja «inmediata» en el cobro: lo que es inmediato es el registro de la baja, no el corte del cargo. Esto es `ManagedServices:EndMode = EndOfCurrentMonth`, el valor por defecto y el confirmado; solo si se cambiara a `ChosenDate` la baja por etiqueta terminaría el mismo día de la detección (no hay una fecha elegida por el partner). Un plan sin confirmar termina sin cobro. Queda en `subscription_change_log` (`PlanTagRemoved`, `Detected`, con «se cobra hasta AAAA-MM-DD») y con aviso en consola. Un plan comprado cuya etiqueta todavía no se asignó **no** termina. |
| **Dos niveles en la misma tecnología** | Gana el mayor (VIP > Enterprise > Business) y la consola avisa; el aviso se cierra solo cuando queda una. |
| **Etiqueta ≠ plan confirmado** | El Hub no cambia un plan confirmado por una etiqueta: aviso «La etiqueta no coincide con el plan del Hub». Si el plan vino de una etiqueta y no está confirmado, sigue a la etiqueta (termina sin cobro y se crea el nuevo pendiente). |
| **El partner finaliza un plan en la consola** | Si su etiqueta sigue en el cliente: se quita (si se permite escribir) o tarea **«Quitar etiqueta … en Partner Center»**. Mientras esa tarea esté abierta, la sincronización no vuelve a crear el plan. |

Mientras haya una tarea «Asignar»/«Quitar» abierta de una tecnología, o una compra en curso (inscripción `Requested`),
la sincronización deja esa tecnología quieta. La tarea se cierra sola cuando la sincronización ve la etiqueta como
corresponde; el operador también puede marcarla hecha.

Las filas de etiquetas del registro de cambios (`PlanTagAdded`/`PlanTagRemoved`) no aparecen en el historial del cliente
(«Mis suscripciones»): son datos del partner. La tabla `plan_tag_tasks` solo la ven PlatformAdmin y PartnerOperator
(filtro de EF y RLS `cspch_rls_bypass()`).

## Lectura

Se leen en la **sincronización de clientes** existente (`PartnerCenterSyncService.SyncCustomersAsync`), propiedad
`tags` del recurso Customer, documentada en
[Customer resources](https://learn.microsoft.com/en-us/partner-center/developer/customer-resources) («Tags — List of
tags associated with the partner-customer relationship»). Si el listado no trae la propiedad para ningún cliente (como
vio portal-soporte en `Partner/PartnerCenterService.cs`), se lee cada cliente con `GET /v1/customers/{id}`
(`PartnerCenter:CustomerTagsReadParallelism`, 5 por defecto; 0 = no leer). Un cliente cuyas etiquetas no se pudieron
leer conserva el valor anterior y no se reconcilia nada a partir de un fallo. Se guardan en
`organizations.PartnerCenterTags` (una por línea) y solo se escribe (y audita) cuando cambian.

## Escritura: no hay API documentada → tarea manual

Revisado en Microsoft Learn el 18/11/2026:

- [Manage your customers with tags](https://learn.microsoft.com/en-us/partner-center/customers/manage-customers-with-tags)
  describe las etiquetas solo en la interfaz de Partner Center (rol Admin agent, hasta 150 etiquetas de 50 caracteres).
- [Customer resources](https://learn.microsoft.com/en-us/partner-center/developer/customer-resources) documenta `Tags`
  como propiedad del recurso.
- La referencia REST [Manage customer accounts](https://learn.microsoft.com/en-us/rest/api/partner-center/manage-customer-accounts)
  **no tiene ninguna operación que escriba etiquetas** (su «Update Customer» es `PATCH /v1/customers/{customer_id}/users/{user_id}`,
  es decir, usuarios).

Por eso **quedó la tarea manual**: el escritor por defecto (`UndocumentedCustomerTagWriter`) no envía nada y la consola
muestra «Asignar etiqueta X en Partner Center». La escritura queda preparada detrás de:

- `PartnerCenter:Writes:CustomerTags` (**apagado** por defecto), y además
- `ProvisioningWriteGuard.CheckCustomerTags`: modo `Live`, tenant en la allowlist efectiva (`PartnerCenter:Writes:TenantAllowlist` o portal activo con `AllowActiveSelfServicePortals`, PROV-AUTO-03), etiquetas
  actuales leídas, límites de Partner Center, y solo cambian etiquetas de plan de esa tecnología (todas las demás se
  conservan exactas).

Si Microsoft documenta una API, basta con registrar otro `ICustomerTagWriter`. El Hub no llama endpoints no documentados.

## Consola

`/portal/admin/organizations` → panel **«Etiquetas de plan en Partner Center»**: pendientes (o también resueltas),
con cliente, qué, tecnología, etiqueta, detalle y «Marcar hecha»/«Entendido».
API: `GET /api/v1/plan-tag-tasks[?open=false]`, `POST /api/v1/plan-tag-tasks/{id}/done` (`ManageOrganizations`).

## Datos

Migración `PlanTags01`: `organizations.PartnerCenterTags`, `organizations.PartnerCenterTagsChangedAt`,
`managed_plan_enrollments.TagSeenAt`, tabla `plan_tag_tasks` (índice único de pendientes por cliente y clave) con RLS
solo para el partner. Origen nuevo `PartnerCenterTag` y acciones nuevas `PlanTagAdded`/`PlanTagRemoved` (texto, sin
migración de datos).
