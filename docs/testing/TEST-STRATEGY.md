# Estrategia de pruebas

| Nivel | Herramienta | Dónde corre |
|-------|-------------|-------------|
| Integración API | xUnit + `WebApplicationFactory` | Local (SQLite en memoria) y CI |
| Integración con BD real | Misma suite con `CSPCH_TEST_POSTGRES` | CI (servicio PostgreSQL 17, migraciones aplicadas) |
| Frontend | ESLint, `tsc`, `next build` | CI |
| Infraestructura | `az bicep build` / `lint` | CI |

## Principios

- Autenticación simulada con `TestAuthHandler`, que emite los mismos claims que Entra (`oid`, `roles`) mediante cabeceras `X-Test-User` / `X-Test-Roles`. Solo se registra en las pruebas.
- **Nunca** datos reales de clientes; IDs aleatorios por prueba.
- Partner Center siempre simulado en CI (Sprint 2).
- Cada regla de negocio crítica tiene una prueba: aislamiento de tenant, RBAC por operación, validación, unicidad, concurrencia, soft delete y auditoría.
- SQLite valida comportamiento; PostgreSQL en CI valida migraciones y SQL real.

## Ejecutar

```bash
dotnet test CspCommerceHub.slnx
```
