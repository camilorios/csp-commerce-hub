# Preparación para producción (Sprint 6)

Estado al 2026-11-07. ✅ = hecho y verificado · 🟡 = hecho, pendiente de validar · ❌ = pendiente.

## Seguridad

| Control | Estado | Nota |
|---------|--------|------|
| Entra ID, RBAC, aislamiento por tenant, multi-tenant estricto | ✅ | ADR 0004/0005, con pruebas y mutaciones de control |
| Sin secretos (OIDC, identidades administradas, PostgreSQL solo Entra) | ✅ | |
| Cabeceras de seguridad en el API (CSP `default-src 'none'`, HSTS, nosniff, DENY) | ✅ | prueba automatizada |
| Cabeceras en el portal (CSP, HSTS, `frame-ancestors 'none'`, Permissions-Policy) | ✅ | prueba automatizada. CSP por petición en `proxy.ts`: `script-src` con *nonce* y `'strict-dynamic'`, sin `'unsafe-inline'`; `connect-src` fijado al origen exacto de `PORTAL_API_BASE_URL` (sin comodines). `style-src` mantiene `'unsafe-inline'` por los estilos en línea (color de marca, `next/font`) |
| Rate limiting por usuario o IP | ✅ | verificado bajo carga: 120/min por IP, el resto 429 |
| Analizadores de seguridad .NET (`AnalysisModeSecurity=All`) en el build | ✅ | 2 hallazgos corregidos o justificados |
| Escaneo de imágenes (Trivy) y auditoría de dependencias en CI; Dependabot | ✅ | Dependabot agrupa minor/patch de npm y NuGet y todas las Actions en un PR por ecosistema, con 7 días de espera (`cooldown`); los majors llegan por separado |
| Análisis estático (SAST) | ✅ | Semgrep OSS en CI (`p/default`, `p/csharp`, `p/typescript`): falla con hallazgos ERROR y sube el SARIF como artefacto `semgrep-sarif` |
| CodeQL | ❌ | el repositorio privado requiere GitHub Advanced Security; activarlo si hay licencia (Semgrep cubre el SAST mientras tanto) |
| Acciones de GitHub fijadas por SHA | ❌ | Semgrep lo reporta como WARNING (`github-actions-mutable-action-tag`); hoy se usan tags `@vN` |
| App dedicada de mínimo privilegio para Partner Center/Graph | ❌ | hoy se usa la app compartida `45a107f5`, con permisos amplios de Graph |
| Identidad de despliegue dedicada con alcance solo al RG | ❌ | hoy es la compartida `id-csp-`, con Contributor en la suscripción (SEC-04) |
| Red privada (PostgreSQL y Key Vault con private endpoints; Container Apps con VNet) | ❌ | **implica recrear el Container Apps Environment**: requiere aprobación y una ventana |
| Revisores obligatorios en los environments `dev` y `prod` | ❌ | configurarlo en GitHub |

## Operación y confiabilidad

| Control | Estado | Nota |
|---------|--------|------|
| Health checks (liveness y readiness con BD) y probes | ✅ | |
| Recuperación del trabajo interrumpido al arrancar | ✅ | prueba automatizada (idempotente) |
| Alertas (5xx, reinicios, CPU de PostgreSQL) y presupuesto | 🟡 | en Bicep; se aplican en el próximo despliegue |
| Runbook, rollback y procedimientos | ✅ | [RUNBOOK.md](RUNBOOK.md) |
| Backup PITR de 7 días | ✅ | configurado |
| Simulacro de restauración | ❌ | procedimiento escrito, sin ejecutar |
| Colas durables (Service Bus) y worker dedicado | ❌ | PC-03; permitiría volver a `minReplicas=0` |
| Geo-redundancia y alta disponibilidad de PostgreSQL | ❌ | decisión de costo para producción |

## Rendimiento y escala (más de 1000 clientes)

| Medición | Resultado |
|----------|-----------|
| Sync de clientes (real, 878) | correcta; segundos |
| Sync de suscripciones (real, 878 clientes) | **unos 42 minutos**, porque es secuencial y Partner Center tarda unos 4 s por cliente (p95). Cuello de botella: **paralelismo acotado (PC-04)** |
| Sonda de carga en `/health/ready` (10 conexiones, 30 s, desde 1 IP) | 1.069 req/s atendidas, **31.841 limitadas (429)** con p95 de 33 ms. Solo valida el limitador. |
| Prueba de capacidad autenticada (catálogo, pedidos) | ❌ | requiere varios tokens o un entorno de rendimiento con un límite más alto. Script: `tests/load/smoke-load.mjs <url> <concurrencia> <segundos> <token>` |

## Release

| Control | Estado |
|---------|--------|
| CI completa (formato, build, pruebas con SQLite y **PostgreSQL real**, lint, tsc, auditorías) | ✅ |
| Despliegue a dev manual con what-if, Trivy y smoke tests | ✅ |
| Release a producción (`deploy-prod.yml`): solo tags `vX.Y.Z` en `main` con CI verde, environment `prod` con aprobación, Trivy CRITICAL+HIGH | 🟡 creado, nunca ejecutado. Faltan la suscripción y el RG de prod, y el environment con revisores |
| Versionado semántico y CHANGELOG | 🟡 |

## Funcionalidad pendiente

- Primera escritura real en Partner Center sobre el cliente de prueba (requiere autorización).
- Certificador FEL y NIT de los clientes.
- Ingesta de facturación real: el permiso `PartnerBilling.Read.All` ya está concedido; falta `BILLING_ENABLED=true`. Mientras tanto, Finanzas carga el archivo de conciliación en la consola. La importación mensual automática se activa con `BILLING_AUTO_IMPORT_ENABLED=true` ([BILLING-AND-FEL.md](../integrations/BILLING-AND-FEL.md#importación-automática-mensual-desactivada-por-defecto)).
- Capacitación (LEARN-01): la API necesita salida HTTPS a `learn.microsoft.com` para el catálogo público de Microsoft Learn ([LEARNING.md](../integrations/LEARNING.md)).
- Estado GDAP de los clientes (GDAP-01): conceder el permiso de aplicación de Graph `DelegatedAdminRelationship.Read.All` con consentimiento de administrador y poner `GDAP_ENABLED=true` ([GDAP.md](../integrations/GDAP.md)). Mientras tanto la función está apagada y el portal no la muestra.
- Insight de licencias y uso (LICENSE-INSIGHT-01, fase 1): agregar a la app del portal los permisos de aplicación de Graph `Reports.Read.All`, `User.Read.All` y `Organization.Read.All` (`LICENSE_INSIGHT_PERMISSIONS=1` en los scripts), crear la credencial federada con la identidad de la API, pedir a cada cliente que vuelva a autorizar con el enlace adminconsent y poner `LICENSE_INSIGHT_ENABLED=true` ([LICENSE-INSIGHT.md](../integrations/LICENSE-INSIGHT.md)). Copilot se lee por defecto (`LICENSE_INSIGHT_INCLUDE_COPILOT=true`). Mientras tanto la función está apagada. La misma bandera enciende en la fase 2 la sección «Uso de licencias» del portal (solo Administrador global del cliente) y la vista por cliente de la consola.
- Activar el autoservicio multi-tenant: `scripts/enable-customer-self-service.sh`.
- Notificaciones: el outbox y los canales existen ([NOTIFICATIONS.md](../integrations/NOTIFICATIONS.md)); falta conceder `Mail.Send` (limitado al buzón remitente) y activar `notificationsEmailEnabled`, o configurar el webhook de Teams.
