# Soporte: chat con asistente, casos L1 y conector ITSM (SUPPORT-01)

El portal de autoservicio tiene un chat flotante donde el cliente consulta sobre licenciamiento de Microsoft, la administración de su tenant de Microsoft 365 y sus servicios de Azure. Un asistente responde; lo que no resuelve se convierte en un caso para la primera línea del partner (L1), que contesta desde la consola en el mismo hilo y puede enviarlo a su herramienta ITSM para los niveles L2 y L3.

```mermaid
flowchart LR
    C[Cliente<br/>chat flotante] -->|mensaje| API
    API -->|historial| M[Claude en Microsoft Foundry<br/>+ búsqueda en Microsoft Learn]
    M -->|respuesta o escalate_to_support| API
    API -->|caso L1 + aviso| D[Consola · Soporte]
    D -->|respuesta en el mismo hilo| C
    D -->|escalar a L2 / L3| I[ITSM<br/>webhook o ServiceNow]
```

## Qué cubre el asistente

- **Licenciamiento**: planes de Microsoft 365, Office 365, EMS, Defender, Purview, Copilot, Power Platform, Dynamics 365, Power BI y Fabric; complementos, requisitos y reglas de NCE (plazos, ventana de 7 días, aumentos y reducciones).
- **Administración del tenant**: Exchange Online y Outlook, Teams, SharePoint y OneDrive, Entra ID (usuarios, MFA, acceso condicional), Intune, Defender, Purview (retención, etiquetas, DLP), Copilot, Power Platform, Dynamics 365, Power BI y Fabric.
- **Azure**: cómputo, redes, almacenamiento, bases de datos, identidad, seguridad, respaldo, monitoreo, costos y gobierno.

Responde en el idioma del cliente, con pasos numerados y la ruta exacta en el centro de administración. Cuando un detalle pudo cambiar lo consulta en la documentación oficial (búsqueda web limitada a `learn.microsoft.com`, `microsoft.com` y `azure.microsoft.com`) y cita la página.

Límites que el asistente respeta, fijados en las instrucciones del sistema ([`SupportAssistant.cs`](../../apps/api/Support/SupportAssistant.cs)):

- No entra al tenant ni ejecuta cambios: explica cómo hacerlos y advierte antes de un paso que borre datos, quite acceso o genere costo.
- No conoce los precios del partner: para comprar o ajustar licencias envía al Marketplace o a «Mis suscripciones».
- Nunca pide contraseñas, códigos de MFA ni secretos.
- Solo da soporte de Microsoft 365 y su ecosistema, de Azure, de su licenciamiento y del uso del portal. A cualquier otro tema responde que no puede atender ese tipo de consultas.
- Responde resumido (unas 120 palabras y 6 pasos como máximo) y amplía solo si el cliente lo pide.

### Cierre por inactividad y cuota de uso

- **Inactividad**: una conversación con el asistente sin mensajes durante `Assistant:IdleTimeout` (30 minutos) se cierra sola; el siguiente mensaje empieza una nueva y el chat lo avisa. Las conversaciones que ya atiende un agente no se cierran por tiempo: las termina su caso.
- **Cuota**: cada usuario recibe como máximo `Assistant:DailyAnswersPerUser` (30) respuestas del asistente en 24 horas y `Assistant:MonthlyAnswersPerUser` (300) en 30 días. Al llegar al límite no se llama al modelo: el chat lo indica y ofrece «Hablar con un agente». `0` quita el límite.

## Dónde corre el modelo: Microsoft Foundry

El asistente usa Claude desplegado en un recurso de **Microsoft Foundry** de la suscripción de Azure del partner (`Support:Assistant:Provider=Foundry`, el valor por defecto). El consumo se factura en Azure y la API llama al recurso con el SDK oficial (`Anthropic.Foundry`).

Puesta en marcha:

1. En el [portal de Foundry](https://ai.azure.com) crea (o usa) un recurso de Foundry en una región donde Claude esté disponible y, en el catálogo de modelos, despliega `claude-opus-5-5`. El primer despliegue pide aceptar los términos del modelo en Azure Marketplace.
2. Configura `Support:Assistant:FoundryResource` con el nombre del recurso y `Support:Assistant:Model` con el nombre del despliegue.
3. Elige la autenticación:
   - **Identidad administrada (recomendada, sin secretos)**: deja `ApiKey` vacío y asigna a la identidad de la API (`id-cspch-<env>-api`) el rol **Azure AI User** sobre el recurso:

     ```bash
     az role assignment create --assignee-object-id <principalId de la identidad> --assignee-principal-type ServicePrincipal --role "Azure AI User" --scope <id del recurso de Foundry>
     ```
   - **Clave del recurso**: guarda la clave en `Support:Assistant:ApiKey` (secreto).

Diferencias frente a la Claude API directa: la búsqueda web usa la versión básica de la herramienta (la única que aceptan los despliegues alojados en Azure) y no hay *fallback* del servidor ante rechazos; un rechazo del modelo termina en un mensaje que invita a hablar con un agente.

Para usar la Claude API directa: `Support:Assistant:Provider=Anthropic` y la clave de Anthropic en `Support:Assistant:ApiKey`.

## Cuándo se abre un caso

| Disparador | Qué pasa |
|------------|----------|
| El asistente llama a `escalate_to_support` (el cliente pide una persona, hace falta acceso al tenant, a Partner Center o un ticket con Microsoft, hay una caída o un incidente de seguridad, es un tema de cobros, o el problema sigue) | Caso con asunto, resumen de lo intentado, producto y severidad que propone el asistente |
| El cliente pulsa **Hablar con un agente** | Caso con el primer mensaje como asunto |
| No hay asistente configurado | Cada conversación abre un caso con el primer mensaje |

El caso recibe un número `SUP-AAMMDD-XXXXXX`, nace en **L1 / Nuevo** y la conversación pasa a manos del agente: desde ese momento el asistente ya no responde. El partner recibe la notificación `SupportCaseOpened` por los canales configurados ([NOTIFICATIONS.md](NOTIFICATIONS.md)).

## Consola del partner · Soporte

`/portal/admin/support` (roles `PlatformAdmin` y `PartnerOperator`):

- Vistas: abiertos, nivel 1, escalados, resueltos y todos.
- Detalle con solicitante, producto, severidad, resumen y la conversación completa (incluido lo que respondió el asistente).
- **Responder al cliente**: el mensaje aparece en el chat del cliente y el caso pasa a «Esperando al cliente»; cuando el cliente contesta vuelve a «En atención».
- **Nota interna**: visible solo para el equipo del partner. El cliente no la recibe por la API ni puede leerla en la base (filtro de EF y política RLS).
- **Tomar el caso**, **marcar resuelto**, **cerrar** y **reabrir**.
- **Escalar a L2 o L3**: pide el motivo (10 caracteres o más) y envía el caso al ITSM.

Estados: `New` → `InProgress` ⇄ `WaitingCustomer` → `Resolved` → `Closed`. Si el cliente escribe en un caso resuelto, se reabre. Cuando el cliente inicia una conversación nueva con un caso abierto, el caso queda resuelto con un aviso para los agentes.

## Conector ITSM (L2 y L3)

Al escalar, la API crea el ticket y guarda en el caso el sistema, el identificador y el enlace. Si la herramienta rechaza o no responde, el caso **no cambia** y el agente ve el error (HTTP 502) para reintentar. Sin conector configurado, el nivel queda registrado en el caso y el seguimiento es manual.

### Webhook (cualquier herramienta)

`Support:Itsm:Provider=Webhook` hace un `POST` JSON a `Support:Itsm:Url`. Sirve para Jira Service Management (regla de automatización con *incoming webhook*), Freshservice, Zendesk, ManageEngine o un flujo de Power Automate / Logic Apps.

```json
{
  "event": "support.case.escalated",
  "level": "L2",
  "note": "Requiere revisión de redes.",
  "escalatedBy": "Olga Operadora",
  "case": {
    "number": "SUP-261111-4F2A9C",
    "subject": "VPN de Azure caída",
    "summary": "El túnel S2S no levanta desde las 8:00.",
    "product": "Azure",
    "severity": "Critical",
    "organization": { "id": "…", "name": "Contoso", "tenantId": "…" },
    "requester": { "name": "Ana López", "email": "ana@contoso.com" }
  },
  "transcript": [
    { "role": "Customer", "author": "Ana López", "text": "Se cayó la VPN hacia Azure.", "at": "2026-11-11T15:02:11Z" },
    { "role": "InternalNote", "author": "Olga Operadora", "text": "El gateway reporta IKE mismatch.", "at": "2026-11-11T15:20:40Z" }
  ]
}
```

- **Autenticación**: cabecera opcional `AuthHeaderName` / `AuthHeaderValue` (por ejemplo `Authorization: Bearer …`).
- **Firma**: con `SigningSecret`, la cabecera `X-CSPCH-Signature: sha256=<hex>` lleva el HMAC-SHA256 del cuerpo. Verifícala en el receptor antes de crear el ticket.
- **Respuesta**: cualquier 2xx es éxito. El identificador se toma de `number`, `key`, `ticketId`, `ticket_id`, `id` o `sys_id` (en la raíz o dentro de `result`, `data`, `ticket` o `issue`) y el enlace de `url`, `ticketUrl`, `link` o `html_url` (solo `https`). Si la herramienta no devuelve enlace, se arma con `TicketUrlTemplate` (`{id}` se sustituye).

### ServiceNow

`Support:Itsm:Provider=ServiceNow` crea un incidente con `POST {Url}/api/now/table/incident` y autenticación básica de un usuario de integración con el rol `itil`. Envía `short_description`, `description` (resumen, cliente, solicitante y conversación), `urgency`, `impact`, `category`, `correlation_id` (número del caso) y, si se configuran, `assignment_group` para L2 (`L2AssignmentGroup`) o L3 (`L3AssignmentGroup`).

## Configuración

Todo lo externo está apagado hasta configurarlo. Los valores marcados como secreto van en Key Vault o como secreto del Container App, nunca en `appsettings`.

| Clave (`Support:…`) | Bicep / variable de `deploy-dev` | Por defecto | Para qué |
|---------------------|----------------------------------|-------------|----------|
| `Assistant:Provider` | `supportAssistantProvider` / `SUPPORT_ASSISTANT_PROVIDER` | `Foundry` | `Foundry` (Microsoft Foundry) o `Anthropic` (Claude API directa) |
| `Assistant:FoundryResource` | `supportAssistantFoundryResource` / `SUPPORT_ASSISTANT_FOUNDRY_RESOURCE` | vacío | Nombre del recurso de Foundry. Vacío: sin asistente, el chat abre casos |
| `Assistant:ApiKey` 🔒 | `supportAssistantApiKey` / secreto `SUPPORT_ASSISTANT_API_KEY` | vacío | Foundry: clave del recurso (vacía = identidad administrada). Anthropic: clave de la Claude API |
| `Assistant:Model` | `supportAssistantModel` / `SUPPORT_ASSISTANT_MODEL` | `claude-opus-5-5` | Nombre del despliegue en Foundry (o ID del modelo con Anthropic) |
| `Assistant:Effort` | — | `medium` | Profundidad de razonamiento (`low` a `max`) |
| `Assistant:WebSearch` | — | `true` | Consulta de documentación de Microsoft (se cobra por búsqueda) |
| `Assistant:IncludeSubscriptions` | `supportAssistantIncludeSubscriptions` / `SUPPORT_ASSISTANT_INCLUDE_SUBSCRIPTIONS` | `false` | Envía al modelo las suscripciones activas del cliente (producto y cantidad) |
| `Itsm:Enabled`, `Itsm:Url` | `supportItsmUrl` / `SUPPORT_ITSM_URL` | apagado | URL del webhook o instancia de ServiceNow (`https`) |
| `Itsm:Provider` | `supportItsmProvider` / `SUPPORT_ITSM_PROVIDER` | `Webhook` | `Webhook` o `ServiceNow` |
| `Itsm:DisplayName` | `supportItsmDisplayName` / `SUPPORT_ITSM_DISPLAY_NAME` | — | Nombre que ve el agente |
| `Itsm:AuthHeaderName`, `Itsm:AuthHeaderValue` 🔒 | `supportItsmAuthHeaderName`, `supportItsmAuthHeaderValue` / `SUPPORT_ITSM_AUTH_HEADER_NAME`, secreto `SUPPORT_ITSM_AUTH_HEADER_VALUE` | — | Autenticación del webhook |
| `Itsm:SigningSecret` 🔒 | `supportItsmSigningSecret` / secreto `SUPPORT_ITSM_SIGNING_SECRET` | — | Firma HMAC del cuerpo |
| `Itsm:Username`, `Itsm:Password` 🔒 | `supportItsmUsername`, `supportItsmPassword` / `SUPPORT_ITSM_USERNAME`, secreto `SUPPORT_ITSM_PASSWORD` | — | Usuario de integración de ServiceNow |
| `Itsm:TicketUrlTemplate` | `supportItsmTicketUrlTemplate` / `SUPPORT_ITSM_TICKET_URL_TEMPLATE` | — | Enlace al ticket cuando la herramienta no lo devuelve |
| `Assistant:IdleTimeout` | — | `00:30:00` | Inactividad tras la cual se cierra una conversación con el asistente |
| `Assistant:DailyAnswersPerUser` | — | `30` | Respuestas del asistente por usuario en 24 horas (`0` = sin límite) |
| `Assistant:MonthlyAnswersPerUser` | — | `300` | Respuestas del asistente por usuario en 30 días (`0` = sin límite) |
| `RateLimiting:SupportChatPerHour` | — | `60` | Mensajes por usuario y hora |

La consola muestra si el asistente y el ITSM están activos (`GET /api/v1/support/settings`, sin secretos).

## Datos y privacidad

- **Qué recibe el modelo (Claude, a través de Microsoft Foundry)**: las instrucciones del sistema y el texto de la conversación. No se envían el nombre del usuario, su correo, el nombre de la organización ni el identificador del tenant. Las suscripciones del cliente solo se envían con `IncludeSubscriptions=true`.
- **Aviso al cliente**: el chat indica que las respuestas las genera una IA y pide no compartir contraseñas.
- **Aislamiento**: una conversación es de quien la abrió. Ni otro miembro de la misma organización la ve. Tres barreras: filtros globales de EF, políticas RLS de PostgreSQL (`support_conversations`, `support_cases`, `support_messages`; las notas internas quedan excluidas para todo el que no sea del partner) y autorización por rol en `/api/v1/support/*`.
- **Costo**: cada mensaje del cliente con asistente activo es una llamada al modelo; la cuota diaria y mensual por usuario, el límite por hora y el tope de búsquedas por respuesta (`WebSearchMaxUses`, 3) acotan el gasto.

## API

Cliente (miembros de la organización):

| Método | Ruta | Uso |
|--------|------|-----|
| `GET` | `/api/v1/organizations/{id}/support/conversation` | Conversación en curso del usuario |
| `POST` | `/api/v1/organizations/{id}/support/messages` | Envía un mensaje; responde el asistente o queda para el agente |
| `POST` | `/api/v1/organizations/{id}/support/escalate` | «Hablar con un agente» |
| `POST` | `/api/v1/organizations/{id}/support/close` | Termina la conversación |

Partner (`/api/v1/support`, lectura para el staff; escritura para `PlatformAdmin` y `PartnerOperator`): `GET /settings`, `GET /cases?open=&status=&level=`, `GET /cases/{id}`, `POST /cases/{id}/reply`, `/assign`, `/status` y `/escalate`.

## Pendiente

- Recibir del ITSM los cambios de estado del ticket (hoy el flujo es de salida).
- Avisar al cliente por correo cuando un agente responde (hoy lo ve en el chat, con indicador de respuesta nueva).
- Respuesta del asistente en *streaming*.
