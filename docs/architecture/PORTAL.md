# Portal de autoservicio (Next.js)

Estado: Sprint 3. Funciona en local y con build de producción. **El inicio de sesión real todavía no está probado**: falta el registro de la app SPA en Entra (`scripts/register-portal-app.sh`, requiere autorización).

## Arquitectura

```mermaid
sequenceDiagram
  participant B as Navegador
  participant W as Portal (Next.js)
  participant E as Microsoft Entra ID
  participant A as API
  B->>W: GET /api/config (runtime, sin secretos)
  B->>E: loginRedirect (PKCE, scope api://<api>/access_as_user)
  E-->>B: tokens (sessionStorage)
  B->>A: Bearer token (CORS solo para el origen del portal)
  A-->>B: datos filtrados por tenant y rol
```

- **Configuración en tiempo de ejecución** (`/api/config`): la misma imagen sirve en cualquier entorno. Variables: `PORTAL_API_BASE_URL`, `PORTAL_ENTRA_CLIENT_ID`, `PORTAL_ENTRA_TENANT_ID`, `PORTAL_ENTRA_API_SCOPE`, `PORTAL_BRAND_NAME`, `PORTAL_BRAND_PRIMARY_COLOR` (solo hex; por defecto el azul Tigo `#00377B`), `PORTAL_BRAND_LOGO_PATH` (ruta local de una imagen servida por el portal; sin la variable se muestra el logo de Tigo Business incluido en `public/brand/logo-tigo-business.png` sobre una placa blanca, y con `none` el wordmark de texto) y `PORTAL_SUPPORT_EMAIL`. Los colores del sistema de diseño están en `apps/web/app/styles/tokens.css` (paleta Tigo Business, escala `--brand-50…900` y tokens semánticos). Si falta la configuración de Entra, el portal muestra un aviso en lugar de fallar.
- **Autenticación**: MSAL Browser y MSAL React, flujo de código con PKCE, tokens en `sessionStorage` y renovación silenciosa (redirect si hace falta interacción).
- **Autorización**: `/api/v1/me` devuelve los roles del partner y las membresías del usuario. La navegación y los botones se derivan de esos datos (`lib/navigation.ts`, `lib/permissions.ts`), que **replican las reglas del API**. El API sigue siendo la autoridad y vuelve a validar cada acción.
- **White-label**: nombre y color de marca por entorno. El color se aplica como variable CSS `--brand`.

## Pantallas

| Ruta | Quién | Función |
|------|-------|---------|
| `/` | todos | Inicio de sesión |
| `/portal` | autenticado | Resumen: borradores, pendientes y cola del partner |
| `/portal/catalog` | miembros | Búsqueda y filtro por categoría, precios USD/COP, añadir al pedido en borrador |
| `/portal/orders`, `/portal/orders/[id]` | miembros | Historial; detalle con líneas, totales congelados y acciones del flujo |
| `/portal/subscriptions` | miembros | Suscripciones sincronizadas; solicitudes de cambio de cantidad (respeta la ventana de reducción NCE) |
| `/portal/approvals` | PlatformAdmin / PartnerOperator | Cola de revisión del partner entre organizaciones |

## Accesibilidad

HTML semántico (tablas con `scope`, `caption` y etiquetas), enlace "Saltar al contenido", foco visible, mensajes con `role="alert"` y `aria-live`, modo oscuro con `prefers-color-scheme` y diseño utilizable en móvil (tablas con desplazamiento horizontal).

## Pruebas

`npm test` (Vitest + Testing Library): 16 pruebas de la matriz de permisos, el cliente API (token, URLs, errores en español, `ensureDraft`), la configuración y el white-label (rechaza colores no hex), la navegación por rol, el formato de moneda y el componente `OrderActions` (rechazo con motivo obligatorio, errores visibles).

## Activar el login (requiere autorización)

```bash
PORTAL_URL=https://ca-cspch-dev-web.<dominio> bash scripts/register-portal-app.sh
```

El script expone el scope `access_as_user` en la app del API, crea la app SPA `csp-commerce-hub-portal-dev` (sin secreto), otorga **consentimiento de administrador** y guarda `ENTRA_PORTAL_CLIENT_ID` en el environment `dev`. Después hay que asignar roles de aplicación o crear membresías y volver a desplegar.
