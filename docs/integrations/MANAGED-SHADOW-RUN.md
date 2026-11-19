# Ejecución en sombra de los estados de cuenta (MANAGED-02)

Herramienta de solo lectura para comprobar, **antes de activar MANAGED-02 en producción**, qué cambiaría en los estados de
cuenta ya emitidos si se recalcularan con el motor nuevo, y por qué. No cambia la API, no escribe en la base de datos y no
llama a Partner Center ni a Graph: trabaja con archivos que Finanzas descarga y con una **copia restaurada** de la base.

- Código: `tools/ShadowRun` (consola .NET 10, referencia a `apps/api`; usa exactamente `BillingService.ChargeLine`,
  `BillingService.ManagedPeriod`, `ManagedPlanEnrollments.ChargedInAsync` y `ManagedServicePlans.BuildStatementLines`,
  los mismos que `GenerateDraftStatementsAsync`).
- Prueba con datos **sintéticos**: `tests/CspCommerce.Api.Tests/ShadowRunTests.cs` y
  `tests/CspCommerce.Api.Tests/Fixtures/ShadowRun/` (ningún dato real; hay al menos una diferencia de cada tipo).

> Todavía no hay datos reales disponibles. Los ejemplos de este documento son sintéticos.

## Qué necesita

1. **Copia restaurada** de la base de datos de producción (PostgreSQL) en un servidor que no sea el de producción. La
   herramienta abre la conexión con `default_transaction_read_only=on` (PostgreSQL) o `Mode=ReadOnly` (SQLite) y nunca
   llama a `SaveChanges`; aun así, use un usuario de solo lectura.
2. **Archivos de Partner Center** del mes (Facturación → Información general de facturación (NCE) → factura → Archivo de
   conciliación → Descargar informe):
   - Conciliación de la factura de comercio nuevo (líneas facturadas) o de líneas no facturadas: CSV (también `.zip`, `.gz`,
     JSON lines de Graph o CSV re-guardado por Excel en español), columnas según
     [Reconciliation file fields for CSP new commerce invoice](https://learn.microsoft.com/partner-center/billing/modern-invoice-reconciliation-file).
     Los cargos anuales NCE vienen con `ChargeStartDate`/`ChargeEndDate`; Azure a mes vencido.
   - Opcional: uso diario calificado (Azure plan), columnas según
     [Daily rated usage reconciliation files](https://learn.microsoft.com/partner-center/billing/daily-rated-usage-recon-files).
     Se compara `BillingPreTaxTotal` con el `Subtotal` de la factura por cliente, suscripción y periodo, como recomienda
     [Understand your bill](https://learn.microsoft.com/partner-center/billing/read-your-bill) (los créditos y descuentos
     pueden dejar la factura por debajo del uso diario).
3. Los valores del entorno de origen que afectan al cálculo: `Billing:FallbackMarginPercent`, `Billing:StatementTenantIds` y
   `ManagedServices:*` (D1-D3).

## Cómo correrlo

```bash
export PATH=/ruta/al/dotnet:$PATH
dotnet run --project tools/ShadowRun -- \
  --connection "Host=copia-restaurada;Database=cspch;Username=lector;Password=…" \
  --recon ./pc/G016907411-reconciliation.csv \
  --daily-usage ./pc/G016907411-daily-rated-usage.csv \
  --months 2026-11 \
  --fallback-margin 15 \
  --legacy-purchases PendingConfirmation --end-mode EndOfCurrentMonth --new-plan-start NextPeriod \
  --out ./sombra/2026-11-diff.csv
```

- `--connection` también se puede pasar en la variable `SHADOW_RUN_CONNECTION` (para no dejar la contraseña en el
  historial). `Data Source=archivo.db` abre una copia SQLite (pruebas).
- `--recon` y `--daily-usage` se pueden repetir.
- `--months yyyy-MM,…`: meses de la **fecha de factura** (`PartnerInvoice.InvoiceDate` de la copia; si la factura no está en
  la copia, el mes de su primer cargo). `--invoices G…,…` agrega facturas concretas. Sin ninguno de los dos, todas las de
  los archivos.
- `--statement-tenants <guid>,…`: el `Billing:StatementTenantIds` del entorno; los demás clientes salen como
  `cliente-fuera-de-StatementTenantIds`.
- Código de salida: `0` si todo coincide, `1` si hay alguna diferencia, `2` si faltan argumentos.

La consola imprime el recuento por causa; el CSV (UTF-8 con BOM, abre en Excel) tiene una fila por línea comparada.

## El CSV

| Columna | Qué es |
| --- | --- |
| `Factura`, `MesFactura` | Factura de Microsoft y su mes. |
| `Organizacion`, `OrganizacionId`, `TenantId` | Cliente. |
| `EstadoEmitido` | Estado del estado de cuenta en la copia (`Draft`, `Approved`, `Issued`, `Voided`); vacío si no existe. |
| `Tipo` | `Cargo`, `PlanAdministrado`, `AjusteManual`, `TotalEstadoDeCuenta`, `TotalFactura`, `ClienteNoSincronizado`, `UsoDiarioAzure`. |
| `Clave` | Cargo: `tenant|suscripción|producto|SKU|tipo de cargo|inicio|fin` (y `#n` si se repite). Plan: `plan|línea`. |
| `MicrosoftSubtotal` | `Subtotal` del archivo de Microsoft (en `TotalFactura`, el `Total`). |
| `UsoDiarioPreImpuestos` | Suma de `BillingPreTaxTotal` (solo `UsoDiarioAzure`). |
| `EmitidoCosto`, `EmitidoIngreso` | Lo que tiene la copia (costo de Microsoft y precio al cliente). |
| `RecalculadoIngreso` | Lo que calcula el motor de esta versión. |
| `DiferenciaVsEmitido` | `RecalculadoIngreso − EmitidoIngreso`. |
| `DiferenciaEmitidoVsMicrosoft` | `EmitidoCosto − MicrosoftSubtotal` (en `UsoDiarioAzure`: factura − uso diario). |
| `CausaProbable` | Ver la tabla siguiente. |

## Causas probables

| Causa | Significado y qué revisar |
| --- | --- |
| `sin-diferencia` | Coincide. |
| `redondeo` | Difiere en un centavo o menos con el mismo criterio de precio. |
| `costo-microsoft-distinto` | El `Subtotal` del archivo no es el costo emitido: la conciliación cambió (reingesta, otro archivo, corrección de Microsoft). |
| `mapeo-de-catalogo-distinto` | El cargo se emitió con otro criterio de precio (p. ej. margen de respaldo y ahora mapea a un producto del catálogo). La descripción indica `basis X → Y`. |
| `precio-de-cliente-o-catalogo-cambiado` | Mismo costo y criterio, otro precio: cambió el catálogo o el precio especial del cliente después de emitir. |
| `linea-nueva-en-microsoft` | Está en el archivo y no en lo emitido. |
| `linea-emitida-que-microsoft-no-factura` | Está en lo emitido y no en el archivo (archivo de otra versión o línea quitada). |
| `estado-de-cuenta-no-emitido` | El cliente tiene cargos en la factura pero la copia no tiene su estado de cuenta. |
| `cliente-no-sincronizado` | El tenant del archivo no tiene organización en la copia (no se factura). |
| `cliente-fuera-de-StatementTenantIds` | El entorno solo genera estados de cuenta de otros tenants. |
| `ajuste-manual-se-conserva` | Ajuste manual: un recalculo lo conserva tal cual. |
| `porcentaje-distinto-del-snapshot` | El plan se emitió con un % distinto del congelado en la inscripción (típico: emitido antes de MANAGED-02 con el % del catálogo). |
| `base-del-plan-distinta` | Mismo %, distinta base: cambiaron los cargos de la línea o su atribución al plan. |
| `plan-pendiente-de-confirmacion` | Se emitió un plan que con D2 = `PendingConfirmation` no se cobra hasta confirmarlo. |
| `plan-finalizado-antes-del-periodo` | Se emitió un plan cuya inscripción terminó antes del periodo. |
| `plan-emitido-sin-inscripcion` | Se emitió un plan del que la copia no tiene inscripción (falta el *backfill* o se borró). |
| `plan-no-cobrado-en-lo-emitido` | El motor nuevo cobra un plan que lo emitido no tenía. |
| `estado-de-cuenta-con-diferencias` | Fila de total: el recalculo no coincide con lo emitido (ver sus líneas). |
| `total-emitido-no-cuadra-con-sus-lineas` | El total guardado del estado de cuenta no es la suma de sus líneas. |
| `conciliacion-distinta-de-la-ingerida` | El total o el número de líneas del archivo no es el de la factura ingerida en la copia. |
| `factura-no-ingerida-en-la-copia` | La factura del archivo no está ingerida en la copia. |
| `uso-diario-distinto-de-la-factura` | El uso diario de Azure no suma el `Subtotal` facturado (créditos, descuentos o uso tardío). |
| `uso-diario-sin-linea-en-la-factura` | Hay uso diario sin línea de Azure en la factura (uso tardío o aún no facturado). |

## Ejemplo sintético

`ShadowRunTests` siembra una copia con cuatro clientes y la factura `G000000001` ya emitida y compara con
`Fixtures/ShadowRun/synthetic-invoice-recon-G000000001-G000000002.csv` y `synthetic-daily-rated-usage-G000000001.csv`.
Extracto del diff (columnas abreviadas):

```text
Tipo,Clave,EmitidoIngreso,RecalculadoIngreso,DiferenciaVsEmitido,CausaProbable
Cargo,aaaaaaaa|sub-a-cost|CFQ7TTC0LH18|0001|new|2026-10-01|2026-10-31,60.00,66.00,6.00,costo-microsoft-distinto
Cargo,aaaaaaaa|sub-a-map|CFQ7TTC0SYNT|0001|new|2026-10-01|2026-10-31,30.00,36.00,6.00,mapeo-de-catalogo-distinto
PlanAdministrado,plan|Microsoft 365,56.25,35.46,-20.79,porcentaje-distinto-del-snapshot
PlanAdministrado,plan|Microsoft Azure,15.00,,-15.00,plan-pendiente-de-confirmacion
TotalEstadoDeCuenta,EC-G000000001-…,441.26,416.86,-24.40,estado-de-cuenta-con-diferencias
UsoDiarioAzure,…|sub-a-az2|2026-10,,,,uso-diario-distinto-de-la-factura
```

Para reproducirlo y guardar el CSV completo:

```bash
SHADOW_RUN_KEEP_DIR=/tmp/sombra dotnet test tests/CspCommerce.Api.Tests --filter ShadowRunTests
# → /tmp/sombra/diff-sintetico.csv
```

Con `CSPCH_TEST_POSTGRES` la misma prueba corre contra PostgreSQL (copia en una base temporal).

## Límites

- Recalcula con los catálogos, precios e inscripciones **actuales de la copia**: si el partner cambió un precio después de
  emitir, aparece como `precio-de-cliente-o-catalogo-cambiado`, no como error del motor.
- La clave natural no incluye `ReferenceId` ni el importe: dos cargos idénticos en clave se emparejan por importe.
- Las líneas de plan se emparejan por línea de servicio (Microsoft 365 / Azure) leyendo la descripción emitida.
- No compara impuestos ni FEL: todo es antes de impuestos, como el estado de cuenta.
