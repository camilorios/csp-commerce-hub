# Arquitectura de la solución: CSP Commerce Hub

Plataforma de comercio **Microsoft CSP Direct Bill** para el partner de Guatemala (USD): sincroniza clientes y suscripciones desde Partner Center, ofrece un marketplace B2B con autoservicio para cada cliente, aprovisiona NCE con controles de seguridad, re-factura a partir de la conciliación de Microsoft e integra un ERP y FEL por contrato.

## Contexto

```mermaid
flowchart LR
  PU[Personal del partner<br/>tenant del partner] -->|Entra ID| WEB
  CU[Usuarios de clientes<br/>tenants propios] -->|Entra ID multi-tenant| WEB
  WEB[Portal Next.js] -->|Bearer token| API[API ASP.NET Core .NET 10]
  API --> PG[(PostgreSQL)]
  API -->|solo lectura + escrituras con compuertas| PC[Partner Center REST v1]
  API -->|conciliación facturada v2| GR[Microsoft Graph billing]
  API -.contrato.-> ERP[ERP p. ej. ERPNext]
  API -.contrato.-> FEL[Certificador FEL SAT]
  API --> AI[App Insights / Log Analytics]
```

## Módulos (monolito modular, ADR 0001)

| Módulo | Responsabilidad | Código |
|--------|-----------------|--------|
| Identidad y acceso | JWT de Entra, multi-tenant estricto, RBAC, acceso automático de Administradores globales (ACCESS-AUTO-01) | `Security/` |
| Organizaciones | Clientes (tenants), membresías | `Organizations/` |
| Partner Center | Cliente REST, sync de lectura, guard de escritura, reglas NCE | `PartnerCenter/` |
| Marketplace | Catálogo interno, precios, pedidos y aprobaciones | `Marketplace/` |
| Aprovisionamiento | Ejecución NCE idempotente (DryRun/Live) | `Provisioning/` |
| Facturación | Ingesta de conciliación, re-facturación, estados de cuenta, ERP/FEL | `Billing/` |
| Operación | Recuperación al arrancar, salud, cabeceras de seguridad | `Operations/`, `Program.cs` |

Los procesos largos (syncs, aprovisionamiento, ingesta) corren en **workers en proceso** con colas en memoria. Cada trabajo se persiste antes de encolarse, y la recuperación al arrancar cierra el trabajo que un reinicio interrumpió. La evolución prevista es Azure Service Bus con un worker dedicado (PC-03).

## Datos

PostgreSQL con EF Core 10. Las migraciones se aplican al arrancar en dev; en producción hay un paso de release.

- **Aislamiento por tenant** con filtros globales de EF y coincidencia del tenant del token (ADR 0004 y 0005).
- **Auditoría** en la misma transacción.
- **Soft delete** y **concurrencia optimista**.

Detalle en [DATA-MODEL.md](DATA-MODEL.md).

## Despliegue

Azure Container Apps (API y web), ACR, PostgreSQL Flexible (centralus, autenticación solo Entra), Key Vault, App Insights, presupuesto y alertas. Todo en Bicep (`infra/main.bicep`) y GitHub Actions con OIDC. Ver [AZURE-DEPLOYMENT.md](../deployment/AZURE-DEPLOYMENT.md).

## Decisiones (ADR)

[0001 monolito modular](adr/0001-modular-monolith.md) · [0002 sin código del Storefront](adr/0002-no-upstream-code-reuse.md) · [0003 motor de facturación](adr/0003-billing-engine.md) · [0004 aislamiento en PostgreSQL](adr/0004-postgres-tenant-isolation.md) · [0005 acceso multi-tenant de clientes](adr/0005-customer-access-multitenant.md)

## Documentos relacionados

- **Seguridad**: [SECURITY-ARCHITECTURE.md](SECURITY-ARCHITECTURE.md) · [THREAT-MODEL.md](THREAT-MODEL.md)
- **Integraciones**: [PARTNER-CENTER.md](../integrations/PARTNER-CENTER.md) · [NCE-LIFECYCLE.md](../integrations/NCE-LIFECYCLE.md) · [MARKETPLACE.md](../integrations/MARKETPLACE.md) · [BILLING-AND-FEL.md](../integrations/BILLING-AND-FEL.md)
- **Portal**: [PORTAL.md](PORTAL.md)
- **Operación**: [RUNBOOK.md](../operations/RUNBOOK.md) · [PRODUCTION-READINESS.md](../operations/PRODUCTION-READINESS.md)
