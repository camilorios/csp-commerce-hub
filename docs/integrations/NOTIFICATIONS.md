# Notificaciones (Diagnóstico BE-10)

Sin avisos, el flujo de aprobación se queda parado: nadie sabe que hay un pedido esperando. La API publica eventos de dominio y los entrega por correo y por Teams.

## Cómo funciona

1. **Eventos de dominio.** `AppDbContext.SaveChanges` detecta los cambios relevantes y escribe una fila en `outbox_messages` **en la misma transacción** (si el cambio falla, no hay aviso; si se guarda, el aviso no se pierde):

   | Evento | Cuándo | Para quién |
   |---|---|---|
   | `OrderNeedsCustomerApproval` | un usuario envía un pedido | administradores de la organización (menos quien lo envió) |
   | `OrderSubmitted` | un pedido llega a revisión del partner | buzones del partner y canal de Teams |
   | `OrderApproved` | el partner aprueba | administradores y quien envió el pedido |
   | `OrderRejected` | un administrador o el partner rechaza (con el motivo) | administradores y quien envió el pedido |
   | `OrderProvisioningFinished` | termina el aprovisionamiento | éxito: cliente; error: partner y Teams |
   | `StatementIssued` | se emite un estado de cuenta | administradores de la organización |
   | `SupportCaseOpened` | el chat de soporte abre un caso que el asistente no resolvió ([SUPPORT-01](SUPPORT.md)) | partner |
   | `SupportCaseUpdated` | un agente responde al cliente (no las notas internas), o el caso se marca resuelto o se escala a L2/L3 ([SUPPORT-02](SUPPORT.md#aviso-al-cliente-support-02)) | solo quien abrió el caso; como máximo un aviso por caso cada `Support:CustomerNotices:MinInterval` (15 min) |

2. **Entrega.** `NotificationOutboxWorker` revisa el outbox cada `Notifications:Worker:PollInterval` (15 s). Cada mensaje se reclama con una actualización condicional (`LockedUntilMs`), así que dos réplicas nunca lo envían a la vez. Si un canal falla, el mensaje se reintenta con backoff exponencial (`BaseRetryDelay` 30 s, duplicando hasta `MaxRetryDelay` 1 h) y queda en `Failed` tras `MaxAttempts` (8), con el error en `LastError`. Los canales que ya entregaron (`CompletedChannels`) no se repiten en los reintentos.
3. **Plantillas** en español (`NotificationTemplates`), con enlaces al portal si `Notifications:PortalBaseUrl` está definido (Bicep lo fija a la URL del portal).

## Destinatarios

- **Partner:** `Notifications:PartnerRecipients` (Bicep: `notificationsPartnerRecipients`, separados por comas).
- **Casos de soporte (`SupportCaseUpdated`):** solo el cliente que abrió el caso, con el correo de su membresía (o, si no lo hay, el que quedó en el caso). Las conversaciones de soporte son personales: no se avisa a los administradores de la organización. El aviso no incluye el texto del agente ni notas internas; el evento lo encola el endpoint de la consola (no el *change tracker*) para poder limitarlo a uno por caso cada 15 minutos (`Support:CustomerNotices`). Con el correo apagado queda solo en el log.
- **Clientes:** el correo con el que cada miembro inicia sesión (claim `email` o `preferred_username`), que `GET /api/v1/me` guarda en `OrganizationMembership.Email`; al aprobar una solicitud de acceso se copia su UPN. Un miembro sin dirección conocida no recibe correo.

## Canales

| Canal | Configuración | Por defecto |
|---|---|---|
| Log (`LogNotificationSender`) | `Notifications:Log:Enabled` | activado; registra el asunto y el número de destinatarios, sin direcciones |
| Correo (`GraphMailSender`) | `Notifications:Email:Enabled` con `Notifications:Email:Provider=Graph`, `SenderUserId` (Bicep: `notificationsEmailEnabled`, `notificationsEmailProvider=Graph`, `notificationsEmailSender`) | **desactivado** |
| Correo de acciones de licencias (NOTIFY-EMAIL-01) | `Notifications:Email:Enabled` con `Provider=Acs` (por defecto): Azure Communication Services, a los administradores globales del cliente. Ver [NOTIFY-EMAIL.md](NOTIFY-EMAIL.md) | **desactivado** |
| Teams (`TeamsWebhookSender`) | `Notifications:Teams:Enabled`, `WebhookUrl` (Bicep: `notificationsTeamsWebhookUrl`, `@secure`, como secreto de la Container App) | **desactivado**; solo eventos del partner |

### Activar el correo
1. Conceder a la app de la API el permiso de aplicación **Mail.Send** de Microsoft Graph (consentimiento de administrador).
2. Limitarlo al buzón remitente con una *application access policy* de Exchange Online (`New-ApplicationAccessPolicy -AccessRight RestrictAccess -AppId <app> -PolicyScopeGroupId <grupo-con-el-buzón>`), para que la app no pueda enviar como cualquier usuario.
3. Desplegar con `notificationsEmailEnabled=true`, `notificationsEmailProvider=Graph` y `notificationsEmailSender=notificaciones@<dominio>`.

Desde NOTIFY-EMAIL-01 el proveedor por defecto es `Acs`: con él estos eventos siguen solo en log y Teams, y el correo lleva los
avisos de acciones de licencias ([NOTIFY-EMAIL.md](NOTIFY-EMAIL.md)).

### Activar Teams
Crear en el canal un flujo de Workflows «Publicar en un canal cuando se reciba una solicitud de webhook» y pasar la URL como `notificationsTeamsWebhookUrl`. La URL es una credencial: no se registra en logs ni aparece en los errores.

## Operación
- Mensajes pendientes o fallidos: `SELECT "Type", "Status", "Attempts", "LastError" FROM outbox_messages WHERE "Status" <> 'Sent' ORDER BY "OccurredAtMs";`
- Reintentar uno parado: `UPDATE outbox_messages SET "Status" = 'Pending', "Attempts" = 0, "NextAttemptAtMs" = 0 WHERE "Id" = '…';`
- La tabla tiene RLS: solo el worker (sistema) y el partner la leen.
