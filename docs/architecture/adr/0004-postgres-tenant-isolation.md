# ADR 0004 — PostgreSQL + EF Core con aislamiento por filtros globales y Row-Level Security

- **Estado:** Aceptado · 2026-10-19 · Actualizado 2026-11-07 (RLS como segunda capa, Diagnóstico BE-03)

## Contexto
Se requiere aislamiento estricto entre 1000+ organizaciones cliente, con personal del partner que opera sobre todas.

## Opciones
1. Base de datos por cliente — aislamiento máximo, coste operativo alto.
2. Esquema por cliente — migraciones complejas a escala.
3. **Base compartida con discriminador y filtros globales de EF Core** — simple, escalable; requiere disciplina y pruebas.
4. **Row-Level Security de PostgreSQL** — defensa en profundidad, añade complejidad de sesión.

## Decisión
Opción 3 como barrera principal, con pruebas de aislamiento obligatorias por entidad, **y opción 4 como segunda capa** (activada en la migración `RowLevelSecurity`).

### Cómo funciona la RLS
- `RowLevelSecurityInterceptor` (un `DbConnectionInterceptor` registrado en `AppDbContext.OnConfiguring`) ejecuta, al abrir cada conexión y antes de cualquier comando, `set_config` con el llamante del contexto (`ICurrentUser`): `app.user_oid`, `app.tenant_id`, `app.is_home_tenant`, `app.is_partner` y `app.is_system`. Cada apertura fija todos los valores y Npgsql resetea la sesión (`DISCARD ALL`) al devolverla al pool, así que una conexión nunca arrastra al llamante anterior.
- `cspch_current_org_ids()` (función `SECURITY DEFINER`, propiedad del rol de migración) devuelve las organizaciones visibles con la misma regla de los filtros: membresía viva y, para un usuario de un tenant cliente, solo la organización de su propio tenant.
- Política `cspch_tenant_isolation` en `organizations`, `organization_memberships`, `customer_subscriptions`, `quote_requests`, `catalog_item_audiences`, `customer_prices`, `orders`, `provisioning_operations` y `customer_statements`: `cspch_rls_bypass() OR "OrganizationId" IN (SELECT cspch_current_org_ids())` (en `organizations`, por `"Id"`). Se aplica a lectura y escritura (`WITH CHECK` implícito), así que un cliente tampoco puede insertar filas en otra organización.
- Lecturas adicionales: un usuario ve sus propias membresías, y un usuario de un tenant cliente puede **leer** la organización de su tenant (lo necesita la solicitud de acceso de autoservicio antes de tener membresía).
- `outbox_messages` (notificaciones, BE-10): solo el worker (sistema) y el partner leen o actualizan; un usuario solo puede encolar eventos de sus organizaciones o de la organización de su tenant.
- `access_requests` (eliminada en ACCESS-AUTO-01): cada usuario solo veía y creaba las suyas. `reconciliation_lines` (costos del partner): solo partner y sistema.
- Sin ajustes de sesión (una conexión cruda sin interceptor) no se ve nada: falla cerrado.

### Exenciones explícitas
- **Rol de migración:** es el dueño de las tablas y la RLS está en `ENABLE` (no `FORCE`), así que el dueño no está sujeto a las políticas. Por eso la API **debe** conectarse con un rol distinto y sin DDL (`Database:ApplicationRole`, `databaseLeastPrivilege=true` en Bicep, activo por defecto). Si la API se conecta como dueño o superusuario, la RLS no aplica y solo quedan los filtros de EF.
- **Jobs en segundo plano:** usan `SystemActor`, que fija `app.is_system=on` (`ICurrentUser.IsSystem`) y ve todas las organizaciones, igual que hoy con los filtros. El personal del partner fija `app.is_partner=on`.
- La RLS protege contra errores del código de la aplicación (SQL crudo, `ExecuteUpdate`, `IgnoreQueryFilters`), no contra una aplicación comprometida: el rol de la API puede fijar cualquier ajuste de sesión.
- SQLite (pruebas locales) no tiene RLS; el interceptor no hace nada allí.

### Pruebas
- En el job `api-postgres` del CI, la suite completa corre con la API conectada como un rol sin privilegios de dueño (`cspch_test_app`), así que la RLS está activa en todas las pruebas. `RowLevelSecurityTests` verifica que SQL crudo, `IgnoreQueryFilters` y `ExecuteUpdate` sin filtro no ven ni tocan otra organización, que no se puede insertar en otra organización, que una conexión sin llamante no ve nada y que toda tabla con `OrganizationId` tiene RLS activa.
- `IgnoreQueryFiltersArchitectureTests` analiza el IL de la API y falla si aparece `IgnoreQueryFilters()` fuera de la lista permitida (unicidad global del tenant al crear organizaciones, reemplazo de la lista de precios y alta de solicitud de acceso).

## Consecuencias
Los roles de cliente se resuelven por membresía en BD (no por claims), lo que permite que un usuario pertenezca a varias organizaciones. Cada apertura de conexión cuesta un `SELECT set_config(...)` adicional. Una tabla nueva con `OrganizationId` necesita su política en su propia migración (la prueba de cobertura falla si falta). Las políticas existentes no se editan: se cambian con una migración nueva. `IgnoreQueryFilters()` solo se permite en la lista de la prueba de arquitectura y debe revisarse en code review.
