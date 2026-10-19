# ADR 0004 — PostgreSQL + EF Core con aislamiento por filtros globales

- **Estado:** Aceptado · 2026-10-19

## Contexto
Se requiere aislamiento estricto entre 1000+ organizaciones cliente, con personal del partner que opera sobre todas.

## Opciones
1. Base de datos por cliente — aislamiento máximo, coste operativo alto.
2. Esquema por cliente — migraciones complejas a escala.
3. **Base compartida con discriminador y filtros globales de EF Core** — simple, escalable; requiere disciplina y pruebas.
4. Row-Level Security de PostgreSQL — defensa en profundidad, añade complejidad de sesión.

## Decisión
Opción 3 ahora, con pruebas de aislamiento obligatorias por entidad. Evaluar RLS (opción 4) como segunda capa en Sprint 6.

## Consecuencias
Los roles de cliente se resuelven por membresía en BD (no por claims), lo que permite que un usuario pertenezca a varias organizaciones. `IgnoreQueryFilters()` solo se permite en comprobaciones de unicidad globales y debe revisarse en code review.
