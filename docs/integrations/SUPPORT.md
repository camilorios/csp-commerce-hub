# Soporte: chat con asistente, casos L1 y conector ITSM (SUPPORT-01, SUPPORT-02)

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
- Responde resumido (unas 80 palabras y 5 pasos como máximo, sin introducciones ni cierres de cortesía): primero la respuesta directa en 1 o 2 frases y luego los pasos; amplía solo si el cliente lo pide.
- Siempre que puede termina con 1 o 2 líneas «Más información: <URL>» de Microsoft, solo con URLs que trajo la búsqueda web o raíces conocidas de Microsoft Learn y de los portales; nunca de terceros. Además, la API agrega hasta 2 páginas que la búsqueda web citó o devolvió (de los dominios `WebSearchDomains`, solo `https`) si la respuesta no las enlaza ya (`ClaudeSupportAssistant.WithSources`).

### Cómo se ve la respuesta (SUPPORT-02)

El chat no interpreta HTML ni Markdown del modelo: un analizador propio (`apps/web/components/support/messageFormat.ts`) convierte el texto en elementos de React. Párrafos separados, listas numeradas y con guiones como listas reales, cada comando en su propia línea como código (monoespaciado, fondo suave, botón «Copiar comando»; detecta cmdlets de PowerShell `Verbo-Nombre`, `az`, líneas entre comillas invertidas y bloques ```` ``` ````) y solo las URL `https` como enlaces (`target="_blank" rel="noopener noreferrer"`). Las líneas «Más información» salen del cuerpo y, con los demás enlaces, se listan al final en el bloque **Documentación oficial** con el título de la página (derivado de la ruta) y el dominio. `javascript:`, `http:` y cualquier etiqueta se muestran como texto.

### Cierre por inactividad y cuota de uso

- **Inactividad**: una conversación con el asistente sin mensajes durante `Assistant:IdleTimeout` (30 minutos) se cierra sola; el siguiente mensaje empieza una nueva y el chat lo avisa. Las conversaciones que ya atiende un agente no se cierran por tiempo: las termina su caso.
- **Cuota**: cada usuario recibe como máximo `Assistant:DailyAnswersPerUser` (30) respuestas del asistente en 24 horas y `Assistant:MonthlyAnswersPerUser` (300) en 30 días. Al llegar al límite no se llama al modelo: el chat lo indica y ofrece «Hablar con un agente». `0` quita el límite.

### Tecnología, sugerencias, plan y tope por sesión (SUPPORT-05)

Decisión S3 de Alber (18/11/2026). El proveedor, la conexión (Foundry con identidad administrada) y el modelo no cambian.

- **Selector al inicio**: el chat vacío pregunta «¿Sobre qué tecnología es tu consulta?» (Microsoft 365 / Microsoft Azure) y muestra preguntas sugeridas de esa tecnología; «Cambiar» vuelve al selector. La tecnología viaja con el mensaje (`technology` en `POST …/support/messages`) y queda en la conversación (`support_conversations.Technology`, migración `SupportAssistantPlans01`). Si el cliente escribe sin elegir, se acepta igual.
- **Tope por sesión según el plan** (una sesión = una conversación): `Support:Assistant:SessionAnswers` por plan de servicios administrados del cliente **en la tecnología de la conversación** (MANAGED-01; antes de elegir, el mayor de sus dos planes):

  | Plan | `SessionAnswers:…` | Por defecto |
  |------|--------------------|-------------|
  | Sin plan | `NoPlan` | 5 |
  | Business | `Business` | 5 |
  | Enterprise | `Enterprise` | 15 |
  | VIP | `VIP` | 0 (sin tope de sesión) |

  `DailyAnswersPerUser` (30) y `MonthlyAnswersPerUser` (300) se mantienen y aplican a todos. Al llegar a cualquiera de los topes no se llama al modelo: el chat lo explica, desactiva la caja de texto y ofrece **«Hablar con un agente»**, que abre el caso L1 con la conversación (lo mismo que `escalate_to_support`). Una conversación nueva vuelve a contar desde cero. Dos envíos exactamente simultáneos pueden pasar el tope por uno (la cuenta se hace antes de llamar al modelo).
- **Contador**: el chat muestra «Te quedan N respuestas del asistente», el menor entre el tope de sesión, el diario y el mensual. La API lo devuelve en `usage` de la conversación (`plan`, `sessionLimit`, `sessionUsed`, `remaining`, `limitReached` = `Session`/`Daily`/`Monthly`).
- **Plan y matriz en las instrucciones del sistema**: después de las instrucciones fijas (que quedan en caché), el modelo recibe un bloque con el plan del cliente en Microsoft 365 y en Azure, la tecnología elegida y, si tiene plan en esa tecnología, cada actividad de la matriz ([PLANS.md](PLANS.md)) con «incluida, L1/L2/L3» o «no incluida». Las instrucciones le piden: si la tarea está incluida, decir el nivel y ofrecer abrir el caso; si no está incluida o no hay plan, decirlo y **redirigir al equipo comercial** («Servicios administrados» en el Marketplace); las explicaciones de cómo hacerlo uno mismo no dependen del plan; nunca inventar actividades; si la matriz de esa tecnología no está publicada (Azure hoy), decirlo y ofrecer un agente. No se envía ningún dato de personas ni de la organización, solo el nivel del plan.

## Dónde corre el modelo: Microsoft Foundry

El asistente usa Claude desplegado en un recurso de **Microsoft Foundry** de la suscripción de Azure del partner (`Support:Assistant:Provider=Foundry`, el valor por defecto). El consumo se factura en Azure y la API llama al recurso con el SDK oficial (`Anthropic.Foundry`).

Puesta en marcha:

1. En el [portal de Foundry](https://ai.azure.com) crea (o usa) un recurso de Foundry en una región donde Claude esté disponible y, en el catálogo de modelos, despliega `claude-opus-5-5`. El primer despliegue pide aceptar los términos del modelo en Azure Marketplace.
2. Configura `Support:Assistant:FoundryResource` con el nombre del recurso y `Support:Assistant:Model` con el nombre del despliegue.
3. Elige la autenticación:
   - **Identidad administrada (recomendada, sin secretos)**: deja `ApiKey` vacío. La identidad de la API (`id-cspch-<env>-api`) necesita el rol **Foundry User** (antes llamado *Azure AI User*; ID `53ca6127-db72-4b80-b1b0-d745d6d5456d`) sobre el recurso.
     - **Recurso en el mismo grupo de recursos y suscripción que el despliegue**: pasa su ID completo en `supportAssistantFoundryResourceId` (variable `SUPPORT_ASSISTANT_FOUNDRY_RESOURCE_ID` de `deploy-dev`) y el Bicep crea la asignación (`supportAssistantFoundryRoleAssigned=true` en las salidas). Usa los permisos que el despliegue ya tiene para asignar roles en ese grupo (los mismos de AcrPull y Key Vault); no se cambió la identidad ni los permisos del pipeline. Si esa identidad tiene una condición que solo le deja asignar ciertos roles, el despliegue falla en este paso: entonces deja el parámetro vacío y asigna el rol a mano.
     - **Recurso en otro grupo de recursos o suscripción**: el Bicep no asigna nada (no amplía el alcance de la identidad de despliegue). Un administrador con permiso para asignar roles sobre el recurso ejecuta:

       ```bash
       principalId=$(az identity show -g <grupo-de-recursos-de-la-app> -n id-cspch-<env>-api --query principalId -o tsv)
       az role assignment create \
         --assignee-object-id "$principalId" --assignee-principal-type ServicePrincipal \
         --role 53ca6127-db72-4b80-b1b0-d745d6d5456d \
         --scope /subscriptions/<suscripción>/resourceGroups/<grupo-del-recurso>/providers/Microsoft.CognitiveServices/accounts/<recurso-de-foundry>
       ```

       El `principalId` también sale del despliegue (`apiPrincipalId`). Se usa el ID del rol y no el nombre porque Microsoft renombró los roles de Foundry ([RBAC de Foundry](https://learn.microsoft.com/en-us/azure/foundry/concepts/rbac-foundry), [roles integrados](https://learn.microsoft.com/en-us/azure/role-based-access-control/built-in-roles/ai-machine-learning)).
   - **Clave del recurso**: guarda la clave del recurso de Foundry en `Support:Assistant:ApiKey` (secreto `SUPPORT_ASSISTANT_API_KEY`).

Diferencias frente a la Claude API directa: no hay *fallback* del servidor ante rechazos (un rechazo del modelo termina en un mensaje que invita a hablar con un agente). La búsqueda web **sí** está soportada en Foundry, también en los despliegues alojados en Azure, pero solo con la versión `web_search_20250305` de la herramienta, que es la que usa la API con Foundry ([Claude models in Microsoft Foundry · Tools](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/claude-models#tools)); por eso `WebSearch` sigue activo por defecto.

Para usar la Claude API directa: `Support:Assistant:Provider=Anthropic` y la clave de Anthropic en `Support:Assistant:ApiKey`; solo en ese caso el secreto es una clave de la Claude API.

### Modelo y costo

- **Modelo**: `claude-opus-5-5` por defecto. El modelo se elige en Azure Foundry: para usar otro, despliégalo en el recurso y pon el nombre del despliegue en `Model` (`SUPPORT_ASSISTANT_MODEL`). Modelos disponibles: [Claude models in Microsoft Foundry](https://learn.microsoft.com/en-us/azure/foundry/foundry-models/concepts/claude-models#available-claude-models).
- **`MaxTokens` 2048**: tope de salida por respuesta, incluido el razonamiento adaptativo; cubre de sobra una respuesta de chat de unas 80 palabras. La validación exige al menos 1024.
- **`WebSearchMaxUses` 2**: búsquedas por respuesta (se cobran aparte).

## Cuándo se abre un caso

| Disparador | Qué pasa |
|------------|----------|
| El asistente llama a `escalate_to_support` (el cliente pide una persona, hace falta acceso al tenant, a Partner Center o un ticket con Microsoft, hay una caída o un incidente de seguridad, es un tema de cobros, o el problema sigue) | Caso con asunto, resumen de lo intentado, producto y severidad que propone el asistente |
| El cliente pulsa **Hablar con un agente** | Caso con el primer mensaje como asunto |
| No hay asistente configurado | Cada conversación abre un caso con el primer mensaje |

El caso recibe un número `SUP-AAMMDD-XXXXXX`, nace en **L1 / Nuevo** y la conversación pasa a manos del agente: desde ese momento el asistente ya no responde. El partner recibe la notificación `SupportCaseOpened` por los canales configurados ([NOTIFICATIONS.md](NOTIFICATIONS.md)).

## «Mis casos» del cliente (SUPPORT-04)

`/portal/support` (menú del cliente, «Mis casos»): lista de **solo lectura** de los casos con número, asunto, estado, nivel (L1/L2/L3), urgencia, quién lo pidió y última actividad; vistas «Abiertos» y «Todos». El detalle (`/portal/support/{id}`) muestra los datos del caso y su historial (lo que escribió el cliente, el asistente, los agentes y los avisos), **nunca las notas internas** ni las referencias del ITSM.

- **Quién ve qué**: cada usuario ve los casos que abrió; los **administradores de la organización** (`CustomerAdmin`) ven todos los casos de su organización y su historial, para hacer seguimiento. Un usuario sin rol de administrador no ve los casos de sus compañeros. El chat de cada usuario sigue siendo personal: leer el caso de otro no abre su conversación. Decisión confirmada por Alber (18/11/2026): los casos de la organización solo los ven los administradores del cliente.
- **No hay formulario de caso nuevo** (decisión S2 de Alber, 18/11/2026): el cliente escribe en el chat; si necesita a una persona usa «Hablar con un agente» (o el asistente llama a `escalate_to_support`) y L1 sube el caso a L2/L3 desde la consola. «Pedir ayuda en el chat» y, en un caso propio aún abierto, «Seguir en el chat» abren el chat flotante. El administrador que sigue el caso de un compañero no escribe en él.
- **En el chat**: la cabecera muestra «Caso SUP-… · estado · nivel» y el pie enlaza «Ver el caso en «Mis casos»».

## Consola del partner · Soporte

`/portal/admin/support` (roles `PlatformAdmin` y `PartnerOperator`):

- Vistas: abiertos, nivel 1, escalados, resueltos y todos.
- Detalle con solicitante, producto, severidad, resumen y la conversación completa (incluido lo que respondió el asistente).
- **Responder al cliente**: el mensaje aparece en el chat del cliente y el caso pasa a «Esperando al cliente»; cuando el cliente contesta vuelve a «En atención».
- **Nota interna**: visible solo para el equipo del partner. El cliente no la recibe por la API ni puede leerla en la base (filtro de EF y política RLS).
- **Tomar el caso**, **marcar resuelto**, **cerrar** y **reabrir**.
- **Escalar a L2 o L3**: pide el motivo (10 caracteres o más) y envía el caso al ITSM.

### Aviso al cliente (SUPPORT-02)

Cuando un agente responde en el chat (no las notas internas), cuando marca el caso como resuelto y cuando lo escala a L2/L3, la API encola el evento `SupportCaseUpdated` en el outbox de notificaciones. Lo recibe **solo quien abrió el caso** (el correo de su membresía o, si no lo hay, el que quedó en el caso), nunca los administradores de la organización. El aviso dice qué pasó y que la respuesta está en el chat del portal; no copia el texto del agente. Para no saturar el buzón sale como máximo un aviso por caso cada `CustomerNotices:MinInterval` (15 minutos). Con el correo apagado (sin Mail.Send) el aviso solo queda en el log; nada falla. Ver [NOTIFICATIONS.md](NOTIFICATIONS.md).

### Escrituras simultáneas

El cliente puede escribir desde varias pestañas mientras el modelo responde (hasta `Timeout`, 120 s) y los agentes contestan desde la consola a la vez. Cada escritura del chat y de la consola relee la conversación y el caso y, si otra escritura llegó antes (número de mensaje ocupado o fila modificada), se repite sobre los datos actuales (hasta 8 intentos con una pausa aleatoria corta), así que ninguna termina en error por concurrencia. La respuesta del modelo, ya pagada, siempre se guarda: si mientras tanto el cliente pidió un agente, queda en la conversación sin abrir un segundo caso. Dos envíos simultáneos del mismo usuario no crean dos conversaciones: el ID de la conversación nueva se deriva del usuario, la organización y cuántas conversaciones lleva, y la base de datos rechaza el duplicado.

Estados: `New` → `InProgress` ⇄ `WaitingCustomer` → `Resolved` → `Closed`. Si el cliente escribe en un caso resuelto, se reabre. Cuando el cliente inicia una conversación nueva con un caso abierto, el caso queda resuelto con un aviso para los agentes.

## Seguimiento de soporte (ADMIN-SUP-01)

Tablero de solo lectura en la consola (`/portal/admin/support/dashboard`, «Seguimiento de soporte»), inspirado en `Admin.cs` de portal-soporte. Solo personal del partner (`PartnerStaff`; en el menú, administradores y operadores).

- **Indicadores**: casos abiertos (nuevos, en atención y esperando al cliente), urgentes abiertos (alta y crítica), cerrados (resueltos y cerrados, histórico), clientes con y sin plan de servicios administrados activo.
- **Abiertos por urgencia** (con la fecha del más antiguo) y **por antigüedad** (< 1 día, 1–3, 3–7, 7–30, > 30 días).
- **Clientes**: plan administrado activo (de `ManagedServicePlans.ActiveByOrganizationAsync`, la misma regla que el estado de cuenta), casos abiertos, urgentes, cerrados y el abierto más antiguo; filtro con plan / sin plan / con casos abiertos y búsqueda por nombre o tenant.
- **Casos abiertos**: los más urgentes y antiguos primero (máx. 500), con enlace al caso en «Soporte».
- **GDAP**: la columna sale de `ISupportDashboardGdapSource`. `AddGdap` (GDAP-01) registra `GdapDashboardSource`, que lee el espejo `gdap_relationships` de la última lectura correcta: con `Gdap:Enabled=false` responde «no disponible» y la columna no se muestra; sin una lectura reciente correcta cada cliente queda «Sin verificar»; un cliente sin relación queda «Sin relación».
- **Exportar CSV**: clientes o casos abiertos (UTF-8 con BOM, fechas UTC, protegido contra inyección de fórmulas).
- **Auditoría de lectura**: cada consulta y exportación deja una línea de log estructurada con la vista, el `oid` del usuario y el `correlationId` (como `Auditar` en portal-soporte), sin datos de clientes. El repo no guarda lecturas en `audit_entries` (solo escrituras).
- **API**: `GET /api/v1/support/dashboard` y `GET /api/v1/support/dashboard/export?view=customers|cases`.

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
| — | `supportAssistantFoundryResourceId` / `SUPPORT_ASSISTANT_FOUNDRY_RESOURCE_ID` | vacío | ID completo del recurso de Foundry. Si está en el mismo grupo de recursos y suscripción, el Bicep asigna a la identidad de la API el rol Foundry User (antes Azure AI User). Opcional |
| `Assistant:ApiKey` 🔒 | `supportAssistantApiKey` / secreto `SUPPORT_ASSISTANT_API_KEY` | vacío | Con Foundry (por defecto): clave del recurso de Foundry; vacía = identidad administrada. Solo con `Provider=Anthropic` es una clave de la Claude API |
| `Assistant:Model` | `supportAssistantModel` / `SUPPORT_ASSISTANT_MODEL` | `claude-opus-5-5` | Nombre del despliegue en Foundry (o ID del modelo con Anthropic) |
| `Assistant:Effort` | — | `medium` | Profundidad de razonamiento (`low` a `max`) |
| `Assistant:MaxTokens` | — | `2048` | Tope de salida por respuesta (mínimo 1024) |
| `Assistant:WebSearch` | — | `true` | Consulta de documentación de Microsoft (se cobra por búsqueda); soportada en Foundry con `web_search_20250305` |
| `Assistant:WebSearchMaxUses` | — | `2` | Búsquedas por respuesta |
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
| `Assistant:SessionAnswers:NoPlan`, `:Business`, `:Enterprise`, `:VIP` | — | `5`, `5`, `15`, `0` | Respuestas del asistente por conversación según el plan del cliente en la tecnología elegida (`0` = sin tope de sesión; SUPPORT-05) |
| `RateLimiting:SupportChatPerHour` | — | `60` | Mensajes por usuario y hora |
| `CustomerNotices:Enabled` | — | `true` | Avisa al solicitante cuando un agente responde o el caso se resuelve o escala |
| `CustomerNotices:MinInterval` | — | `00:15:00` | Como máximo un aviso por caso en este intervalo |

La consola muestra si el asistente y el ITSM están activos (`GET /api/v1/support/settings`, sin secretos).

## Datos y privacidad

- **Qué recibe el modelo (Claude, a través de Microsoft Foundry)**: las instrucciones del sistema, el nivel del plan de servicios administrados del cliente con la matriz de actividades de esa tecnología (SUPPORT-05) y el texto de la conversación. No se envían el nombre del usuario, su correo, el nombre de la organización ni el identificador del tenant. Las suscripciones del cliente solo se envían con `IncludeSubscriptions=true`.
- **Aviso al cliente**: el pie del chat pide verificar los pasos antes de aplicar cambios y no compartir contraseñas (desde SUPPORT-03 ya no dice que las respuestas las genera una IA; el asistente se presenta como tal en la cabecera).
- **Aislamiento**: una conversación es de quien la abrió. Otro usuario de la misma organización no la ve; desde SUPPORT-04 los administradores de la organización (`CustomerAdmin`) leen los casos de su organización y la conversación detrás de cada caso, sin notas internas (conversaciones que no llegaron a caso siguen siendo privadas). Tres barreras: filtros globales de EF, políticas RLS de PostgreSQL (`support_conversations`, `support_cases`, `support_messages`, con la función `cspch_current_admin_org_ids()` de la migración `SupportCases01`; las notas internas quedan excluidas para todo el que no sea del partner) y autorización por rol en `/api/v1/support/*`.
- **Costo**: cada mensaje del cliente con asistente activo es una llamada al modelo; el tope de salida (`MaxTokens`, 2048), la cuota diaria y mensual por usuario, el límite por hora y el tope de búsquedas por respuesta (`WebSearchMaxUses`, 2) acotan el gasto.
- **Qué recibe la herramienta ITSM al escalar a L2/L3 (tercero)**: además del asunto, resumen, producto y severidad, el ticket lleva **la conversación completa con las notas internas de los agentes**, el **nombre y correo del solicitante**, el nombre de la organización, su ID interno y el **ID de tenant de Microsoft (Partner Center)** del cliente, y el nombre del agente que escala. Esos datos quedan en la herramienta del tercero con sus propias reglas de retención y acceso: tenlo en cuenta en el contrato o acuerdo de tratamiento de datos con el proveedor del ITSM, y no escribas en las notas internas nada que no deba salir del portal.

## API

Cliente (miembros de la organización):

| Método | Ruta | Uso |
|--------|------|-----|
| `GET` | `/api/v1/organizations/{id}/support/conversation` | Conversación en curso del usuario |
| `POST` | `/api/v1/organizations/{id}/support/messages` | Envía un mensaje; responde el asistente o queda para el agente |
| `POST` | `/api/v1/organizations/{id}/support/escalate` | «Hablar con un agente» |
| `POST` | `/api/v1/organizations/{id}/support/close` | Termina la conversación |
| `GET` | `/api/v1/organizations/{id}/support/cases?open=` | «Mis casos»: los casos propios, o todos los de la organización para sus administradores (SUPPORT-04) |
| `GET` | `/api/v1/organizations/{id}/support/cases/{caseId}` | Detalle e historial sin notas internas; `canContinueInChat` si es propio y la conversación sigue abierta |

Partner (`/api/v1/support`, lectura para el staff; escritura para `PlatformAdmin` y `PartnerOperator`): `GET /settings`, `GET /cases?open=&status=&level=`, `GET /cases/{id}`, `POST /cases/{id}/reply`, `/assign`, `/status` y `/escalate`.

## Pendiente

- Recibir del ITSM los cambios de estado del ticket (hoy el flujo es de salida).
- Respuesta del asistente en *streaming*.
