# Invariantes del cobro de servicios administrados (MANAGED-02)

Qué debe cumplir **siempre** el cobro de los planes de servicios administrados (porcentaje del estado de cuenta), dónde
lo garantiza el código y qué prueba lo demuestra. Las pruebas basadas en propiedades generan miles de casos al azar
(planes de ambas líneas, finalizados y solapados, base de la otra línea, cargos de licencias y Azure con y sin fechas,
notas de crédito, cargos anuales NCE que cruzan meses, ajustes manuales, líneas borradas) y, si una falla, la reducen a un
contraejemplo mínimo.

- **FsCheck 3.6.0** + **FsCheck.Xunit 3.6.0** (BSD-3-Clause), solo en el proyecto de pruebas.
- **fast-check** 4.10.2 (MIT), solo en `apps/web` (devDependency).
- **Stryker.NET 5.1.0** (`dotnet-stryker`, Apache-2.0), herramienta local (`.config/dotnet-tools.json`) para las pruebas de mutación.
- **Microsoft.Extensions.TimeProvider.Testing 10.11.0** (MIT, `FakeTimeProvider`), solo en el proyecto de pruebas.

| Archivo de pruebas | Qué cubre |
| --- | --- |
| `tests/CspCommerce.Api.Tests/ManagedBillingInvariantTests.cs` | Propiedades puras sobre `ManagedServicePlans.BuildStatementLines` / `AttributeBases`, `ManagedPlanEnrollment.IsChargedIn`, `ManagedPlanEnrollments.EndFor` y `Confirm` (2000-3000 casos cada una). |
| `tests/CspCommerce.Api.Tests/ManagedBillingStatementPropertyTests.cs` | Propiedades de punta a punta con la base de datos: `BillingService.GenerateDraftStatementsAsync`, `ChargedInAsync`, `StartForNewPlanAsync` (25-40 casos, cada uno con organizaciones y factura nuevas). |
| `tests/CspCommerce.Api.Tests/ManagedBillingTimeEdgeTests.cs` | Bordes de tiempo con `FakeTimeProvider` a través de los endpoints reales. |
| `apps/web/lib/managedServices.property.test.ts` | La consola ofrece «Finalizar»/«Confirmar» y muestra el estado y el % igual que las reglas del servidor. |

## Invariantes

### I1. Sin doble cobro de un mismo cargo

Cada cargo de Microsoft (línea `Charge` no borrada) entra en la base de **a lo sumo un plan por línea de servicio**, y no
se pierde si algún plan de esa línea lo cubre. Las líneas de plan, los ajustes y las líneas borradas nunca son base, así
que regenerar un borrador no cobra el porcentaje sobre el porcentaje ni dos veces.

- Código: `ManagedServicePlans.AttributeBases` (`apps/api/Marketplace/ManagedServicePlans.cs:179`), dueño = el plan que
  empezó último entre los que cubren el cargo (`:188`); `ActiveManagedPlan.Covers` (`:18`).
- Pruebas: `I1_EachChargeIsInTheBaseOfAtMostOnePlanPerServiceLine`, `I1_BasesMatchTheIndependentOracle` (oráculo escrito
  aparte desde la regla en palabras), `I1_RebuildingWithItsOwnManagedLinesIsIdempotent`,
  `D3_ANewPlanAfterAnEnd_NeverChargesAMonthTwice`.
- Alcance: «por línea de servicio». Un plan de Microsoft 365 cuya base sea Azure y un plan de Azure cuentan el mismo cargo
  de Azure, uno cada uno; es la definición de MANAGED-01 (`PercentBase`), no un doble cobro.

### I2. Sin cobro de un plan finalizado después de `EndsAt`

Un plan no se cobra sobre un cargo con fecha que empieza después de su `EndsAt`, ni sobre uno que terminó antes de su
`StartsAt`; una inscripción no entra en un estado de cuenta cuyo periodo empieza después de su fin. «Finalizar» con D1 =
`EndOfCurrentMonth` termina en el último segundo del mes UTC en curso (nunca antes de ahora ni en otro mes); con
`ChosenDate`, en el último segundo (UTC) del día elegido, no antes del mes en curso ni del inicio del plan.

- Código: `ActiveManagedPlan.Covers` (`ManagedServicePlans.cs:22`), `ManagedPlanEnrollment.IsChargedIn`
  (`apps/api/Domain/ManagedPlanEnrollment.cs:82`), `ManagedPlanEnrollments.EndFor` (`ManagedPlanEnrollments.cs:312`).
- Pruebas: `I2_AnEndedPlanIsNeverChargedOnChargesAfterItsEnd`, `I2_EndingAPlan_StopsItsChargesAfterTheEnd`,
  `PlanEndedMidMonth_ChargesWhatStartedBeforeItsEnd_NotWhatStartsAfter`; web: «after its EndsAt a plan is shown as Ended».
- Excepción documentada: un cargo **sin ninguna fecha** cuenta para todo plan vigente en el periodo del estado de cuenta
  (hallazgo H9). La conciliación NCE siempre trae fechas.

### I3. Sin cobro retroactivo de `PendingConfirmation` (con `LegacyPurchases = PendingConfirmation`)

Con D2 por defecto, una inscripción pendiente de confirmar **no se cobra en ningún periodo**. Al confirmarla en el
instante *t* empieza en el primer instante del mes UTC de *t* (o después, si ya empezaba después): ningún periodo que
termine antes de ese mes la cobra y ningún cargo que terminó antes entra en su base. Con `ChargeFrozenPercent` solo se
cobran las pendientes de origen `Backfill`.

- Código: `IsChargedIn` (`ManagedPlanEnrollment.cs:82`), `ManagedPlanEnrollments.Confirm` (`ManagedPlanEnrollments.cs:289`,
  extraído del endpoint sin cambiar su comportamiento para poder probarlo), `ChargedInAsync` (`:268`).
- Pruebas: `I3_PendingConfirmationIsNeverCharged_WhenLegacyPurchasesIsPendingConfirmation`, `I3_ConfirmingIsNeverRetroactive`,
  `Statements_ChargeEachChargeOnce_AtTheFrozenPercent_AndTotalTheirLines`,
  `ConfirmingOnTheLastEveningOfTheMonthInGuatemala_StartsInTheNextUtcMonth_NeverRetroactively`; web: «Confirmar is offered
  only for a pending plan…».

### I4. Cada cargo de Microsoft en un solo estado de cuenta, y en una sola línea de plan por línea de servicio

Cada línea de conciliación de un cliente sincronizado está en **exactamente una** línea de **un** estado de cuenta de su
factura (ninguna si el tenant no está sincronizado), también después de regenerar los borradores. Dentro del estado de
cuenta, I1 garantiza una sola línea de plan por línea de servicio.

- Código: `BillingService.GenerateDraftStatementsAsync` (agrupa por organización y borra los cargos generados antes de
  regenerar), `BillingService.ChargeLine`.
- Prueba: `Statements_ChargeEachChargeOnce_AtTheFrozenPercent_AndTotalTheirLines` (genera, duplica los % del catálogo,
  regenera y vuelve a comprobar).

### I5. La suma de las líneas es igual al total

`RevenueUsd` y `CostUsd` del estado de cuenta son la suma de sus líneas vivas (cargos, planes y ajustes). Los honorarios
difieren del porcentaje exacto de su base en a lo sumo medio centavo por plan con base positiva (redondeo por plan, nunca
acumulado); un honorario que redondea a 0,00 no agrega línea.

- Código: `CustomerStatement.RecalculateTotals` (`apps/api/Domain/Billing.cs:187`), `ManagedServicePlans.Fee` (`:95`).
- Pruebas: `I5_TheTotalIsTheSumOfTheLines`, la comprobación de totales de `Statements_…` y de cada `FeesAsync` de
  `ManagedBillingTimeEdgeTests`.

### I6. El % aplicado es el del snapshot de la inscripción

Cada línea de plan es exactamente `round(base × % / 100, 2, AwayFromZero)` con el % **congelado en la inscripción**, ese
mismo % en su texto, costo 0, categoría `ManagedService`; ninguna para base ≤ 0 o 0 %. Cambiar el % del catálogo después
no cambia nada ya comprado. La consola muestra el % con el mismo redondeo que el estado de cuenta.

- Código: `BuildStatementLines` (`ManagedServicePlans.cs`), `ChargedInAsync` (usa `PercentOfStatement` de la inscripción),
  `percentText` (`apps/web/lib/managedServices.ts`).
- Pruebas: `I6_TheFeeIsThePercentOfTheEnrollmentSnapshot`, `Statements_…` (catálogo al doble), web «I6: the percentage
  shown is the one the statement prints».

## Resultado de las propiedades

| Propiedad | Casos | Resultado |
| --- | --- | --- |
| I1 (tres propiedades) | 2000 + 2000 + 1000 | Pasa. |
| I2 (dos propiedades) | 2000 + 3000 | Pasa. |
| I3 (dos propiedades) | 3000 + 3000 | Pasa. |
| I4 + I5 + I6 de punta a punta | 25 escenarios (1-3 clientes, 0-2 líneas con planes, 1-8 cargos) × 2 generaciones | Pasa. |
| I5 | 1000 | Pasó tras corregir la **prueba** (ver abajo). |
| I6 | 2000 | Pasa. |
| D3 | 40 | Pasa. |
| Web (fast-check) | 2000-5000 por propiedad | Ver «Contraejemplos». |

### Contraejemplos encontrados

1. **I5, error de la prueba, no del código.** Contraejemplo reducido: un plan de Azure al 25 % con base 0,01 USD → el
   honorario exacto es 0,0025 y se redondea a 0,00, así que no hay línea; la tolerancia de la prueba contaba líneas en
   vez de planes con base positiva. Se corrigió la tolerancia (medio centavo por plan con base positiva). El código ya
   cumplía «un honorario de 0,00 no agrega línea».
2. **I6 web (fast-check)**: ver la sección de la web más abajo.

## Bordes de tiempo (`FakeTimeProvider`)

Partner Center escribe las fechas de los cargos como días UTC. **El modelo de datos no define la zona horaria del
cliente** (`Organization` solo tiene `CountryCode`; `ManagedPlanEnrollments.StartOfMonth/EndOfMonth/EndOfDay`,
`ManagedPlanEnrollments.cs:77-90`, usan UTC): todos los meses son meses UTC. No se inventó una zona; es el hallazgo H5.

| Caso | Comportamiento actual (prueba) | ¿Correcto? |
| --- | --- | --- |
| Cargo del día 1 entre 00:00 y 06:00 UTC (aún el último día del mes en Guatemala, UTC-6) | Pertenece al mes UTC: un plan finalizado al cierre del mes anterior no lo cobra (`ChargeOnThe1stBetween0And6Utc_…`). | Sí respecto de la factura de Microsoft (UTC). Sería distinto si el negocio quiere meses locales: H5. |
| «Finalizar» (D1 fin de mes) el último día después de las 18:00 en Guatemala | Ya es el mes siguiente en UTC: termina a fin del **mes siguiente** y ese mes se cobra completo (`EndingOnTheLastEveningOfTheMonthInGuatemala_…`). | **No** desde el punto de vista del partner: H6. |
| «Confirmar» el último día después de las 18:00 en Guatemala | Empieza el mes UTC siguiente; nunca retroactivo (`ConfirmingOnTheLastEveningOfTheMonthInGuatemala_…`). | Sí (favorable al cliente). |
| Cargos anuales NCE con `ChargeStartDate`/`ChargeEndDate` que cruzan meses | Cuentan completos para el plan cuyo periodo solapan; un plan finalizado el 31-oct cobra el término anual que empezó el 15-oct y no el que empieza el 15-nov (`NceAnnualChargesCrossingMonths_…`). | Sí (sin prorrateo, por diseño). |
| Cargo anual facturado en el último mes del plan viejo, con D3 = NextPeriod y plan nuevo desde el 1-nov | Lo toma el plan **nuevo** (el que empezó último), con su % (`NceAnnualChargeBilledInTheOldPlansLastMonth_…`). | Decisión pendiente: H4. |
| Azure cobrado a mes vencido | El consumo de octubre en la factura de noviembre lo cobra el plan vigente en octubre (aunque terminara el 31-oct), no el que empezó el 1-nov (`AzureBilledInArrears_…`). | Sí. |
| Prorrateos | El cargo prorrateado de Microsoft es la base tal cual (15 % de 36,67 = 5,50); el plan no se prorratea: uno entregado el 20-oct cobra todo el cargo de octubre (`Prorations_…`). | Sí según el diseño («a whole period: there is no prorating»); confirmar con negocio (H10). |
| Notas de crédito (montos negativos) | Reducen la base del plan; si la base queda en 0 o negativa no hay línea, y el honorario ya cobrado sobre el cargo reembolsado no se devuelve (`CreditNotes_…`). | Decisión pendiente: H7. |
| Plan finalizado a mitad de mes (D1 = ChosenDate, 15-oct) | Cobra los cargos que empiezan hasta el 15-oct (el mensual de octubre completo y el consumo de Azure de octubre); no el que empieza el 16-oct (`PlanEndedMidMonth_…`). | Sí (sin prorrateo). |
| «Confirmar» a mitad de mes (10-nov) | Empieza el 1-nov: no cobra los cargos de octubre del estado de cuenta que se prepara en noviembre; sí los cargos con fechas de noviembre (`H2_…`). | Sí respecto de I3; ver H2. |
| «Finalizar» un plan heredado pendiente con D2 = `ChargeFrozenPercent` | Termina ahora y pasa a `Ended`: deja de cobrarse de inmediato, sin respetar D1 (`H3_…`). | **No**: H3. |
| Cargo por aniversario que cruza el cambio de plan con NextPeriod | El honorario del mismo borrador cambia de 10 % a 25 % según se regenere antes o después de entregar el plan nuevo (`H4_…`). | **No** (no determinista): H4. |
| D3 NextPeriod frente a SamePeriod | NextPeriod: octubre 10 % (viejo), noviembre 25 % (nuevo). SamePeriod: octubre ya 25 % (el nuevo toma el mes que solapan; el viejo no cobra octubre) (`D3_NextPeriodVersusSamePeriod`). | Sí, es lo que dice cada opción. |

## Hallazgos

H1 a H4 son los que reportó otro agente; aquí se confirman o descartan con pruebas. H5 a H10 salieron de esta
verificación. **No se cambió ningún comportamiento de negocio**: cada prueba fija el comportamiento actual, y el criterio de
aceptación dice qué tendría que cumplirse cuando se decida cada matiz. D1-D3 quedaron confirmadas por el partner el
19-nov-2026 con los valores por defecto (`EndOfCurrentMonth`, `PendingConfirmation`, `NextPeriod`). La única corrección de
código es H1 (migración), que no cambia ninguna regla de cobro.

| # | Severidad | Veredicto | Dónde | Prueba |
| --- | --- | --- | --- | --- |
| H1 | Alta | **Confirmado y corregido** | `apps/api/Persistence/Migrations/20261119140505_ManagedEnrollments01.cs:115` (`BackfillSql`) | `ManagedEnrollmentsMigrationTests.H1_Backfill_AsARoleThatDoesNotOwnTheTables_StillEnrollsTheDeliveredPlans` (PostgreSQL) |
| H2 | Media (decisión D2) | Confirmado con matiz | `apps/api/Marketplace/ManagedPlanEnrollments.cs:289-299` (`Confirm`), `ManagedServicePlans.cs:18-23` (`Covers`) | `ManagedBillingTimeEdgeTests.H2_ConfirmingInNovember_…` |
| H3 | Alta con `ChargeFrozenPercent` (sin efecto con el valor por defecto) | **Confirmado** | `ManagedPlanEnrollments.cs:305-309` (`EndFor`), `ManagedPlanEnrollmentEndpoints.cs:99-102`, `ManagedPlanEnrollments.cs:273-276` (`ChargedInAsync`), `:239` (`StartForNewPlanAsync`) | `ManagedBillingTimeEdgeTests.H3_ChargeFrozenPercent_EndingALegacyPlan_…` |
| H4 | Media (decisión D3) | **Confirmado** | `ManagedServicePlans.cs:187-188` (`AttributeBases`: dueño = el plan que empezó último) | `ManagedBillingTimeEdgeTests.H4_NextPeriod_…`, `NceAnnualChargeBilledInTheOldPlansLastMonth_…` |
| H5 | Baja (decisión) | Comportamiento actual | `ManagedPlanEnrollments.cs:77-90` (meses UTC) | `ChargeOnThe1stBetween0And6Utc_…` |
| H6 | Media | Comportamiento actual | `ManagedPlanEnrollments.cs:312` (`EndOfMonth(now)` en UTC) | `EndingOnTheLastEveningOfTheMonthInGuatemala_…` |
| H7 | Media (decisión) | Comportamiento actual | `ManagedServicePlans.cs` (`BuildStatementLines`: base ≤ 0 no agrega línea) | `CreditNotes_…` |
| H8 | Media | Comportamiento actual | `apps/api/Domain/Billing.cs:150-154` (`BillingCategories.Classify` por nombre) | `ManagedBillingInvariantTests.H8_ClassificationByName_…` |
| H9 | Baja | Comportamiento actual | `ManagedServicePlans.cs:18-23` (cargo sin fechas cuenta para todo plan vigente) | propiedades I1/I2 (generan cargos sin fechas) |
| H10 | Baja (decisión) | Comportamiento actual | `ManagedPlanEnrollment.StartsAt` («a whole period: there is no prorating») | `Prorations_…`, `PlanEndedMidMonth_…` |

### H1. El *backfill* inserta 0 filas si el rol no es dueño de `provisioning_operations` (corregido)

- **Causa**: `provisioning_operations` tiene Row-Level Security (`ENABLE`, sin `FORCE`). El dueño la salta; cualquier otro
  rol (una identidad de migración distinta del dueño, o el script corrido a mano) ve 0 operaciones porque la sesión no
  trae `app.is_system` ni `app.is_partner`. El `INSERT … SELECT` no falla: inserta 0 filas y la migración se marca aplicada,
  así que los planes entregados antes de MANAGED-02 quedarían sin inscripción y sin cobro, en silencio.
- **Corrección**: `BackfillSql` empieza con `SELECT set_config('app.is_system', 'on', true);`, el mismo ajuste que usan los
  trabajos en segundo plano. Es local a la transacción (la de la migración, o la transacción implícita del lote de dos
  sentencias cuando se corre a mano), así que no queda activo en la sesión. Para el dueño no cambia nada.
- **Prueba**: con un rol nuevo que no es dueño (solo `SELECT` en las tablas de origen y `SELECT, INSERT` en
  `managed_plan_enrollments`), la sentencia sin el ajuste inserta 0 filas (el error reproducido); la de la migración inserta
  la inscripción `PendingConfirmation`/`Backfill` al 15 % congelado, una sola vez al repetirla; y en la misma sesión, la
  sentencia siguiente vuelve a estar sujeta a RLS (ve 0 operaciones). La prueba existente (dueño, Down/Up) sigue en verde.
- **Criterio de aceptación**: corrida por un rol que no es dueño, la migración inscribe los mismos planes que corrida por el
  dueño; el ajuste no sobrevive a la transacción.
- No verificado: la migración completa (`CREATE TABLE` incluido) corrida por un rol no dueño; requiere privilegios de DDL y
  `REFERENCES` que no forman parte del despliegue actual (el dueño migra).

### H2. «Confirmar» empieza a cobrar «un mes tarde»: confirmado con matiz

- **Qué pasa**: confirmar el 10-nov deja `StartsAt` = 1-nov 00:00 UTC. El estado de cuenta que se prepara en noviembre
  con los cargos de **octubre** (Azure a mes vencido o cualquier cargo con fechas de octubre) no lleva honorario; el primero
  aparece en la factura siguiente. En cambio, un cargo con fechas de **noviembre** (una licencia facturada por adelantado)
  sí se cobra en la factura de noviembre, completo aunque se confirmó el día 10.
- **Juicio**: no es un error de cálculo. Cobrar los cargos de octubre sería exactamente el cobro retroactivo que D2 prohíbe
  (I3). Es «un mes tarde» solo si el negocio espera que la confirmación cobre el estado de cuenta que se está preparando.
- **Criterio de aceptación**: D2 está confirmada (`PendingConfirmation`, 19-nov-2026); falta precisar si confirmar en el mes M cobra los cargos del periodo M (actual) o también el
  estado de cuenta en preparación (periodo M-1); la prueba `H2_…` se ajusta a esa frase.

### H3. Con `ChargeFrozenPercent`, «Finalizar» un plan heredado ignora D1: confirmado

- **Qué pasa**: con `LegacyPurchases = ChargeFrozenPercent` un plan `PendingConfirmation` de origen `Backfill` **sí se
  cobra**, pero `EndFor` trata todo plan no `Active` como «nunca cobrado»: termina *ahora* y el endpoint lo pasa a `Ended`.
  `ChargedInAsync` solo lee `Active` y `PendingConfirmation`, así que deja de cobrarse de inmediato: ni los cargos del mes en
  curso ni los del mes anterior cuyo estado de cuenta aún no se generó. Un plan `Active` finalizado en el mismo instante
  termina el 30-nov 23:59:59 y noviembre se cobra. Además `StartForNewPlanAsync` (D3) solo mira planes `Active`, así que un
  plan nuevo de la línea empieza al entregarse y no en el periodo siguiente.
- **Impacto**: ingreso no cobrado (el honorario de hasta dos meses por plan heredado). Solo con `ChargeFrozenPercent`; con el
  valor por defecto (`PendingConfirmation`) ese plan nunca se cobró y terminarlo ahora es correcto.
- **Criterio de aceptación**: con `ChargeFrozenPercent`, finalizar un plan `Backfill` pendiente sigue D1 (fin de mes o fecha
  elegida), se sigue cobrando hasta su `EndsAt` y cuenta como plan «en curso» para D3; con `PendingConfirmation` no cambia.

### H4. NextPeriod con cargos por aniversario depende de cuándo se regenera el borrador: confirmado

- **Qué pasa**: plan viejo 10 % hasta el 31-oct; el nuevo 25 % se entrega el 22-oct y con NextPeriod empieza el 1-nov. Un
  cargo por aniversario 15-oct → 14-nov solapa los dos. El mismo borrador da **10,00** si se generó el 21-oct (antes de la
  entrega) y **25,00** si se regenera el 23-oct, porque `AttributeBases` asigna el cargo al plan que empezó último entre los
  que lo cubren. Aprobar el borrador congela el que haya salido. Los cargos alineados al mes calendario no se ven afectados.
- **Criterio de aceptación**: para un mismo conjunto de cargos, el honorario de un estado de cuenta no depende del momento
  en que se genera; con NextPeriod, un cargo que empieza antes del `StartsAt` del plan nuevo lo cobra el plan vigente en su
  `ChargeStartDate` (o la regla que el negocio fije para este caso dentro de D3).

### H5 a H10 (comportamiento actual, para decidir)

- **H5** El modelo no tiene zona horaria del cliente: todos los meses son UTC. Coincide con la factura de Microsoft. Criterio:
  el negocio confirma que los meses son UTC, o se agrega la zona del cliente y las pruebas de borde se reescriben con ella.
- **H6** «Finalizar» (D1 fin de mes) después de las 18:00 del último día en Guatemala ya es el mes siguiente en UTC: el plan
  termina a fin del **mes siguiente** y ese mes se cobra completo. Criterio: la consola muestra la fecha de fin antes de
  confirmar (ya la devuelve `endOfCurrentMonth`) o «mes en curso» se calcula en la zona del partner.
- **H7** Una nota de crédito que deja la base en 0 o negativa no agrega línea: el honorario cobrado antes sobre el cargo
  reembolsado no se devuelve. Criterio: el negocio decide si el honorario se acredita (línea negativa) o no.
- **H8** `BillingCategories.Classify` considera Azure todo producto cuyo nombre contenga «Azure» (p. ej. Azure Information
  Protection, una licencia): entra en la base del plan de Azure y no en la de Microsoft 365. Criterio: clasificar por
  `ProductId` del plan de Azure (y lista explícita), con prueba por producto.
- **H9** Un cargo sin ninguna fecha cuenta para todo plan vigente en el periodo del estado de cuenta (la conciliación NCE
  siempre trae fechas). Criterio: confirmar que no llegan cargos sin fecha o atribuirlos por el periodo de la factura.
- **H10** El plan no se prorratea: uno entregado el 20-oct cobra el cargo completo de octubre. Criterio: el negocio confirma
  «periodo completo» (es lo que documenta `StartsAt`).

## Pruebas de mutación (Stryker.NET)

Corrida por archivo, concurrencia 1, `tests/CspCommerce.Api.Tests/stryker-config.json`.

| Archivo | Inicial | Final |
| --- | --- | --- |
| `ManagedServicePlans.cs` | 62,09 % (95/153) | 90,85 % (139/153) |
| `ManagedPlanEnrollments.cs` | 52,54 % (62 muertos, 35 sobrevivientes, 21 sin cobertura) | 55,08 % (65 muertos, 33 sobrevivientes, 20 sin cobertura) |

Pruebas añadidas: `ManagedServicePlansMutationTests.cs` (4) y 3 en `ManagedServicePlansTests.cs`.

Sobrevivientes en `ManagedServicePlans.cs`:
- Equivalentes: L96 ×2 (base o % igual a 0) y L123 (filtro de inquilino para clientes).
- Presentación: L53 y L59 (insignia «Popular»).
- Prueba faltante: L124 y L127 (líneas heredadas o snapshot distinto) y L162 (formato N2 con miles).

Sobrevivientes en `ManagedPlanEnrollments.cs`:
- Equivalentes: L247 ×2, L295, L319, y probablemente L277/L280.
- Prueba faltante:
  - aislamiento por organización en reservas (L118, L191-194);
  - liberación de reservas (L123, L131, L137, L188, L206, L216);
  - L176 y L241.
- Sin cobertura: la carrera del índice único (L101-107, L194-222, L255). Requiere una prueba concurrente en PostgreSQL.
