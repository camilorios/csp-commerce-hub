# Capacitación: Microsoft Learn en el portal (LEARN-01)

Portado de portal-soporte («Tigo Learning»: `CatalogoLearn.cs`, `Learning.cs` y `recomendadas.json`).

## Qué ve el cliente

`/portal/learning` («Capacitación» en el menú del cliente; título «{marca} Learning»; con la marca por defecto, «Tigo Business Learning», confirmado por Alber el 18/11/2026): rutas de aprendizaje, módulos, certificaciones y exámenes de Microsoft Learn sobre **Microsoft 365** y **Azure**, con filtros por tecnología, tipo, nivel y rol, búsqueda (título y resumen, máx. 80 caracteres), orden por popularidad o fecha, paginación y la franja **«Recomendadas por {marca}»** (solo en la primera página sin filtros distintos de la tecnología). Cada tarjeta enlaza a learn.microsoft.com en una pestaña nueva (`rel="noopener noreferrer"`). Textos en español e inglés.

## Cómo funciona

- **Fuente**: API pública del catálogo de Microsoft Learn, sin llave: `GET https://learn.microsoft.com/api/catalog/?locale=es-es&type=learningPaths,modules,certifications,exams&product=<producto>`. Productos leídos: `azure` (Azure) y `m365`, `office-365`, `office-teams`, `office-sp`, `office-exchange-online`, `microsoft-365-copilot`, `microsoft-365-copilot-chat` (Microsoft 365). Un elemento que aparece en ambos queda marcado con las dos tecnologías.
- **Caché en la API** (`Learning/LearnCatalog.cs`): `LearnCatalogWorker` lee el catálogo al arrancar (tras `StartupDelay`) y luego cada `RefreshInterval` (24 h); si algo falla reintenta cada `RetryInterval` (30 min) y **conserva el último catálogo bueno** (no publica uno parcial). Los usuarios nunca llaman a Microsoft.
- **Datos guardados**: solo metadatos (uid, tipo, título, resumen de hasta 320 caracteres, duración, niveles, roles, popularidad, fecha) y enlaces **https a learn.microsoft.com** sin parámetros de seguimiento; cualquier otro enlace se descarta. Respuesta máxima por producto `MaxResponseBytes` (60 MB) con lectura acotada.
- **Recomendadas**: `apps/api/Learning/recomendadas.json` (datos versionados, recurso incrustado), mismo formato que portal-soporte: `{ "Microsoft 365": ["exam.ms-102"], "Microsoft Azure": ["exam.az-305"] }`. Para cambiarlas, editar el archivo con los `uid` de Learn y desplegar.
- **API**: `GET /api/v1/learning/catalog?technology=m365|azure&type=learningPath|module|certification|exam&level=beginner|intermediate|advanced&role=&q=&sort=popular|recent&page=&pageSize=` (cualquier usuario autenticado; valores desconocidos se ignoran; `pageSize` ≤ 60). Responde `enabled`, `ready` (falso hasta la primera lectura), `updatedAt`, `items`, `totalCount`, `roles` (los 30 más frecuentes) y `recommended`.

## Configuración (`Learning`)

| Clave | Defecto | Descripción |
|---|---|---|
| `Enabled` | `true` | Apagado: no se lee Learn y el portal muestra «no disponible». |
| `CatalogUrl` | `https://learn.microsoft.com/api/catalog/` | Validado: https en learn.microsoft.com. |
| `Locale` | `es-es` | Idioma de títulos y resúmenes (Learn usa inglés si no hay traducción). |
| `RefreshInterval` / `RetryInterval` | `1.00:00:00` / `00:30:00` | Frecuencia de lectura y de reintento. |
| `StartupDelay` | `00:00:05` | Espera antes de la primera lectura. |
| `MaxResponseBytes` | `62914560` | Tamaño máximo por producto. |

## Salida de red

La API necesita **salida HTTPS (443) a `learn.microsoft.com`**. Si el entorno restringe la salida (firewall, NSG o proxy), agregar ese host; sin salida, el catálogo queda en «preparando» y el resto del portal no se afecta. El navegador del usuario solo abre enlaces a learn.microsoft.com.
