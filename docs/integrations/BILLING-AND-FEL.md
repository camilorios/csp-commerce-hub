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

- **Descubrimiento de facturas**: `GET /v1/invoices` de Partner Center ya no aplica a comercio moderno posterior al 15/05/2025 ([doc](https://learn.microsoft.com/en-us/partner-center/developer/get-a-collection-of-invoices)). Por eso Finanzas **registra el número de factura** que muestra Partner Center.

## Reglas de re-facturación

```
ingreso_línea = costo_línea_Microsoft × (precio_unitario_cliente / precio_unitario_efectivo_Microsoft)
```

- El precio del cliente sale del catálogo interno (margen por defecto o precio del cliente, Sprint 3). El ítem se encuentra por `ProductId + SkuId`.
- La proración, los créditos (`cancelImmediate`, reembolsos) y los ajustes de Microsoft se **heredan** del subtotal. Un crédito genera un ingreso negativo proporcional.
- Sin mapeo en el catálogo, o si el precio efectivo de Microsoft es 0 (p. ej. consumo de Azure), se aplica `Billing:FallbackMarginPercent` (por defecto 0 %). La línea queda marcada como "sin mapeo".
- Las líneas de clientes que no tienen organización sincronizada **no se facturan**: aparecen en "clientes sin organización".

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
- Cola en Service Bus.
- Notificaciones a clientes.
- Exportación ERP en el formato específico del ERP elegido.
