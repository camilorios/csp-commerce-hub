# Qué incluye cada plan de servicios administrados (PLANS-CAT-01, PLANS-M365-02)

La matriz de actividades de soporte por plan (Business, Enterprise, VIP) y por nivel (L1, L2, L3) vive en el Hub como **datos versionados**, no como código. La de Microsoft 365 viene, desde PLANS-M365-02 (versión `2026-11-23.1`), del deck «Servicios_administrados_M365_Millicom_v2.pptx» (diapositivas 2-13); antes se había portado de portal-soporte (`PlanesCatalogo.cs` @ `6117f08`).

## Archivo

`apps/api/Support/PlanActivities/plan-activities.json`, embebido en la API (`CspCommerce.Api.Support.PlanActivities.plan-activities.json`):

```json
{
  "version": "2026-11-23.1",
  "source": "Servicios_administrados_M365_Millicom_v2.pptx",
  "plans": ["Business", "Enterprise", "VIP"],
  "serviceLines": [
    { "serviceLine": "Microsoft365",
      "areas": [ { "name": "CSP", "adminCenter": "Partner Center y centro de administración de Microsoft 365" } ],
      "activities": [
      { "id": "m365-001", "area": "CSP", "type": "Request", "name": "Verificación de plan de soporte",
        "levels": { "Business": 1, "Enterprise": 1, "VIP": 1 } } ] },
    { "serviceLine": "Azure", "activities": [] }
  ]
}
```

- `levels`: `0` = no incluida (se redirige al equipo comercial), `1` = L1 (primera línea del partner), `2` = L2, `3` = L3.
- `type`: `Request` (requerimiento) o `Incident` (incidente).
- `areas` (opcional, PLANS-M365-02): las áreas de la línea en orden, con el centro de administración donde se atienden (`adminCenter`, puede ser nulo). Si la línea lo declara, cada actividad debe estar en una de sus áreas; sin `areas`, la página agrupa por el `area` de cada actividad.
- `id`: estable; no se reutiliza. Para retirar una actividad se borra su fila, no se renumera.
- **Versión**: cada cambio del archivo sube `version` (`AAAA-MM-DD.n`). La página del cliente la muestra al pie y el asistente (SUPPORT-05) la recibe con la matriz.
- La API valida el archivo al cargarlo (IDs únicos, área y nombre, nivel 0–3 para cada plan, áreas declaradas sin repetir); un archivo mal formado hace fallar el arranque y las pruebas (`PlanActivitiesTests`).

### Microsoft 365

103 actividades (94 requerimientos y 9 incidentes) en 11 áreas, con el nombre literal del deck (incluidos sus asteriscos de nota al pie y «Auditoria» sin tilde):

| Área | Centro de administración | Business | Enterprise | VIP |
|------|--------------------------|---------:|-----------:|----:|
| CSP | Partner Center y centro de administración de Microsoft 365 | 6 | 6 | 6 |
| Tareas generales | Centro de administración de Microsoft 365 | 8 | 9 | 9 |
| Tenant Microsoft 365 | Centro de administración de Microsoft 365 | 2 | 2 | 2 |
| Microsoft Entra ID | Centro de administración de Microsoft Entra | 2 | 8 | 10 |
| Exchange Online | Centro de administración de Exchange | 6 | 18 | 27 |
| Microsoft Teams | Centro de administración de Teams | 2 | 5 | 8 |
| SharePoint Online | Centro de administración de SharePoint | 2 | 5 | 9 |
| Microsoft OneDrive | Centro de administración de SharePoint (configuración de OneDrive) | 2 | 8 | 10 |
| Microsoft Defender para Microsoft 365 | Portal de Microsoft Defender | 0 | 0 | 10 |
| Microsoft Purview y DLP | Portal de Microsoft Purview | 0 | 0 | 6 |
| Escalamiento a Microsoft | Casos de soporte con Microsoft (Tier III) | 0 | 0 | 6 |
| **Total** | | **30** (L1 30) | **61** (L1 37, L2 24) | **103** (L1 35, L2 26, L3 42) |

Los conteos salen de las tablas del deck. Ojo: las cifras de resumen de Enterprise en las diapositivas de Exchange Online (17), SharePoint Online (4) y OneDrive (7) no cuadran con sus tablas (18, 5 y 8); con las tablas el total de Enterprise es 61, el esperado.

Cada plan amplía al anterior: lo que incluye Business lo incluye Enterprise y lo que incluye Enterprise lo incluye VIP (lo verifica `PlanActivitiesTests`). Al pasar al deck (PLANS-M365-02) se conservaron los IDs cuyo nombre coincide (sin distinguir mayúsculas, tildes, punto final ni asterisco), las actividades nuevas tomaron `m365-106`…`m365-115` y se retiraron `m365-009`, `m365-034`, `m365-048`, `m365-059`, `m365-085`, `m365-096`, `m365-097`, `m365-098`, `m365-100`, `m365-102`, `m365-103` y `m365-105` (sin reutilizarlos).

### Azure (pendiente)

La línea `Azure` existe con la lista vacía: portal-soporte no tiene matriz de Azure. Cuando el partner la defina, se agregan sus actividades con IDs `azure-001…` en el mismo formato y se sube la versión; la página y el asistente la usan sin cambiar código. Mientras esté vacía, la página muestra «Aún no publicamos la matriz de Microsoft Azure» y remite al ejecutivo de cuenta o al chat.

## Plan del cliente

El plan de cada línea sale de los planes administrados entregados en el Hub (MANAGED-01, `ManagedServicePlans.ActiveAsync`). El nivel se toma del SKU del catálogo (`MS-M365-ENTERPRISE` → Enterprise), que es la clave estable, y si no, del nombre del plan (el partner puede renombrarlo). Sin plan activo la línea queda «Sin plan de servicios administrados».

## API

| Método | Ruta | Quién | Uso |
|--------|------|-------|-----|
| `GET` | `/api/v1/plan-activities` | cualquier usuario autenticado | La matriz completa (sin datos de clientes) |
| `GET` | `/api/v1/organizations/{id}/plan` | miembros de la organización y staff del partner | Plan por línea de servicio (`tier` nulo = sin plan) |

## Portal

«Qué incluye mi plan» (`/portal/plan`, en el menú del cliente): selector Microsoft 365 / Microsoft Azure con el plan del cliente, tabla por área con el nivel en cada plan (la columna del plan del cliente resaltada), búsqueda sin distinguir tildes, selector «Plan» (todos o lo que incluye un plan) y conteo de actividades incluidas por plan. Sin plan, aviso de redirección a comercial y enlace al Marketplace.

En Microsoft 365 (PLANS-M365-02, `components/plan/PlanTierCards.tsx`) la matriz va precedida de «Planes de servicios administrados»: tres tarjetas Business, Enterprise y VIP con su descripción, el número de actividades incluidas y el desglose L1/L2/L3, todo **calculado de la matriz** (`levelBreakdown` en `lib/planActivities.ts`; «—» y fila atenuada cuando el nivel no aplica). Enterprise lleva «★ Recomendado» y el botón primario (`RECOMMENDED_TIER`); el plan del cliente, «Tu plan actual» y borde verde. «Ver qué incluye» filtra la matriz a ese plan, la desplaza (sin animación con `prefers-reduced-motion`) y pone el foco en su título «Actividades por área»; el botón queda `aria-pressed` mientras el filtro esté activo y el conteo filtrado se anuncia en una región `status`. Cada área muestra su centro de administración cuando la matriz lo declara. Las tarjetas se apilan por debajo de 900 px. Las demás líneas (Azure) no muestran tarjetas.
