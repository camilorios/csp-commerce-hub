# Modelo de amenazas inicial (STRIDE)

Alcance: plataforma objetivo (web, API, workers, PostgreSQL, Partner Center, Key Vault, CI/CD).

```mermaid
flowchart LR
  U[Usuario partner / cliente] -->|OIDC Entra ID| W[Web Next.js]
  W -->|JWT| A[API ASP.NET Core]
  A --> DB[(PostgreSQL)]
  A --> SB[[Service Bus]]
  SB --> WK[Workers]
  WK -->|App+User token MSAL| PC[Partner Center REST]
  A --> KV[Key Vault]
  WK --> KV
  GH[GitHub Actions] -->|OIDC| AZ[Azure RG dev]
```

| Amenaza | Activo | Mitigación prevista | Backlog |
|---------|--------|---------------------|---------|
| **S**poofing de usuarios | API | Entra ID, validación de issuer/audience | SEC-01 |
| **S**poofing del pipeline | Azure | OIDC con subject por environment, sin secretos | CI-01 |
| **T**ampering de pedidos | Órdenes | Idempotency keys, concurrencia optimista, aprobación previa | NCE-01 |
| **R**epudio de acciones sensibles | Auditoría | Audit trail inmutable con actor, tenant y correlation ID | DATA-01 |
| **I**nformation disclosure entre tenants | BD | Filtros por tenant + autorización a nivel de cliente + pruebas | SEC-03 |
| **I**nformation disclosure en logs | Telemetría | Redacción de tokens/PII | SEC-05 |
| **D**oS / throttling Partner Center | Integración | Backoff exponencial, colas, rate limiting propio | PC-01, SEC-05 |
| **E**levation of privilege | Despliegue | Rol mínimo, revisores obligatorios | SEC-04 |
| Compras CSP no autorizadas | Partner Center | Escrituras deshabilitadas por defecto; aprobación explícita | MKT-01, NCE-01 |

Estado actual: la API desplegable no tiene autenticación; no debe recibir datos reales.
