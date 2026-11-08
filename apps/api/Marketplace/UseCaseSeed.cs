using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

/// <summary>
/// The recommendations that used to live in the portal (apps/web/lib/useCases.ts), seeded once into an empty table by
/// the migration job and by local development (Diagnóstico 4.4). After that the partner owns them in the console.
/// </summary>
public static class UseCaseSeed
{
    private sealed record L(string Name, string Why);
    private sealed record T(int Min, int? Max, string Label, L[] Base, L[] AddOns);
    private sealed record U(string Slug, string Title, string Summary, string[] Outcomes, T[] Tiers, string Service);

    private static T Smb(L[] b, params L[] a) => new(1, 300, "Hasta 300 usuarios", b, a);
    private static T Ent(L[] b, params L[] a) => new(301, null, "Más de 300 usuarios", b, a);
    private static T Any(L[] b, params L[] a) => new(1, null, "Cualquier tamaño", b, a);

    private static readonly U[] Defaults =
    [
        new("device-management", "Gestión de dispositivos Windows, Android y Apple",
            "Administra y protege laptops, celulares y tabletas de la empresa o del empleado desde una sola consola.",
            ["Inventario y políticas para Windows, macOS, iOS y Android", "Cifrado, PIN y borrado remoto", "Aplicaciones corporativas separadas de las personales", "Acceso condicional: solo equipos que cumplen entran a los datos"],
            [
                Smb([new("Microsoft 365 Business Premium", "Incluye Intune, Entra ID P1 y Defender for Business.")]),
                Ent([new("Microsoft 365 E3", "Intune, Entra ID P1 y Windows Enterprise."), new("Microsoft 365 E5", "Agrega Defender for Endpoint P2 y Entra ID P2 para seguridad avanzada.")]),
            ],
            "Implementación de Intune: inscripción de equipos, políticas de cumplimiento y protección de aplicaciones."),
        new("zero-touch", "Despliegue automático de equipos sin intervención de TI",
            "El equipo llega de fábrica a casa del colaborador y se configura solo al iniciar sesión (Windows Autopilot).",
            ["Equipos listos con apps y políticas al primer inicio de sesión", "Restablecimiento remoto para reasignar equipos", "Asistencia remota y elevación de privilegios controlada (Intune Suite)", "Menos horas de TI por cada equipo nuevo"],
            [
                Smb([new("Microsoft 365 Business Premium", "Incluye Windows Autopilot e Intune.")],
                    new L("Microsoft Intune Suite", "Remote Help, Endpoint Privilege Management y gestión avanzada de apps.")),
                Ent([new("Microsoft 365 E3", "Autopilot, Intune y Windows Enterprise."), new("Microsoft 365 E5", "Lo anterior más seguridad avanzada.")],
                    new L("Microsoft Intune Suite", "Remote Help, Endpoint Privilege Management y gestión avanzada de apps.")),
            ],
            "Implementación de Windows Autopilot: registro de hardware, perfiles de despliegue y paquete de aplicaciones."),
        new("threat-protection", "Protección avanzada contra ciberataques",
            "Detecta y responde a ransomware, phishing y robo de identidades en correo, equipos e identidades.",
            ["Antiphishing y análisis de adjuntos y enlaces", "EDR: detección y respuesta en endpoints", "Protección de identidades y acceso basado en riesgo", "Investigación y respuesta automatizada"],
            [
                Smb([new("Microsoft 365 Business Premium", "Defender for Business y Defender for Office 365 Plan 1.")],
                    new L("Microsoft Defender for Office 365 (Plan 2)", "Simulación de ataques e investigación avanzada de correo.")),
                Ent([new("Microsoft 365 E5", "Suite Defender completa y Entra ID P2."), new("Microsoft 365 E3", "Base con Defender for Endpoint P1; complementa con los add-ons.")],
                    new L("Microsoft Defender for Endpoint P2", "EDR completo si eliges E3."),
                    new L("Microsoft Defender for Office 365 (Plan 2)", "Protección avanzada de correo si eliges E3.")),
            ],
            "Implementación de Microsoft Defender: incorporación de equipos, políticas antiphishing y reglas de respuesta."),
        new("secure-identity", "Identidad segura y acceso Zero Trust",
            "Inicio de sesión único, MFA y acceso condicional para que solo las personas y equipos correctos entren.",
            ["MFA y acceso sin contraseña", "Acceso condicional por usuario, equipo y ubicación", "Inicio de sesión único a apps SaaS", "Revisiones de acceso y detección de riesgo (P2)"],
            [
                Smb([new("Microsoft 365 Business Premium", "Incluye Entra ID P1 con acceso condicional.")],
                    new L("Microsoft Entra ID P2", "Acceso basado en riesgo y Privileged Identity Management.")),
                Ent([new("Microsoft 365 E3", "Incluye Entra ID P1."), new("Microsoft 365 E5", "Incluye Entra ID P2.")]),
            ],
            "Implementación de Microsoft Entra: MFA, acceso condicional e integración de aplicaciones."),
        new("collaboration", "Correo, Teams y trabajo colaborativo",
            "Correo profesional, reuniones, chat y archivos compartidos con Office en todos los dispositivos.",
            ["Correo con dominio propio (Exchange)", "Teams para chat, reuniones y llamadas", "OneDrive y SharePoint para archivos", "Apps de Office de escritorio (Standard y superiores)"],
            [
                Smb([new("Microsoft 365 Business Basic", "Correo, Teams y apps web."), new("Microsoft 365 Business Standard", "Agrega las apps de Office de escritorio.")]),
                Ent([new("Office 365 E3", "Correo, Office de escritorio y cumplimiento básico."), new("Microsoft 365 E3", "Lo anterior más gestión de dispositivos y seguridad.")],
                    new L("Microsoft Teams Enterprise", "Necesario si eliges una licencia sin Teams.")),
            ],
            "Migración de correo y archivos, configuración de Teams y adopción para usuarios."),
        new("compliance", "Cumplimiento y protección de la información",
            "Clasifica, protege y conserva la información sensible para cumplir regulaciones y auditorías.",
            ["Prevención de pérdida de datos (DLP)", "Etiquetas de confidencialidad y cifrado", "Retención y archivo de correo", "eDiscovery y gestión de riesgo interno (E5)"],
            [
                Smb([new("Microsoft 365 Business Premium", "DLP, etiquetas y Exchange Online Archiving.")]),
                Ent([new("Microsoft 365 E5", "Purview completo: eDiscovery Premium, Insider Risk y etiquetado automático."), new("Microsoft 365 E3", "DLP y retención básicos.")]),
            ],
            "Implementación de Microsoft Purview: clasificación, políticas DLP y retención."),
        new("copilot", "Productividad con IA (Microsoft 365 Copilot)",
            "Copilot en Word, Excel, PowerPoint, Outlook y Teams sobre los datos de tu empresa.",
            ["Resúmenes de reuniones y correos", "Borradores de documentos y presentaciones", "Análisis de datos en Excel", "Respuestas basadas en los archivos de la organización"],
            [
                Smb([new("Microsoft 365 Business Standard", "Licencia base compatible."), new("Microsoft 365 Business Premium", "Licencia base con seguridad, recomendada para proteger los datos que usa Copilot.")],
                    new L("Microsoft 365 Copilot", "Add-on por usuario.")),
                Ent([new("Microsoft 365 E3", "Licencia base compatible."), new("Microsoft 365 E5", "Licencia base con protección de datos avanzada.")],
                    new L("Microsoft 365 Copilot", "Add-on por usuario.")),
            ],
            "Preparación de datos y permisos, piloto de Copilot y adopción con casos de uso por área."),
        new("frontline", "Trabajadores de primera línea",
            "Comunicación, turnos y tareas para personal de tienda, planta o campo en dispositivos compartidos.",
            ["Teams, turnos y tareas", "Correo y apps web", "Dispositivos compartidos administrados", "Costo por usuario reducido"],
            [Any([new("Microsoft 365 F1", "Teams, turnos y SharePoint sin buzón."), new("Microsoft 365 F3", "Agrega correo, apps web de Office y gestión de dispositivos.")])],
            "Configuración de Teams para primera línea, turnos y dispositivos compartidos."),
        new("teams-phone", "Telefonía en Teams",
            "Reemplaza la central telefónica: números, llamadas y conferencias desde Teams.",
            ["Números telefónicos en Teams", "Operadora automática y colas de llamadas", "Audioconferencias con número de acceso", "Llamadas desde PC, celular o teléfono IP"],
            [
                Smb([new("Microsoft 365 Business Premium", "Licencia base.")], new L("Microsoft Teams Phone Standard", "Habilita la telefonía en Teams.")),
                Ent([new("Microsoft 365 E5", "Incluye Teams Phone y audioconferencias."), new("Microsoft 365 E3", "Licencia base; requiere Teams Phone como add-on.")],
                    new L("Microsoft Teams Phone Standard", "Solo si eliges E3.")),
            ],
            "Migración de la telefonía: portabilidad de números, operadora automática y colas."),
        new("analytics", "Analítica y reportes de negocio",
            "Tableros e informes interactivos compartidos con Power BI.",
            ["Tableros conectados a tus datos", "Compartir informes dentro de la empresa", "Actualización automática de datos", "Modelos grandes y IA (Premium por usuario)"],
            [Any([new("Power BI Pro", "Crear y compartir informes."), new("Power BI Premium Per User", "Modelos grandes, actualizaciones frecuentes e IA.")])],
            "Modelo de datos, tableros iniciales y capacitación en Power BI."),
    ];

    public static IEnumerable<UseCase> Build() => Defaults.Select((u, i) => new UseCase
    {
        Slug = u.Slug,
        Title = u.Title,
        Summary = u.Summary,
        Outcomes = [.. u.Outcomes],
        Service = u.Service,
        SortOrder = i,
        Tiers = [.. u.Tiers.Select((t, ti) => new UseCaseTier
        {
            MinUsers = t.Min,
            MaxUsers = t.Max,
            Label = t.Label,
            SortOrder = ti,
            Items = [.. t.Base.Select((l, li) => Item(l, UseCaseItemRole.Base, li)), .. t.AddOns.Select((l, li) => Item(l, UseCaseItemRole.AddOn, li))],
        })],
    });

    private static UseCaseItem Item(L l, UseCaseItemRole role, int order) =>
        new() { LicenseName = l.Name, Why = l.Why, Role = role, SortOrder = order };

    /// <summary>Seeds the defaults into an empty table, then links what it can to the catalog. Idempotent.</summary>
    public static async Task<int> SeedIfEmptyAsync(AppDbContext db, CancellationToken ct)
    {
        if (await db.UseCases.IgnoreQueryFilters().AnyAsync(ct))
        {
            return 0;
        }
        var cases = Build().ToList();
        db.UseCases.AddRange(cases);
        await db.SaveChangesAsync(ct);
        await LinkByNameAsync(db, ct);
        return cases.Count;
    }

    /// <summary>
    /// One-off helper for the partner: links each unlinked item to the catalog item whose name matches its license name
    /// (preferring annual commitment billed monthly, avoiding "no Teams" variants), storing the catalog item and its
    /// Partner Center product and SKU. From then on matching is by identity, so renaming an item no longer breaks it.
    /// </summary>
    public static async Task<UseCaseLinkResult> LinkByNameAsync(AppDbContext db, CancellationToken ct)
    {
        var unlinked = (await db.UseCaseItems.ToListAsync(ct)).Where(i => !i.IsLinked).ToList();
        if (unlinked.Count == 0)
        {
            return new UseCaseLinkResult(0, []);
        }
        var catalog = await db.CatalogItems.AsNoTracking().Where(i => i.Kind != CatalogItemKind.ManagedService).ToListAsync(ct);
        var unresolved = new SortedSet<string>(StringComparer.Ordinal);
        var linked = 0;
        foreach (var item in unlinked)
        {
            if (BestByName(catalog, item.LicenseName) is { } match)
            {
                item.CatalogItemId = match.Id;
                item.PartnerCenterProductId = match.PartnerCenterProductId;
                item.PartnerCenterSkuId = match.PartnerCenterProductId is null ? null : match.PartnerCenterSkuId;
                linked++;
            }
            else
            {
                unresolved.Add(item.LicenseName);
            }
        }
        await db.SaveChangesAsync(ct);
        return new UseCaseLinkResult(linked, [.. unresolved]);
    }

    internal static CatalogItem? BestByName(IEnumerable<CatalogItem> catalog, string name)
    {
        static string Norm(string s) => string.Join(' ', new string(s.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        var wanted = Norm(name);
        var noTeams = wanted.Contains("no teams", StringComparison.Ordinal);
        return catalog
            .Where(i => Norm(i.Name).Contains(wanted, StringComparison.Ordinal) && (noTeams || !Norm(i.Name).Contains("no teams", StringComparison.Ordinal)))
            .OrderBy(VariantRank).ThenBy(i => i.Name.Length).FirstOrDefault();
    }

    /// <summary>Preferred variant when several catalog items match: annual billed monthly, then monthly, then the rest.</summary>
    internal static int VariantRank(CatalogItem i) =>
        i.TermDuration == "P1Y" && i.BillingCycle == "monthly" ? 0 : i.TermDuration == "P1M" ? 1 : 2;
}

public sealed record UseCaseLinkResult(int Linked, IReadOnlyList<string> Unresolved);
