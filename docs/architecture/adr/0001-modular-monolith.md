# ADR 0001 — Monolito modular

- **Estado:** Aceptado · 2026-10-19

## Contexto
Equipo pequeño, dominio amplio (12 módulos), escala objetivo 1000+ organizaciones. Los procesos largos (sincronización, facturación) requieren asincronía.

## Decisión
Una API ASP.NET Core (.NET 10 LTS) organizada en módulos con límites explícitos, más workers (mismo código base) consumiendo Service Bus. Frontend Next.js separado. Se extraerán servicios solo con justificación de escala, aislamiento u operación.

## Consecuencias
Despliegue y transacciones simples; requiere disciplina de dependencias entre módulos (pruebas de arquitectura en Sprint 1).
