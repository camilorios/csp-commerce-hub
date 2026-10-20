# Backlog técnico inicial

Prioridad: P0 bloqueante · P1 sprint siguiente · P2 posterior.

| ID | P | Sprint | Ítem | Criterio de aceptación |
|----|---|--------|------|------------------------|
| SEC-01 | P0 | 1 | Autenticación Entra ID (JWT bearer) en API y OIDC en web | Endpoints `/api/**` devuelven 401 sin token; pruebas |
| SEC-02 | P0 | 1 | RBAC (PlatformAdmin, PartnerOperator, CustomerAdmin, CustomerUser, FinanceAnalyst) | Matriz de permisos documentada y probada |
| SEC-03 | P0 | 1 | Aislamiento por tenant (filtros globales EF + autorización por cliente) | Prueba: usuario de cliente A no lee datos de B |
| SEC-04 | P1 | 1 | Rol personalizado mínimo para identidad OIDC de despliegue (sustituir Contributor) | what-if y despliegue con rol mínimo |
| SEC-05 | P1 | 1 | Logging estructurado sin tokens ni PII; rate limiting | Prueba de redacción; política de rate limit |
| SEC-06 | P1 | 1 | Escaneo de imágenes (Trivy) y CodeQL en CI | Job falla con hallazgos críticos |
| SEC-07 | P2 | 1 | Resolver GHSA-vfj7-8cjw-p6xm (dev-only) cuando exista fix upstream | `npm audit` limpio |
| DATA-01 | P0 | 1 | PostgreSQL + EF Core, migraciones, concurrencia optimista, auditoría, soft delete | Migración aplicada en Testcontainers |
| OBS-01 | P1 | 1 | OpenTelemetry → Application Insights, correlation IDs, health checks liveness/readiness | `/health/ready` verifica BD |
| INF-01 | P1 | 1 | Bicep: PostgreSQL Flexible Server, App Insights, Service Bus, identidades gestionadas | `what-if` revisado |
| INF-02 | P1 | 1 | Bicep: Container Apps API y Web | what-if |
| INF-03 | P1 | 1 | Presupuesto y alertas (≤ 1000 USD suscripción) | Budget con alertas 50/80/100 % |
| INF-04 | P1 | 1 | Estimación de costo mensual antes de desplegar | Documento aprobado |
| INF-05 | P2 | 2 | Container Apps Environment sin shared key | — |
| CI-01 | P1 | 1 | Environment `dev` protegido con revisores; deploy con smoke test | Ejecución manual verificada |
| CI-02 | P1 | 1 | Workflow de despliegue del frontend | — |
| PC-01 | P0 | 2 | Cliente REST Partner Center (MSAL, reintentos con backoff, 429, paginación, correlation ID) | Pruebas con mocks |
| PC-02 | P1 | 2 | Sincronización de clientes, catálogo y suscripciones (solo lectura) | Idempotente; pruebas |
| PC-03 | P1 | 3 | Mover cola de sync a Service Bus; recuperar runs huérfanos al arrancar | Prueba de reinicio |
| PC-04 | P2 | 3 | Paralelismo acotado en sync de suscripciones (1000+ clientes) | Prueba de carga con simulador |
| PC-05 | P1 | 3 | ~~Validación en vivo con app registrada~~ **Hecho 2026-10-19** (878 clientes, 8 suscripciones de prueba, 223 productos) | — |
| PC-06 | P1 | 4 | Guatemala: país GT en catálogo/organizaciones y moneda GTQ (hoy CO/COP) | Precios en GTQ |
| MKT-01 | P1 | 3 | Catálogo interno, precios por cliente, márgenes, carrito, borradores y aprobaciones | Compras deshabilitadas por feature flag |
| NCE-01 | P1 | 4 | Ciclo de vida NCE con reglas validadas (ventana de cancelación, upgrades, renovación) | Requiere autorización explícita para escrituras reales |
| BIL-01 | P1 | 5 | ADR de motor de facturación (Kill Bill vs ERPNext vs nativo) | ADR aprobado |
| BIL-02 | P1 | 5 | Ingesta de uso Azure, conciliación, USD/COP con TRM y fecha efectiva | Pruebas de conciliación |
| BIL-03 | P2 | 5 | Contratos de integración ERP y proveedor tecnológico DIAN | Sin afirmar cumplimiento DIAN hasta validación |
| OPS-01 | P2 | 6 | Pruebas de carga (1000+ clientes), backup/restore, runbook | Evidencia |
