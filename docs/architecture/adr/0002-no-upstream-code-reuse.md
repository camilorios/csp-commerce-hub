# ADR 0002 — No reutilizar código de Partner-Center-Storefront

- **Estado:** Aceptado · 2026-10-19

## Contexto
`microsoft/Partner-Center-Storefront` (MIT) está archivado desde 2023 y usa .NET Framework 4.6.1, ASP.NET MVC 5, ADAL (retirado) y el SDK .NET de Partner Center 1.15.1.

## Decisión
No importar código. Implementar la integración sobre las REST APIs de Partner Center con MSAL, empezando por operaciones de solo lectura con respuestas simuladas. Reutilizar únicamente conceptos de dominio.

## Consecuencias
Sin obligaciones de atribución mientras no se copie código. Si se importa algún fragmento, preservar el aviso de copyright MIT de Microsoft.
