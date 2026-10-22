import type { CatalogItem } from "./types";

/** A license in a recommendation, matched against the customer's catalog by name. */
export interface LicenseRef {
  name: string;
  why: string;
}

export interface UseCaseTier {
  /** Inclusive user range this tier applies to. */
  minUsers: number;
  maxUsers: number | null;
  label: string;
  /** Alternatives for the base license (pick one). */
  base: LicenseRef[];
  /** Licenses added on top of the base to fully cover the scenario. */
  addOns: LicenseRef[];
}

export interface UseCase {
  id: string;
  title: string;
  icon: string;
  summary: string;
  outcomes: string[];
  tiers: UseCaseTier[];
  service: string;
}

// Business plans are capped at 300 users per tenant; above that the Enterprise plans apply.
const SMB = { minUsers: 1, maxUsers: 300, label: "Hasta 300 usuarios" };
const ENT = { minUsers: 301, maxUsers: null, label: "Más de 300 usuarios" };

/**
 * Curated scenarios that translate a business need into the right Microsoft licenses. Names follow Microsoft's
 * SKU titles so they can be matched to the published catalog.
 */
export const useCases: UseCase[] = [
  {
    id: "device-management",
    title: "Gestión de dispositivos Windows, Android y Apple",
    icon: "💻",
    summary: "Administra y protege laptops, celulares y tabletas de la empresa o del empleado desde una sola consola.",
    outcomes: ["Inventario y políticas para Windows, macOS, iOS y Android", "Cifrado, PIN y borrado remoto", "Aplicaciones corporativas separadas de las personales", "Acceso condicional: solo equipos que cumplen entran a los datos"],
    tiers: [
      { ...SMB, base: [{ name: "Microsoft 365 Business Premium", why: "Incluye Intune, Entra ID P1 y Defender for Business." }], addOns: [] },
      { ...ENT, base: [
        { name: "Microsoft 365 E3", why: "Intune, Entra ID P1 y Windows Enterprise." },
        { name: "Microsoft 365 E5", why: "Agrega Defender for Endpoint P2 y Entra ID P2 para seguridad avanzada." },
      ], addOns: [] },
    ],
    service: "Implementación de Intune: inscripción de equipos, políticas de cumplimiento y protección de aplicaciones.",
  },
  {
    id: "zero-touch",
    title: "Despliegue automático de equipos sin intervención de TI",
    icon: "🚀",
    summary: "El equipo llega de fábrica a casa del colaborador y se configura solo al iniciar sesión (Windows Autopilot).",
    outcomes: ["Equipos listos con apps y políticas al primer inicio de sesión", "Restablecimiento remoto para reasignar equipos", "Asistencia remota y elevación de privilegios controlada (Intune Suite)", "Menos horas de TI por cada equipo nuevo"],
    tiers: [
      { ...SMB, base: [{ name: "Microsoft 365 Business Premium", why: "Incluye Windows Autopilot e Intune." }],
        addOns: [{ name: "Microsoft Intune Suite", why: "Remote Help, Endpoint Privilege Management y gestión avanzada de apps." }] },
      { ...ENT, base: [
        { name: "Microsoft 365 E3", why: "Autopilot, Intune y Windows Enterprise." },
        { name: "Microsoft 365 E5", why: "Lo anterior más seguridad avanzada." },
      ], addOns: [{ name: "Microsoft Intune Suite", why: "Remote Help, Endpoint Privilege Management y gestión avanzada de apps." }] },
    ],
    service: "Implementación de Windows Autopilot: registro de hardware, perfiles de despliegue y paquete de aplicaciones.",
  },
  {
    id: "threat-protection",
    title: "Protección avanzada contra ciberataques",
    icon: "🛡️",
    summary: "Detecta y responde a ransomware, phishing y robo de identidades en correo, equipos e identidades.",
    outcomes: ["Antiphishing y análisis de adjuntos y enlaces", "EDR: detección y respuesta en endpoints", "Protección de identidades y acceso basado en riesgo", "Investigación y respuesta automatizada"],
    tiers: [
      { ...SMB, base: [{ name: "Microsoft 365 Business Premium", why: "Defender for Business y Defender for Office 365 Plan 1." }],
        addOns: [{ name: "Microsoft Defender for Office 365 (Plan 2)", why: "Simulación de ataques e investigación avanzada de correo." }] },
      { ...ENT, base: [
        { name: "Microsoft 365 E5", why: "Suite Defender completa y Entra ID P2." },
        { name: "Microsoft 365 E3", why: "Base con Defender for Endpoint P1; complementa con los add-ons." },
      ], addOns: [
        { name: "Microsoft Defender for Endpoint P2", why: "EDR completo si eliges E3." },
        { name: "Microsoft Defender for Office 365 (Plan 2)", why: "Protección avanzada de correo si eliges E3." },
      ] },
    ],
    service: "Implementación de Microsoft Defender: incorporación de equipos, políticas antiphishing y reglas de respuesta.",
  },
  {
    id: "secure-identity",
    title: "Identidad segura y acceso Zero Trust",
    icon: "🔐",
    summary: "Inicio de sesión único, MFA y acceso condicional para que solo las personas y equipos correctos entren.",
    outcomes: ["MFA y acceso sin contraseña", "Acceso condicional por usuario, equipo y ubicación", "Inicio de sesión único a apps SaaS", "Revisiones de acceso y detección de riesgo (P2)"],
    tiers: [
      { ...SMB, base: [{ name: "Microsoft 365 Business Premium", why: "Incluye Entra ID P1 con acceso condicional." }],
        addOns: [{ name: "Microsoft Entra ID P2", why: "Acceso basado en riesgo y Privileged Identity Management." }] },
      { ...ENT, base: [
        { name: "Microsoft 365 E3", why: "Incluye Entra ID P1." },
        { name: "Microsoft 365 E5", why: "Incluye Entra ID P2." },
      ], addOns: [] },
    ],
    service: "Implementación de Microsoft Entra: MFA, acceso condicional e integración de aplicaciones.",
  },
  {
    id: "collaboration",
    title: "Correo, Teams y trabajo colaborativo",
    icon: "💬",
    summary: "Correo profesional, reuniones, chat y archivos compartidos con Office en todos los dispositivos.",
    outcomes: ["Correo con dominio propio (Exchange)", "Teams para chat, reuniones y llamadas", "OneDrive y SharePoint para archivos", "Apps de Office de escritorio (Standard y superiores)"],
    tiers: [
      { ...SMB, base: [
        { name: "Microsoft 365 Business Basic", why: "Correo, Teams y apps web." },
        { name: "Microsoft 365 Business Standard", why: "Agrega las apps de Office de escritorio." },
      ], addOns: [] },
      { ...ENT, base: [
        { name: "Office 365 E3", why: "Correo, Office de escritorio y cumplimiento básico." },
        { name: "Microsoft 365 E3", why: "Lo anterior más gestión de dispositivos y seguridad." },
      ], addOns: [{ name: "Microsoft Teams Enterprise", why: "Necesario si eliges una licencia sin Teams." }] },
    ],
    service: "Migración de correo y archivos, configuración de Teams y adopción para usuarios.",
  },
  {
    id: "compliance",
    title: "Cumplimiento y protección de la información",
    icon: "📁",
    summary: "Clasifica, protege y conserva la información sensible para cumplir regulaciones y auditorías.",
    outcomes: ["Prevención de pérdida de datos (DLP)", "Etiquetas de confidencialidad y cifrado", "Retención y archivo de correo", "eDiscovery y gestión de riesgo interno (E5)"],
    tiers: [
      { ...SMB, base: [{ name: "Microsoft 365 Business Premium", why: "DLP, etiquetas y Exchange Online Archiving." }], addOns: [] },
      { ...ENT, base: [
        { name: "Microsoft 365 E5", why: "Purview completo: eDiscovery Premium, Insider Risk y etiquetado automático." },
        { name: "Microsoft 365 E3", why: "DLP y retención básicos." },
      ], addOns: [] },
    ],
    service: "Implementación de Microsoft Purview: clasificación, políticas DLP y retención.",
  },
  {
    id: "copilot",
    title: "Productividad con IA (Microsoft 365 Copilot)",
    icon: "✨",
    summary: "Copilot en Word, Excel, PowerPoint, Outlook y Teams sobre los datos de tu empresa.",
    outcomes: ["Resúmenes de reuniones y correos", "Borradores de documentos y presentaciones", "Análisis de datos en Excel", "Respuestas basadas en los archivos de la organización"],
    tiers: [
      { ...SMB, base: [
        { name: "Microsoft 365 Business Standard", why: "Licencia base compatible." },
        { name: "Microsoft 365 Business Premium", why: "Licencia base con seguridad, recomendada para proteger los datos que usa Copilot." },
      ], addOns: [{ name: "Microsoft 365 Copilot", why: "Add-on por usuario." }] },
      { ...ENT, base: [
        { name: "Microsoft 365 E3", why: "Licencia base compatible." },
        { name: "Microsoft 365 E5", why: "Licencia base con protección de datos avanzada." },
      ], addOns: [{ name: "Microsoft 365 Copilot", why: "Add-on por usuario." }] },
    ],
    service: "Preparación de datos y permisos, piloto de Copilot y adopción con casos de uso por área.",
  },
  {
    id: "frontline",
    title: "Trabajadores de primera línea",
    icon: "🧑‍🏭",
    summary: "Comunicación, turnos y tareas para personal de tienda, planta o campo en dispositivos compartidos.",
    outcomes: ["Teams, turnos y tareas", "Correo y apps web", "Dispositivos compartidos administrados", "Costo por usuario reducido"],
    tiers: [
      { minUsers: 1, maxUsers: null, label: "Cualquier tamaño", base: [
        { name: "Microsoft 365 F1", why: "Teams, turnos y SharePoint sin buzón." },
        { name: "Microsoft 365 F3", why: "Agrega correo, apps web de Office y gestión de dispositivos." },
      ], addOns: [] },
    ],
    service: "Configuración de Teams para primera línea, turnos y dispositivos compartidos.",
  },
  {
    id: "teams-phone",
    title: "Telefonía en Teams",
    icon: "📞",
    summary: "Reemplaza la central telefónica: números, llamadas y conferencias desde Teams.",
    outcomes: ["Números telefónicos en Teams", "Operadora automática y colas de llamadas", "Audioconferencias con número de acceso", "Llamadas desde PC, celular o teléfono IP"],
    tiers: [
      { ...SMB, base: [{ name: "Microsoft 365 Business Premium", why: "Licencia base." }],
        addOns: [{ name: "Microsoft Teams Phone Standard", why: "Habilita la telefonía en Teams." }] },
      { ...ENT, base: [
        { name: "Microsoft 365 E5", why: "Incluye Teams Phone y audioconferencias." },
        { name: "Microsoft 365 E3", why: "Licencia base; requiere Teams Phone como add-on." },
      ], addOns: [{ name: "Microsoft Teams Phone Standard", why: "Solo si eliges E3." }] },
    ],
    service: "Migración de la telefonía: portabilidad de números, operadora automática y colas.",
  },
  {
    id: "analytics",
    title: "Analítica y reportes de negocio",
    icon: "📊",
    summary: "Tableros e informes interactivos compartidos con Power BI.",
    outcomes: ["Tableros conectados a tus datos", "Compartir informes dentro de la empresa", "Actualización automática de datos", "Modelos grandes y IA (Premium por usuario)"],
    tiers: [
      { minUsers: 1, maxUsers: null, label: "Cualquier tamaño", base: [
        { name: "Power BI Pro", why: "Crear y compartir informes." },
        { name: "Power BI Premium Per User", why: "Modelos grandes, actualizaciones frecuentes e IA." },
      ], addOns: [] },
    ],
    service: "Modelo de datos, tableros iniciales y capacitación en Power BI.",
  },
];

export function tierFor(useCase: UseCase, users: number): UseCaseTier {
  return useCase.tiers.find((t) => users >= t.minUsers && (t.maxUsers === null || users <= t.maxUsers)) ?? useCase.tiers[useCase.tiers.length - 1];
}

const norm = (s: string) => s.toLowerCase().replace(/[^a-z0-9 ]/g, " ").replace(/\s+/g, " ").trim();

/**
 * Best catalog item for a license name: names containing it, avoiding "(no Teams)" variants unless asked for,
 * preferring annual commitment billed monthly, then the shortest name.
 */
export function matchLicense(items: CatalogItem[], name: string): CatalogItem | undefined {
  const wanted = norm(name);
  const noTeams = wanted.includes("no teams");
  const rank = (i: CatalogItem) => (i.termDuration === "P1Y" && i.billingCycle === "monthly" ? 0 : i.termDuration === "P1M" ? 1 : 2);
  return items
    .filter((i) => i.kind !== "ManagedService" && norm(i.name).includes(wanted) && (noTeams || !norm(i.name).includes("no teams")))
    .sort((a, b) => rank(a) - rank(b) || a.name.length - b.name.length)[0];
}

/** Plain-text summary of a recommendation, sent with the professional-services quote request. */
export function quoteDetails(useCase: UseCase, tier: UseCaseTier, users: number, notes: string): string {
  const lines = [
    `Caso de uso: ${useCase.title}`,
    `Usuarios: ${users} (${tier.label})`,
    `Licencias recomendadas: ${tier.base.map((l) => l.name).join(" o ")}`,
    ...(tier.addOns.length ? [`Complementos: ${tier.addOns.map((l) => l.name).join(", ")}`] : []),
    `Servicio: ${useCase.service}`,
  ];
  return notes.trim() ? [...lines, "", notes.trim()].join("\n") : lines.join("\n");
}
