# Runbook de operación

Entorno dev: RG `rg-csp-commerce-hub-dev` (eastus2), PostgreSQL en centralus. Los comandos usan Azure CLI con un usuario que tenga acceso al RG.

## Despliegue y rollback

```bash
gh workflow run deploy-dev.yml -R personal-org-all/csp-commerce-hub --ref main
```

**Rollback** (Container Apps guarda las revisiones; el modo es Single, así que se reactiva la anterior):

```bash
az containerapp revision list -g rg-csp-commerce-hub-dev -n ca-cspch-dev-api -o table
az containerapp revision activate -g rg-csp-commerce-hub-dev -n ca-cspch-dev-api --revision <revision-anterior>
```

> Las migraciones de EF son solo hacia adelante. Antes de volver a una imagen anterior a una migración, confirma que el esquema nuevo es compatible (hasta ahora todas fueron aditivas o renombres) o restaura la base de datos.

## Salud y diagnóstico

| Señal | Dónde |
|-------|-------|
| `GET /health` (proceso vivo) y `GET /health/ready` (BD) | API |
| Alertas: 5xx > 10 en 5 min, > 3 reinicios en 15 min, CPU de PostgreSQL > 80 % | Action group `ag-cspch-dev` → Owners de la suscripción |
| Logs | Log Analytics → `ContainerAppConsoleLogs_CL` (JSON con `CorrelationId`) |
| Llamadas a Partner Center y Graph | App Insights → `AppDependencies` |

Consultas útiles (Log Analytics):

```kusto
// Errores del API en la última hora
ContainerAppConsoleLogs_CL
| where ContainerAppName_s == "ca-cspch-dev-api" and Log_s has "\"LogLevel\":\"Error\""
| project TimeGenerated, Log_s | order by TimeGenerated desc

// Throttling o errores de Partner Center
AppDependencies | where Target has "partnercenter" and ResultCode !in ("200","201","202")
| summarize count() by ResultCode, bin(TimeGenerated, 15m)
```

## Procedimientos

### Sync de Partner Center atascada o interrumpida

- Tras un reinicio, la recuperación al arrancar marca como `Failed` las syncs que estaban en `Pending` o `Running` ("Interrupted by an application restart").
- Vuelve a lanzarla desde el portal (*Partner Center*). Las syncs son idempotentes.
- La sync de suscripciones de los 878 clientes tarda unos 45 minutos (secuencial, unos 4 s por cliente). El API debe tener al menos una réplica (`apiMinReplicas = 1`).

### Operación de aprovisionamiento en `NeedsReconciliation`

Significa que un `PATCH` (cambio de cantidad o cancelación) quedó con **resultado desconocido**: hubo un reinicio o un error de red mientras estaba en curso.

1. En el portal, abre el pedido → *Aprovisionamiento*, y anota la suscripción de Partner Center.
2. En Partner Center (o con la sync de suscripciones), verifica si el cambio se aplicó.
3. **No reintentes** si ya se aplicó. Si no se aplicó, crea un pedido nuevo con el cambio.

Una **compra** interrumpida queda `Failed` y **se puede reintentar sin riesgo**: el reintento hace checkout del mismo carrito (idempotente). Ten en cuenta que los carritos expiran a los 7 días.

### Ingesta de facturación fallida

- Mira el error en *Facturación*. Si el manifest expiró (410), vuelve a ingerir.
- La reingesta reemplaza las líneas de esa factura.
- No se permite reingerir una factura que ya tiene estados de cuenta aprobados.

### Escrituras en Partner Center (modo)

| Variable del environment | Efecto |
|--------------------------|--------|
| `PARTNER_CENTER_WRITE_MODE=Disabled` | Desactiva el aprovisionamiento |
| `PARTNER_CENTER_WRITE_MODE=DryRun` | Solo simula: valida y registra el payload sin enviarlo |
| `PARTNER_CENTER_WRITE_MODE=Live` | Envía de verdad. Requiere también `PARTNER_CENTER_WRITE_TENANT_IDS` y `PARTNER_CENTER_ATTESTATION_ACCEPTED=true` |
| `PARTNER_CENTER_AUTO_PROVISION=true` | PROV-AUTO-01: al aprobar el partner, el pedido se aprovisiona solo, únicamente para tenants que cumplen todo lo anterior. Por defecto `false` (manual) |
| `PARTNER_CENTER_AUTO_PROVISION_MAX_ORDER_AGE_HOURS=24` | PROV-AUTO-02: el automático solo toma pedidos enviados hace menos de estas horas y después de activar el flag; el resto queda para el aprovisionamiento manual |
| `PARTNER_CENTER_ALLOW_ACTIVE_PORTALS=true` | PROV-AUTO-03: activar el portal de autoservicio de un cliente lo autoriza para escrituras reales (allowlist efectiva = `PARTNER_CENTER_WRITE_TENANT_IDS` + organizaciones activas con portal activo); suspender el portal lo retira. Resto de guardas igual. Por defecto `false` (en `deploy-dev` `true`). Revertir: `false` |
| `PARTNER_CENTER_SELF_SERVICE_CANCEL_MAX_QTY=100` | PROV-AUTO-03: con ejecución directa, cancelar una suscripción de hasta N licencias se aplica de inmediato; con más, espera al partner. Por suscripción. `0` = toda cancelación espera al partner (reemplaza a `SelfServiceDirectCancellation`). Por defecto `100` |
| `PARTNER_CENTER_SELF_SERVICE_DIRECT=true` | SYNC-ONLINE-01: lo que confirma el administrador del cliente se aplica en Microsoft sin la revisión del partner, con las mismas guardas. Por defecto `false` (en `deploy-dev` `true`). Revertir: `false` |
| `PARTNER_CENTER_SUBSCRIPTION_SYNC_MINUTES=15` | SYNC-ONLINE-01: sincronización automática de suscripciones (solo lectura); `0` la apaga. Ver `docs/integrations/ONLINE-SYNC.md` |

Cualquier cambio de estas variables se aplica al volver a desplegar.

## Backup y restauración (PostgreSQL Flexible)

- **Backups automáticos** con PITR de 7 días (`backupRetentionDays: 7`), sin redundancia geográfica (dev).
- **RPO**: unos 5 minutos (PITR). **RTO**: unos 30–60 minutos (crear un servidor restaurado y apuntar el API).

Procedimiento:

```bash
# 1. Restaurar a un servidor NUEVO en un punto en el tiempo (no sobrescribe el original)
az postgres flexible-server restore -g rg-csp-commerce-hub-dev \
  --name psql-cspch-dev-restore-<fecha> --source-server psql-cspch-dev-nrqyiwg7 \
  --restore-time "2026-10-20T15:00:00Z"
```

2. Configurar el administrador Entra del servidor restaurado con la identidad `id-cspch-dev-api` (igual que en `modules/postgres-admin.bicep`) y la regla de firewall `AllowAzureServices`.
3. Cambiar `ConnectionStrings__Postgres` (`Host=`) en la Container App, o redesplegar con el nombre del servidor, y verificar que `/health/ready` responde 200.
4. Cuando el servicio esté estable, retirar el servidor original.

> **Simulacro pendiente**: el procedimiento no se ha ejecutado todavía. Hay que hacer un simulacro trimestral y anotar aquí el RTO medido.

## Contactos y escalamiento

- Plataforma: PlatformAdmin del portal.
- Microsoft Partner Center: soporte del partner (ID 2502158).


## Base de datos con mínimo privilegio (hallazgo H11)

Con `databaseLeastPrivilege=true` (por defecto en prod):

- La identidad `id-cspch-<env>-dbadmin` es la administradora Entra de PostgreSQL.
- El job `job-cspch-<env>-migrate` (la imagen de la API con `--migrate-only`) aplica las migraciones y da a `id-cspch-<env>-api` solo `SELECT/INSERT/UPDATE/DELETE`.
- La API arranca con `Database__MigrateOnStartup=false`.
- `deploy-prod.yml` ejecuta el job, espera a que termine y reinicia la revisión de la API.

**Dev sigue en el modo anterior**: la API es administradora y dueña de las tablas. Para pasar dev al nuevo modo hay que cambiar el dueño de todos los objetos. En PostgreSQL 16, un administrador Entra no puede hacer `REASSIGN OWNED` sobre roles que no creó, así que el cambio seguro es **recrear la base de dev** en una ventana:

1. Exportar lo que se quiera conservar.
2. Borrar y recrear la base `cspch`.
3. Desplegar con `databaseLeastPrivilege=true`.
4. Ejecutar el job.
5. Volver a sincronizar Partner Center.

Requiere aprobación porque borra los datos de dev.
