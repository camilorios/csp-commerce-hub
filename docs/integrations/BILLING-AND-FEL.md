# Facturación, conciliación y FEL (Sprint 5)

> El plan original pedía `BILLING-AND-DIAN.md` (Colombia). El partner opera el **CSP de Guatemala en USD**, así que la facturación electrónica aplicable es **FEL de la SAT**. DIAN queda fuera de alcance.
>
> **No se afirma cumplimiento fiscal**: un estado de cuenta solo es documento fiscal cuando un certificador FEL autorizado por la SAT lo certifica.

Decisión de arquitectura: [ADR 0003](../architecture/adr/0003-billing-engine.md). Motor nativo; ERP y FEL por contrato.

## Flujo

```mermaid
sequenceDiagram
  participant F as Finanzas (portal)
  participant API
  participant G as Microsoft Graph (billing)
  participant B as Blob (SAS)
  F->>API: Registrar factura Microsoft (número)
  F->>API: Ingerir
  API->>G: POST reports/partners/billing/reconciliation/billed/export
  G-->>API: 202 + Location
  loop hasta "succeeded"
    API->>G: GET operations/{id} (respeta Retry-After)
  end
  API->>B: GET blobs .json.gz (token SAS, sin logs)
  API->>API: Reemplaza las líneas de la factura y resuelve cliente → organización
  F->>API: Generar borradores → rentabilidad
  F->>API: Ajustes → Aprobar
  F->>API: Exportar a ERP / Emitir FEL (si hay certificador)
```

Fuentes: [Billed Invoice Reconciliation API v2](https://learn.microsoft.com/en-us/partner-center/developer/billed-invoice-reconciliation) y [Partner billing en Microsoft Graph](https://learn.microsoft.com/en-us/graph/api/resources/partners-billing-api-overview?view=graph-rest-1.0) (verificados el 2026-10-20).

- **Formato real**: desde el 15/06/2026 `ReferenceId` es un objeto JSON (`{"osId":…,"id":…,"v":2}`) y otros atributos (`PriceAdjustmentDescription`, `ProductQualifiers`, `PriceBenefits`) son listas JSON. La lectura los tolera; antes un `ReferenceId` JSON dejaba la factura colgada en «Ingiriendo…».
- **Fallos y facturas colgadas**: cualquier fallo de la ingesta deja la factura en «Error» con el motivo en español y `(ref. xxxxxxxx)`; busca esa referencia en los logs (`CorrelationRef`, o `CorrelationId` completo). Mientras corre, la consola muestra la etapa (en cola, esperando la exportación de Microsoft, descargando, procesando N líneas). Ajustes: `Billing:MaxWait` (30 min, espera de la exportación asíncrona), `Billing:IngestTimeout` (40 min, límite duro de un intento) y `Billing:StaleIngestAfter` (45 min): una factura «Ingiriendo» sin progreso durante ese tiempo pasa a «Ingesta interrumpida, reintenta» al arrancar, cada minuto y al listar, y se puede reintentar sin tocar la base de datos.
- **Descubrimiento de facturas**: `GET /v1/invoices` de Partner Center ya no aplica a comercio moderno posterior al 15/05/2025 ([doc](https://learn.microsoft.com/en-us/partner-center/developer/get-a-collection-of-invoices)). Por eso Finanzas **registra el número de factura** que muestra Partner Center.

## Carga manual del archivo de conciliación (sin permiso de Graph)

Es el camino por defecto mientras `Billing:Enabled=false`.

1. En Partner Center: **Facturación → Información general de facturación (NCE)** → año → número de factura (`G…`) → panel lateral **Archivo de conciliación → Descargar informe**. El archivo se genera en segundo plano; se descarga desde **Informes (NCE)**.
2. En la consola: **Facturación → Cargar la conciliación de Partner Center** → elegir el archivo (`.csv` o `.zip`, tal cual; no hace falta abrirlo en Excel) → **Cargar archivo**. El número de factura se lee del archivo; si se escribe, debe coincidir.
3. La factura aparece «Ingiriendo…» y luego «Ingerida» con sus líneas y total. Desde ahí el flujo es el mismo: **Abrir → Generar / recalcular borradores → Aprobar**. El cliente ve el estado de cuenta aprobado (y su PDF) en su autoservicio.

`POST /api/v1/billing/invoices/upload` (multipart: `file`, `invoiceNumber` opcional; política ManageFinance; 202 + la factura). Formatos aceptados y comprobaciones:

| Aspecto | Se acepta |
|---------|-----------|
| Archivo | Conciliación de factura de comercio nuevo ([columnas oficiales](https://learn.microsoft.com/en-us/partner-center/billing/modern-invoice-reconciliation-file)); `.csv`, `.zip` con el `.csv`, `.gz`, o JSON lines (formato de la API v2) |
| Codificación | UTF-8 con o sin BOM, UTF-16 con BOM, Windows-1252 (Excel «CSV delimitado por comas») |
| Separador | `,` (Partner Center), `;` (Excel en español), tabulador; detectado en la cabecera |
| Columnas | Sin distinguir mayúsculas, espacios, `_` ni `-` (`CustomerId`, `Customer Id`, `customer_id`). Obligatorias: `CustomerId`, `ProductId`, `Subtotal`, `Currency` (`InvoiceNumber` o el campo del formulario) |
| Números | `'60.00000000000000000000`, `'0E-20`, hasta 33 decimales (se redondean a 6), coma decimal en archivos con `;` |
| Fechas | ISO 8601 (UTC si no trae zona); `M/d/yyyy` en archivos con `,`, `d/M/yyyy` en archivos con `;` |
| Tamaño | Hasta 512 MB por subida (Kestrel y límite multipart elevados en el endpoint). Por encima de ~100 MB, subir el `.zip` |

Se rechaza con un mensaje concreto: el uso diario calificado (`UsageDate`, `MeterId`, `BillingPreTaxTotal`), la lista de precios, una factura heredada (`D…`), columnas faltantes, una factura distinta de la indicada o líneas de otra factura. La cabecera se valida durante la petición; las líneas se importan en segundo plano para no chocar con el tiempo máximo de 240 s del ingreso de Container Apps. Un número o fecha inválido deja la factura en «Error» con la fila y la columna. Reimportar reemplaza las líneas (en una transacción) mientras los estados de cuenta sigan en borrador.

## Importación automática mensual (desactivada por defecto; se enciende desde la consola)

Un `BackgroundService` de la API (`BillingAutoImportWorker`; no es un job aparte, así que hace falta `apiMinReplicas >= 1`, que es el valor por defecto) revisa cada 30 min si toca intentar la importación:

1. Desde el día `DayOfMonth` (9 por defecto) a las `HourUtc` (12:00 UTC = 06:00 en Guatemala) del mes, para el **mes anterior** (`Period`, p. ej. `2026-10`). Microsoft publica las facturas de comercio nuevo hasta el día 8.
2. **Descubre** la factura nueva: pide `GET /v1/invoices` a Partner Center con la app de Partner Center y la credencial federada existentes, y se queda con las `G…` de los últimos `LookbackDays` (45). Microsoft documenta esa API para comercio nuevo solo hasta el 15/05/2025; si falla o no devuelve nada, queda anotado en la ejecución y se usan las facturas que Finanzas **registró** en la consola y siguen sin ingerir (o fallaron). En la práctica basta con registrar el número de factura: el job hace el resto.
3. **Importa** cada factura nueva con Microsoft Graph, la conciliación facturada v2 (`POST /reports/partners/billing/reconciliation/billed/export` → operación → blobs `.json.gz`), con el mismo código que el botón «Ingerir».
4. **Genera** los estados de cuenta en borrador por cliente (`GenerateDrafts`, activo) y, si `PublishStatements=true`, los **aprueba** como sistema para que cada cliente los vea en su autoservicio (con PDF). Por defecto quedan en borrador para que Finanzas los revise y apruebe. En ambos casos son estados de cuenta, no facturas fiscales.

Idempotencia y registro:
- Una factura ya ingerida, en curso o con estados aprobados no se vuelve a importar.
- Hay un intento programado por día como máximo, con un índice único `ScheduleKey = "<mes>@<fecha>"` válido para todas las réplicas. Se reintenta a diario hasta fin de mes mientras no haya una ejecución «Completada»; con «Sin facturas nuevas» o «Error» vuelve a intentar al día siguiente.
- Cada ejecución queda en `billing_import_runs`: origen (programada/manual), mes, estado, facturas encontradas, importadas, omitidas y con error, estados generados y publicados, detalle por factura y errores.
- Una ejecución huérfana (réplica caída) se marca como error al arrancar.
- **Relanzar**: botón «Importar ahora» en Facturación (`POST /api/v1/billing/import-runs`, ManageFinance). Funciona aunque la programación esté apagada, pero requiere Graph (`Billing:Enabled`). `GET /api/v1/billing/import-runs` muestra el estado, el próximo intento y las últimas 24 ejecuciones.

### Cómo activarlo

| Qué | Dónde |
|-----|-------|
| Permiso de **aplicación** de Microsoft Graph `PartnerBilling.Read.All` con consentimiento de administrador, en la app de Partner Center (`PARTNER_CENTER_CLIENT_ID`, la misma con credencial federada) | Entra ID → Registros de aplicaciones → Permisos de API |
| La app debe pertenecer al tenant del partner CSP (es la que ya usa la sincronización de Partner Center) | — |
| `BILLING_ENABLED=true` (Graph) | Variables del environment de GitHub (`dev`/`prod`) |
| **Encender la programación**: interruptor «Importación mensual automática» en Facturación (ADMIN-AUTOIMPORT-01). Alternativa: `BILLING_AUTO_IMPORT_ENABLED=true`, que solo es el valor por defecto mientras nadie lo cambie en la consola | Consola → Facturación (o variables del environment) |
| `BILLING_AUTO_IMPORT_DAY` (opcional, 1-28, por defecto 9; la API también admite fijarlo desde la consola) | Variables del environment |
| `BILLING_AUTO_IMPORT_PUBLISH=true` (opcional: publicar sin revisión) | Variables del environment |
| `PARTNER_CENTER_ENABLED=true` para descubrir facturas (si no, solo importa las registradas en la consola) | Variables del environment |
| Desplegar (`deploy-dev.yml`) | Actions |

Configuración equivalente: `Billing:Enabled`, `Billing:AutoImport:Enabled|DayOfMonth|HourUtc|CheckInterval|LookbackDays|DiscoverInvoices|GenerateDrafts|PublishStatements`.

### Encender o apagar desde la consola (ADMIN-AUTOIMPORT-01)

- La tarjeta «Importación automática mensual» de Facturación tiene un interruptor On/Off con confirmación (PlatformAdmin y FinanceAnalyst, la política `ManageFinance` de las demás acciones de importación). Se guarda en la base de datos (`billing_settings`, una sola fila) y **prevalece** sobre `Billing:AutoImport:Enabled`; lo mismo `DayOfMonth` si se fija por API.
- Valor efectivo = ajuste de la consola si existe; si no, la configuración. `GET /api/v1/billing/import-runs` devuelve el valor efectivo y su origen (`enabledSource`/`dayOfMonthSource`: `Console` o `Configuration`), el valor configurado y el `settingsConcurrencyStamp`.
- `PUT /api/v1/billing/import-runs/schedule` `{ "enabled": true|false|null, "dayOfMonth": 1-28|null, "concurrencyStamp": "…"|null }` reemplaza el ajuste (null = volver a la configuración). Concurrencia optimista: sin el sello vigente responde 409. Encenderlo con `Billing:Enabled=false` responde 409 y en la consola el interruptor aparece deshabilitado con la explicación.
- El planificador lee el valor efectivo en cada comprobación (`CheckInterval`, 30 min): no hace falta reiniciar ni desplegar. Con la configuración apagada, la primera comprobación espera un intervalo.
- Auditoría: cada cambio queda en `billing_setting_changes` (quién, cuándo, ajuste, valor anterior y nuevo; null = «según configuración») y en `audit_entries`.
- `PublishStatements`, la hora, `LookbackDays` y `Billing:Enabled` siguen solo en configuración.

## Reglas de re-facturación

```
ingreso_línea = costo_línea_Microsoft × (precio_unitario_cliente / precio_unitario_efectivo_Microsoft)
```

- El precio del cliente sale del catálogo interno (margen por defecto o precio del cliente, Sprint 3). El ítem se encuentra por `ProductId + SkuId`.
- La proración, los créditos (`cancelImmediate`, reembolsos) y los ajustes de Microsoft se **heredan** del subtotal. Un crédito genera un ingreso negativo proporcional.
- Sin mapeo en el catálogo, o si el precio efectivo de Microsoft es 0 (p. ej. consumo de Azure), se aplica `Billing:FallbackMarginPercent` (por defecto 0 %). La línea queda marcada como "sin mapeo".
- Las líneas de clientes que no tienen organización sincronizada **no se facturan**: aparecen en "clientes sin organización".
- **Servicios administrados (MANAGED-01)**: cada plan activo del cliente (Business 10 %, Enterprise 15 %, VIP 25 %; uno por línea de servicio) agrega una línea «Servicios administrados» = `redondear(% × subtotal de su base, 2)`: Microsoft 365 sobre los cargos de **Licencias** y Azure sobre los de **Consumo de Azure**, antes de impuestos y sin ajustes manuales. Base 0 o negativa: no se agrega línea. Costo 0 (servicio propio). Se recalcula al regenerar el borrador. Detalle en [MARKETPLACE.md](MARKETPLACE.md#servicios-administrados-managed-01).
- **Inscripciones de planes (MANAGED-02)**: el cálculo usa **solo inscripciones `Active`** (`managed_plan_enrollments`) con el **porcentaje y la base congelados al comprar**, nunca los actuales del catálogo. Un cargo de la base cuenta para un plan solo si su periodo se cruza con la vigencia del plan (`StartsAt`–`EndsAt`): un plan finalizado (por defecto, al fin del mes en curso) **no aparece en el borrador del periodo siguiente**. Las compras previas a MANAGED-02 quedan `PendingConfirmation` y **no se cobran** hasta que el partner las confirme en la ficha del cliente (después, desde el mes en curso; nunca hacia atrás). La migración no toca estados de cuenta; los aprobados o emitidos nunca se recalculan. Parámetros D1-D3 (`ManagedServices:*`) en [MARKETPLACE.md](MARKETPLACE.md#decisiones-de-negocio-parametrizadas-managedservices).

## Estados de cuenta

> **Allowlist de estados de cuenta** (`Billing:StatementTenantIds`, variable `BILLING_STATEMENT_TENANT_IDS`): si tiene valor, solo se generan estados para esos clientes (p. ej. el cliente de prueba). La ingesta, la conciliación y la rentabilidad global siguen cubriendo **a todos los clientes**, en modo de solo lectura. El costo de los demás aparece como "costo aún sin estado de cuenta".

- **Borrador** (se puede recalcular): al regenerar se rehacen los cargos y **se conservan los ajustes manuales**.
- **Aprobado** (Finanzas): queda congelado; ya no admite ajustes, regeneración ni reingesta de la factura.
- **Emitido (FEL)**: solo a través de `IElectronicInvoicingProvider`. Hoy está configurado `NotConfigured…`, así que emitir responde **409**.
- Los clientes ven sus estados aprobados o emitidos **sin costo, margen ni base de precio**. El personal del partner ve todo.

## Contratos

- **ERP** (`GET /api/v1/billing/invoices/{id}/erp-export`): JSON `ErpStatementExport[]`, solo con estados aprobados o emitidos, con ingreso, costo y líneas, para cargarlo en ERPNext u otro ERP (CxC y contabilidad general).
- **FEL** (`IElectronicInvoicingProvider.CertifyAsync`) → `FiscalCertification` (número de autorización SAT, serie, número y fecha).

## Endpoints

| Método y ruta | Política |
|---------------|----------|
| `GET/POST /api/v1/billing/invoices` | PartnerStaff / ManageFinance |
| `POST /api/v1/billing/invoices/{id}/ingest` | ManageFinance (503 si `Billing:Enabled=false`) |
| `GET .../reconciliation`, `GET .../profitability` | PartnerStaff |
| `POST .../statements` (generar borradores), `GET .../erp-export` | ManageFinance |
| `GET /api/v1/billing/statements/{id}` | personal del partner, o miembros si está aprobado/emitido |
| `POST .../statements/{id}/adjustments`, `/approve`, `/issue` | ManageFinance |
| `GET /api/v1/organizations/{id}/statements` | miembros (aprobados/emitidos) |

## Seguridad

- **Token SAS**: el cliente HTTP de blobs no tiene *logging* (`RemoveAllLoggers`) y los errores nunca incluyen la URL.
- Los tokens de Graph usan la misma credencial federada sin secretos que Partner Center.

## Para activar con datos reales (requiere autorización)

1. Conceder el permiso de **aplicación** de Microsoft Graph `PartnerBilling.Read.All` (con consentimiento de administrador) a la app `45a107f5-…`.
2. Variable `BILLING_ENABLED=true` en el environment `dev` y desplegar.
3. Registrar una factura de Microsoft e ingerirla.

## Pendiente

- Elegir y homologar el certificador FEL (Infile, Digifact u otro), y el NIT de los clientes.
- Facturas no facturadas o consumo diario (unbilled).
- Validar la importación automática contra el tenant real (descubrimiento con `GET /v1/invoices` y export de Graph): no se ha ejecutado contra Partner Center ni Graph reales.
- Cola en Service Bus.
- Notificaciones a clientes.
- Exportación ERP en el formato específico del ERP elegido.
