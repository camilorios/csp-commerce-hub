# Estrategia de pruebas

| Nivel | Herramienta | Dónde corre |
|-------|-------------|-------------|
| Integración API | xUnit + `WebApplicationFactory` | Local (SQLite en memoria) y CI |
| Integración con BD real | Misma suite con `CSPCH_TEST_POSTGRES` | CI (servicio PostgreSQL 17, migraciones aplicadas) |
| Frontend | ESLint, `tsc`, Vitest (`pool: 'vmThreads'`, jsdom), `next build` | Local y CI |
| End-to-end + accesibilidad | Playwright + `@axe-core/playwright` contra la API real y PostgreSQL con el inicio de sesión simulado | Local y CI (job `e2e`, reporte HTML como artefacto `playwright-report`) |
| Infraestructura | `az bicep build` / `lint` | CI |

## Principios

- Autenticación simulada con `TestAuthHandler`, que emite los mismos claims que Entra (`oid`, `roles`) mediante cabeceras `X-Test-User` / `X-Test-Roles`. Solo se registra en las pruebas.
- **Nunca** datos reales de clientes; IDs aleatorios por prueba.
- Partner Center siempre simulado en CI (Sprint 2).
- Cada regla de negocio crítica tiene una prueba: aislamiento de tenant, RBAC por operación, validación, unicidad, concurrencia, soft delete y auditoría.
- SQLite valida comportamiento; PostgreSQL en CI valida migraciones y SQL real.

- E2E (Diagnóstico 4.6): la API corre en `Development` con `Auth:Mode=Dev` y la semilla de demostración; el portal con `next dev` y `PORTAL_AUTH_MODE=test`. Flujos mínimos en `apps/web/e2e/flows.spec.ts`: catálogo → agregar → carrito → enviar; pedido de un usuario no administrador → aprobación de la administradora; reducción fuera de la ventana de cancelación bloqueada (UI y API); aprobación del partner. `a11y.spec.ts` pasa axe (WCAG 2.x A/AA) por cada página del cliente y de la consola; cualquier violación `serious` o `critical` hace fallar la corrida.
- La API solo usa PostgreSQL en tiempo de ejecución (Npgsql), así que el E2E corre contra PostgreSQL real, no SQLite ni MSW.

## Ejecutar

```bash
dotnet test CspCommerceHub.slnx
cd apps/web && npx vitest run

# E2E: necesita un PostgreSQL 17 vacío (lo migra y siembra la API); levanta API y portal por su cuenta.
cd apps/web && npx playwright install chromium
E2E_POSTGRES="Host=localhost;Port=5432;Database=cspch_e2e;Username=cspch;Password=<local>" npm run e2e
npm run e2e:report
```

Variables opcionales: `E2E_API_PORT` (5190), `E2E_WEB_PORT` (3190), `E2E_CHROMIUM_PATH` (Chromium del sistema, p. ej. en linux-arm64). Si hay un proxy HTTP en el entorno, define `NO_PROXY=localhost,127.0.0.1`. Los flujos mueven los mismos pedidos de un estado a otro: usa una base nueva en cada corrida.
