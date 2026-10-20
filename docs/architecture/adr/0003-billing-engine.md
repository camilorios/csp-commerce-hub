# ADR 0003 — Motor de facturación

- **Estado:** Aceptado · 2026-10-20

## Contexto

El partner revende Microsoft CSP Direct Bill a más de 1000 clientes en Guatemala, en **USD**. Microsoft le factura cada mes con un archivo de conciliación (Graph `reports/partners/billing`) que ya trae:

- precios efectivos;
- prorrateos de altas y bajas a mitad de término;
- créditos y reembolsos NCE;
- consumo de Azure ya tarificado.

El partner necesita:

1. Re-facturar a cada cliente con su precio (margen o precio fijo, ya modelado en el Sprint 3).
2. Conciliar contra la factura de Microsoft.
3. Calcular la rentabilidad por cliente.
4. Emitir el documento fiscal mediante un certificador **FEL** autorizado por la SAT.
5. Entregar los asientos a un ERP.

## Opciones evaluadas

| Criterio | Kill Bill | ERPNext | Nativo (en el monolito) |
|----------|-----------|---------|--------------------------|
| Modelo de precios CSP (prorrateos y créditos de Microsoft) | Recalcularía su propia proración, que **diverge** de la de Microsoft y obliga a conciliar dos motores | Pensado para ventas y contabilidad, no para re-tarificar líneas de Microsoft | Toma el costo prorrateado de Microsoft y aplica el precio del cliente proporcionalmente: **sin divergencia** |
| Operación | JVM y MySQL/PostgreSQL propios, plugins en Java: un segundo stack que mantener | Python/Frappe con MariaDB: otro stack completo | Mismo stack (.NET, PostgreSQL, Container Apps) |
| Multi-tenant y RBAC del portal | Requiere integrar su modelo de cuentas con el aislamiento existente | Ídem | Reutiliza filtros de tenant, auditoría y roles |
| FEL Guatemala | No incluido; integración propia de todos modos | Hay apps comunitarias, pero su calidad y certificación varían | Contrato propio contra un certificador autorizado |
| Contabilidad general (GL, CxC, impuestos) | No es su objetivo | **Fuerte** | No se construye: se integra |
| Costo y complejidad inicial | Alto | Medio-alto | Bajo-medio |

## Decisión

**Motor de re-facturación nativo**, con dos integraciones por contrato:

1. **Fuente de verdad del costo**: la conciliación facturada v2 de Microsoft. No se recalculan prorrateos: el ingreso de cada línea es `subtotal_microsoft × (precio_cliente / precio_unitario_efectivo_microsoft)`, así que la proración y los créditos de Microsoft se heredan exactamente.
2. **ERP** (ERPNext u otro) a través de `IErpExporter`, para la contabilidad general, cuentas por cobrar e impuestos. No se reimplementa la contabilidad.
3. **FEL** a través de `IElectronicInvoicingProvider`, con un certificador autorizado por la SAT (p. ej. Infile, Digifact, G4S; **pendiente de elegir**).

## Consecuencias

- Facturación coherente con Microsoft por construcción; la conciliación se reduce a comprobar que `Σ costo` coincide con el total de la factura de Microsoft.
- **No se afirma cumplimiento fiscal**: un estado de cuenta no es una factura. Solo lo será cuando un certificador FEL autorizado lo certifique y devuelva su número de autorización. Mientras no haya proveedor configurado, el estado máximo es "Aprobado", no "Emitido".
- Kill Bill se descarta. ERPNext queda como **destino contable** opcional, no como motor.
- Riesgos:
  - dependencia del formato del archivo de conciliación (versionado por `schemaVersion`);
  - el permiso de Graph `PartnerBilling.Read.All` requiere aprobación;
  - la elección y homologación del certificador FEL.
