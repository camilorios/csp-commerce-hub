# Qué incluye cada plan de servicios administrados (PLANS-CAT-01)

La matriz de actividades de soporte por plan (Business, Enterprise, VIP) y por nivel (L1, L2, L3) viene de portal-soporte (`PlanesCatalogo.cs` @ `6117f08`, fuente «Planes_Servicios_Administrados_Microsoft_365») y vive en el Hub como **datos versionados**, no como código.

## Archivo

`apps/api/Support/PlanActivities/plan-activities.json`, embebido en la API (`CspCommerce.Api.Support.PlanActivities.plan-activities.json`):

```json
{
  "version": "2026-11-18.1",
  "source": "…",
  "plans": ["Business", "Enterprise", "VIP"],
  "serviceLines": [
    { "serviceLine": "Microsoft365", "activities": [
      { "id": "m365-001", "area": "CSP", "type": "Request", "name": "Verificación de plan de soporte",
        "levels": { "Business": 1, "Enterprise": 1, "VIP": 1 } } ] },
    { "serviceLine": "Azure", "activities": [] }
  ]
}
```

- `levels`: `0` = no incluida (se redirige al equipo comercial), `1` = L1 (primera línea del partner), `2` = L2, `3` = L3.
- `type`: `Request` (requerimiento) o `Incident` (incidente).
- `id`: estable; no se reutiliza. Para retirar una actividad se borra su fila, no se renumera.
- **Versión**: cada cambio del archivo sube `version` (`AAAA-MM-DD.n`). La página del cliente la muestra al pie y el asistente (SUPPORT-05) la recibe con la matriz.
- La API valida el archivo al cargarlo (IDs únicos, área y nombre, nivel 0–3 para cada plan); un archivo mal formado hace fallar el arranque y las pruebas (`PlanActivitiesTests`).

### Microsoft 365

105 actividades (95 requerimientos y 10 incidentes). Al portarlas se corrigieron las erratas de la fuente: «Microsft» y «Microsoft365» → «Microsoft 365», «Desbloque de entidades restrigidas» → «Desbloqueo de entidades restringidas», «Orientacion» → «Orientación», «buzon» → «buzón», «Auditoria» → «Auditoría», «Verificar de directivas» → «Verificación de directivas», «Verificar Estado De los buzones» → «Verificar el estado de los buzones» y «datos..» → «datos.». Los niveles no cambiaron.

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

«Qué incluye mi plan» (`/portal/plan`, en el menú del cliente): tarjetas Microsoft 365 / Microsoft Azure con el plan del cliente, tabla por área con el nivel en cada plan (la columna del plan del cliente resaltada), búsqueda sin distinguir tildes, filtro «Solo lo que incluye <plan>» y conteo de actividades incluidas por plan. Sin plan, aviso de redirección a comercial y enlace al Marketplace.
