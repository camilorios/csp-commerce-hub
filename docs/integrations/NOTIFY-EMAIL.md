# Avisos por correo de acciones de licencias (NOTIFY-EMAIL-01)

Cada acción de licencias que Partner Center aplica con éxito (**compra nueva, aumento, reducción y cancelación**) se notifica
por correo, **una sola vez**, a **todos los administradores globales del cliente**, para su trazabilidad. Vale para cualquier
origen: autoservicio con ejecución directa, aprobación del partner (aprovisionamiento manual desde la consola) y
aprovisionamiento automático tras la aprobación. El correo sale por **Azure Communication Services (ACS) Email** con la
identidad administrada de la API (sin cadenas de conexión ni claves).

Todo está **apagado por defecto** (`Notifications:Email:Enabled=false`, variable `NOTIFY_EMAIL_ENABLED` en los workflows).

## Diseño

```
ProvisioningService / PendingChangesReconciler / sincronización / reconciliación manual
        │  (Microsoft muestra el cambio aplicado)
        ▼
ChangeLog.AddAppliedAsync ── fila «Aplicado» (única por operación, CHANGELOG-APPLIED-01)
        │  mismo SaveChanges
        ▼
license_action_notifications (Pending, único por ProvisioningOperationId)
        │  LicenseActionNotificationWorker (cada Notifications:Worker:PollInterval)
        ▼
LicenseActionNotificationDispatcher ── destinatarios ── plantilla ── IEmailTransport (ACS) ── Sent / Skipped / Failed
```

- **Cuándo se dispara**: cuando el registro de cambios escribe la fila **«Aplicado»** de una operación de aprovisionamiento,
  es decir, cuando una lectura de Microsoft muestra el resultado (justo después del write, por el reconciliador de pendientes,
  por la sincronización periódica o por «Reconciliar» en la consola). Todas esas rutas pasan por `ChangeLog.AddAppliedAsync`,
  así que el gancho está en un único punto y no toca `ProvisioningGate` ni la lógica de escritura. Un 202 o una compra que
  Microsoft aún no lista **no** se notifica hasta que se confirma; una escritura que falla o queda «No confirmada» no se
  notifica.
- **Qué no se notifica**: simulaciones (DryRun), los servicios propios del partner (planes de servicios administrados: no se
  envía nada a Microsoft), cambios detectados por la sincronización que no hizo el portal (`Detected`) y cambios de estado.
- **Idempotencia**: la notificación se inserta en la **misma transacción** que la fila «Aplicado» y la tabla tiene un índice
  **único por `ProvisioningOperationId`**; además se comprueba antes de insertarla. Si dos procesos confirman a la vez, el
  índice único de la fila «Aplicado» (o el de la notificación) rechaza el segundo guardado. El envío reclama cada fila con una
  actualización condicional (`LockedUntilMs`), así que dos réplicas nunca envían la misma. Queda una ventana mínima conocida:
  si ACS aceptó el mensaje y el proceso cae antes de guardar `Sent`, el reintento lo reenvía (ACS no ofrece deduplicación
  documentada; por eso no se usa su `operationId`).
- **Reintentos**: los mismos parámetros que el outbox de BE-10 (`Notifications:Worker`): backoff exponencial desde
  `BaseRetryDelay` (30 s) hasta `MaxRetryDelay` (1 h) y, tras `MaxAttempts` (8), queda `Failed` con `send-failed`. El envío
  corre en su propio worker y solo escribe sus filas: **un fallo del correo nunca bloquea ni deshace el aprovisionamiento** (y
  cualquier error al encolar se ignora: el registro de cambios y el write mandan).
- **Bandera apagada**: la fila se crea igual (trazabilidad en la consola) y el worker la marca `Skipped` con
  `email-disabled` sin llamar a ACS. Al encender la bandera no se envían avisos viejos.

### Destinatarios: cómo se resuelven los administradores globales

Se reutiliza la misma fuente que el acceso al portal (ACCESS-AUTO-01) y la política `CustomerGlobalAdmin` de
LICENSE-INSIGHT fase 2: el rol **Administrador global** (`62e90394-69f5-4237-9190-012177145e10`) viene en la claim `wids` del
token del usuario del tenant del cliente, y `CustomerAccessService` lo deja en la membresía (`organization_memberships`:
`Role=CustomerAdmin`, `IsGlobalAdmin=true`, `Email` = el correo o UPN con el que inició sesión). El despachador toma todas las
membresías vivas de la organización con `IsGlobalAdmin=true`, rol `CustomerAdmin` y correo conocido, sin duplicados.

- **Sin permisos nuevos ni llamadas a Graph.**
- **Limitación**: un administrador global que **nunca inició sesión** en el portal no es conocido y no recibe el aviso. Si la
  organización no tiene ninguno, la notificación queda `Skipped` con `no-global-admins` y se registra en el log (no se envía
  nada a nadie más).
- **Alternativa futura (no implementada)**: leer los miembros del rol en el tenant del cliente con Microsoft Graph
  (`GET /directoryRoles(roleTemplateId='62e90394-69f5-4237-9190-012177145e10')/members` o
  `GET /roleManagement/directory/roleAssignments?$filter=roleDefinitionId eq '62e90394-…'`), app-only con la app multi-tenant
  del portal y la credencial federada que ya usa LICENSE-INSIGHT. Haría falta agregar el permiso de aplicación
  **`RoleManagement.Read.Directory`** (o `Directory.Read.All`) a la app del portal y que **cada cliente vuelva a dar
  consentimiento de administrador**. No se pidió ni se aplicó.

### Contenido

Español formal, marca del portal (`Branding:Name`, `Branding:PrimaryColor` y el cian de Tigo Business como acento), HTML y
texto plano con los mismos datos: acción, producto o plan, cantidad anterior y nueva (en una cancelación, «0 licencias
(suscripción cancelada)»), quién la hizo, origen, fecha y hora en la zona del portal (`Branding:TimeZone`, la misma que
`PORTAL_TIMEZONE`; por defecto `America/Guatemala`), número de orden y botón «Ver la orden en el portal»
(`Notifications:PortalBaseUrl` + `/portal/orders/{id}`). «Realizada por» muestra el nombre y la cuenta del usuario del
cliente; cuando actuó personal del partner o un proceso automático se muestra la marca («Tigo Business (su proveedor)»), nunca
el nombre de un operador. Sin precios, secretos ni IDs internos (solo el número de orden y su enlace). No se menciona
facturación. El HTML es UTF-8: solo se escapan los caracteres de marcado (`<`, `>`, `&`, comillas), así que tildes y
signos se leen igual que en el texto plano. Seguimiento de aperturas y clics desactivado (`UserEngagementTrackingDisabled`).

### Consola del partner

En el detalle de una orden aprovisionada, debajo del timeline, el personal del partner ve **«Avisos por correo a los
administradores globales»**: cada acción con su estado (**Enviada** a N administradores, **Falló** con el error, **Omitida** y
su motivo, o **Pendiente**/reintentando). API: `GET /api/v1/organizations/{organizationId}/orders/{orderId}/license-notifications`
(política `PartnerStaff`; los clientes reciben 403). Los envíos también quedan en el log (sin direcciones).

## Configuración

| Opción | Bicep / workflow | Defecto |
|---|---|---|
| `Notifications:Email:Enabled` | `notificationsEmailEnabled` / `vars.NOTIFY_EMAIL_ENABLED` | `false` |
| `Notifications:Email:Provider` (`Acs` o `Graph`) | `notificationsEmailProvider` | `Acs` |
| `Notifications:Email:Sender` | salida del dominio administrado (`DoNotReply@<guid>.azurecomm.net`) | vacío |
| `Notifications:Email:AcsEndpoint` | `https://<hostName>` del recurso de Communication Services | vacío |
| `Notifications:Email:RecipientAllowlist` (opcional, pruebas) | `notificationsEmailRecipientAllowlist` / `vars.NOTIFY_EMAIL_RECIPIENT_ALLOWLIST` (separado por comas; `@dominio` permite un dominio) | vacía = todos |
| Recursos ACS | `deployCommunicationServices` | `true` en dev, `false` en test/prod |

Con `Enabled=true` y `Provider=Acs`, la API no arranca sin `Sender` y un `AcsEndpoint` https. En Bicep el correo solo se
enciende de verdad si `deployCommunicationServices` también es `true` (si no, quedaría sin remitente). Con `Provider=Graph`
se usa el buzón y el permiso Mail.Send de BE-10 (y esos eventos de BE-10 también se envían por correo, como antes). Con `Acs`,
los eventos de BE-10 (pedidos, estados de cuenta, soporte) **siguen solo en log y Teams**: este cambio no empieza a enviar
esos correos.

### Infraestructura (`infra/main.bicep`, detrás de `deployCommunicationServices`)

- `Microsoft.Communication/emailServices` `ecs-cspch-<env>` (global, `communicationServicesDataLocation`, por defecto
  `United States`).
- Dominio **administrado por Azure** `AzureManagedDomain` (`domainManagement: AzureManaged`, sin DNS que gestionar,
  seguimiento desactivado) y el remitente `DoNotReply` (Azure lo crea con el dominio; la plantilla fija su nombre visible con
  la marca del portal).
- `Microsoft.Communication/communicationServices` `acs-cspch-<env>-<sufijo>` con el dominio vinculado (`linkedDomains`).
- Rol **Communication and Email Service Owner** (`09976791-48a7-449e-bb21-39d1a415f350`) para la identidad `id-cspch-<env>-api`
  **solo sobre el recurso de Communication Services**. Es el rol integrado que Microsoft documenta para enviar con Microsoft
  Entra ID ([Learn: autenticación SMTP con Entra](https://learn.microsoft.com/en-us/azure/communication-services/quickstarts/email/send-email-smtp/smtp-authentication));
  la misma página describe un rol personalizado más estrecho (`Microsoft.Communication/CommunicationServices/Read`,
  `…/CommunicationServices/Write` y `Microsoft.Communication/EmailServices/write`) si se quiere reducir más.
- Salidas `communicationServicesEndpoint` y `notificationsEmailSender`.
- La API usa `DefaultAzureCredential` (en Azure, la identidad administrada de `AZURE_CLIENT_ID`) y el SDK
  `Azure.Communication.Email` 1.1.0.

## Pasos para encender (decide Alber)

1. Desplegar dev (el `what-if` muestra el bloque ACS: Email Communication Service, dominio, remitente, Communication Service y
   la asignación de rol). La asignación de rol requiere que el principal del workflow pueda asignar roles en el grupo de
   recursos (ya lo hace para AcrPull y Key Vault).
2. Para probar sin molestar a clientes reales: definir la variable del repositorio `NOTIFY_EMAIL_RECIPIENT_ALLOWLIST`
   (p. ej. `alber@…` o `@tigo.com.gt`) y luego `NOTIFY_EMAIL_ENABLED=true`, y volver a desplegar.
3. Hacer un cambio de licencias en un cliente de la allowlist de escritura y revisar en la consola el estado del aviso.
4. Para todos los clientes: borrar la allowlist de destinatarios.
5. Prod: además de `NOTIFY_EMAIL_ENABLED=true`, pasar `deployCommunicationServices=true` en los despliegues de prod (por defecto
   está apagado allí). Para producción conviene un **dominio propio verificado** (el administrado por Azure tiene límites de
   envío bajos y no es configurable); se agrega al mismo Email Communication Service y se cambia el remitente.

## Costos aproximados

Precios de ACS Email (pago por uso, [Learn: Email pricing](https://learn.microsoft.com/en-us/azure/communication-services/concepts/email-pricing),
consultado el 30/11/2026; la página aclara que son ilustrativos): **US$ 0,00025 por correo** enviado y **US$ 0,00012 por MB**
transferido. Cada aviso pesa unos 10 KB y va a 1–3 administradores: 1 000 acciones al mes ≈ 1 000–3 000 correos ≈
**US$ 0,25–0,75 al mes** más menos de un centavo de transferencia. Los recursos de Communication Services y Email no tienen
costo fijo.

## Pruebas

`NotifyEmailTests` (con `FakeEmailTransport`, registrado en todos los hosts de prueba: ninguna prueba llama a ACS): un envío por
acción (compra confirmada por el reconciliador, aumento aprobado por el partner con aprovisionamiento automático, reducción y
cancelación por autoservicio directo), segunda confirmación de la misma operación sin segunda fila ni segundo correo, índice
único en la base, varios administradores (sin duplicados, nunca un administrador sin el rol ni un usuario), sin
administradores (`Skipped`), bandera apagada (`Skipped`, ninguna llamada), allowlist, fallo con backoff hasta `Failed` sin
tocar la operación ni la orden, fallo y luego éxito (un solo correo), endpoint solo para el partner y plantilla (español
formal, codificación HTML, zona horaria, sin nombres de operadores ni «factura»). Vitest de `LicenseNotifications`.
