using System.Globalization;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.LicenseInsight;

/// <summary>LICENSE-INSIGHT-01 (phase 2): one license of a user (part number and commercial name).</summary>
public sealed record LicenseInsightUserLicenseDto(string SkuPartNumber, string DisplayName);

/// <summary>LICENSE-INSIGHT-01 (phase 2): one user of the latest successful run (script «Detalle usuarios»).</summary>
public sealed record LicenseInsightUserDto(
    string UserPrincipalName, string? DisplayName, string Department, string? JobTitle, string? City, string? Country, string? CompanyName,
    bool AccountEnabled, IReadOnlyList<LicenseInsightUserLicenseDto> Licenses, IReadOnlyList<string> IncludedTools, IReadOnlyList<string> UnusedTools,
    IReadOnlyList<string> IncludedWithoutUsageData, int MeasurableTools, int ToolsUsed, double AdoptionPercent, LicenseInsightSegment Segment,
    bool Word, bool Excel, bool PowerPoint, bool Outlook, bool OneNote, bool Email, bool Teams, bool OneDrive, bool SharePoint, bool Copilot,
    bool UsesWindows, bool UsesMac, bool UsesWeb, bool UsesMobile, int EmailsSent, int EmailsReceived, int EmailsRead, int TeamChatMessages,
    int PrivateChatMessages, int TeamsCalls, int TeamsMeetings, DateOnly? LastActivityDate);

/// <summary>
/// A page of <see cref="LicenseInsightUserDto"/> of the run <see cref="RunId"/> (the latest successful one; null when there
/// is none yet). With <see cref="NamesConcealed"/> the run kept no per-user detail, so the page is always empty.
/// </summary>
public sealed record LicenseInsightUserPageDto(
    IReadOnlyList<LicenseInsightUserDto> Items, int Page, int PageSize, int TotalCount, Guid? RunId, DateOnly? ReportRefreshDate, bool NamesConcealed);

/// <summary>Filters of the per-user detail: segment, license (part number) and free text (UPN, name, department, job title).</summary>
public sealed record LicenseInsightUserFilter(LicenseInsightSegment? Segment, string? Sku, string? Search)
{
    public const int SearchMaxLength = 100;
}

/// <summary>LICENSE-INSIGHT-01 (phase 2): reads of the latest successful run (overview, per-user page, Excel workbook).</summary>
public static class LicenseInsightReport
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;

    /// <summary>Spanish labels of the segments, as the script («Inactivo», «Bajo»…).</summary>
    public static string SegmentLabel(LicenseInsightSegment segment) => segment switch
    {
        LicenseInsightSegment.Inactive => "Inactivo",
        LicenseInsightSegment.Low => "Bajo",
        LicenseInsightSegment.Medium => "Medio",
        LicenseInsightSegment.High => "Alto",
        _ => "Sin herramientas medibles",
    };

    /// <summary>The latest successful run of the organization (the caller's query filters and RLS apply).</summary>
    public static async Task<LicenseInsightRun?> LatestSucceededAsync(AppDbContext db, Guid organizationId, CancellationToken ct) =>
        // Sorted in memory: SQLite (tests) cannot order by DateTimeOffset. A run per week keeps the list short.
        (await db.LicenseInsightRuns.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId && r.Status == LicenseInsightRunStatus.Succeeded).ToListAsync(ct))
        .OrderByDescending(r => r.CompletedAt ?? r.CreatedAt).ThenByDescending(r => r.Id).FirstOrDefault();

    public static IQueryable<LicenseInsightUser> Filter(IQueryable<LicenseInsightUser> users, LicenseInsightUserFilter filter)
    {
        if (filter.Segment is { } segment)
        {
            users = users.Where(u => u.Segment == segment);
        }
        if (filter.Sku?.Trim() is { Length: > 0 } sku)
        {
            // Licenses is "; "-separated: match a whole part number, never a prefix (SPB vs SPB_EDU).
            var token = "; " + sku.ToUpperInvariant() + "; ";
            users = users.Where(u => ("; " + u.Licenses.ToUpper() + "; ").Contains(token));
        }
        if (filter.Search?.Trim() is { Length: > 0 } search)
        {
            var term = (search.Length > LicenseInsightUserFilter.SearchMaxLength ? search[..LicenseInsightUserFilter.SearchMaxLength] : search).ToLower();
            users = users.Where(u => u.UserPrincipalName.ToLower().Contains(term)
                || (u.DisplayName != null && u.DisplayName.ToLower().Contains(term))
                || u.Department.ToLower().Contains(term)
                || (u.JobTitle != null && u.JobTitle.ToLower().Contains(term)));
        }
        return users;
    }

    public static async Task<LicenseInsightUserPageDto> UsersAsync(
        AppDbContext db, Guid organizationId, LicenseInsightUserFilter filter, int page, int pageSize, CancellationToken ct)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var run = await LatestSucceededAsync(db, organizationId, ct);
        if (run is null)
        {
            return new LicenseInsightUserPageDto([], page, pageSize, 0, null, null, false);
        }
        var query = Filter(db.LicenseInsightUsers.AsNoTracking().Where(u => u.RunId == run.Id && u.OrganizationId == organizationId), filter);
        var total = await query.CountAsync(ct);
        // Lowest adoption first: those are the licenses to look at (then by UPN, stable across pages).
        var rows = await query.OrderBy(u => u.AdoptionPercent).ThenBy(u => u.UserPrincipalName).ThenBy(u => u.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new LicenseInsightUserPageDto(rows.Select(u => ToDto(u, run.CopilotAvailable)).ToList(), page, pageSize, total, run.Id,
            run.ReportRefreshDate, run.NamesConcealed);
    }

    public static LicenseInsightUserDto ToDto(LicenseInsightUser u, bool copilotAvailable) => new(
        u.UserPrincipalName, u.DisplayName, u.Department, u.JobTitle, u.City, u.Country, u.CompanyName, u.AccountEnabled,
        Split(u.Licenses, ';').Select(p => new LicenseInsightUserLicenseDto(p, LicenseInsightCalculator.SkuName(p))).ToList(),
        Labels(u.IncludedTools, copilotAvailable), Labels(u.UnusedTools, copilotAvailable), Labels(u.IncludedWithoutUsageData, copilotAvailable),
        u.MeasurableTools, u.ToolsUsed, u.AdoptionPercent, u.Segment, u.Word, u.Excel, u.PowerPoint, u.Outlook, u.OneNote, u.Email, u.Teams,
        u.OneDrive, u.SharePoint, u.Copilot, u.UsesWindows, u.UsesMac, u.UsesWeb, u.UsesMobile, u.EmailsSent, u.EmailsReceived, u.EmailsRead,
        u.TeamChatMessages, u.PrivateChatMessages, u.TeamsCalls, u.TeamsMeetings, u.LastActivityDate);

    private static List<string> Split(string value, char separator) =>
        value.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static List<string> Labels(string keys, bool copilotAvailable)
    {
        var labels = LicenseInsightCalculator.Catalog(copilotAvailable).ToDictionary(t => t.Key, t => t.Label, StringComparer.Ordinal);
        return Split(keys, ',').Select(k => labels.GetValueOrDefault(k, k)).ToList();
    }

    /// <summary>"uso-de-licencias-2026-11-28.xlsx" (cut-off date of the report; the run's date when Microsoft sent none).</summary>
    public static string FileName(LicenseInsightRun run)
    {
        var date = run.ReportRefreshDate ?? DateOnly.FromDateTime((run.CompletedAt ?? run.CreatedAt).UtcDateTime);
        return $"uso-de-licencias-{date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx";
    }

    /// <summary>
    /// The workbook of a run, like the script's Excel: «Resumen» (run data, adoption per tool, platforms, segments and
    /// departments), «Por usuario» («Detalle usuarios») and «Por licencia» («Licencias»).
    /// </summary>
    public static async Task<byte[]> WorkbookAsync(AppDbContext db, LicenseInsightRun run, string organizationName, DateTimeOffset now, CancellationToken ct)
    {
        var users = run.NamesConcealed
            ? []
            : (await db.LicenseInsightUsers.AsNoTracking().Where(u => u.RunId == run.Id && u.OrganizationId == run.OrganizationId).ToListAsync(ct))
                .OrderBy(u => u.AdoptionPercent).ThenBy(u => u.UserPrincipalName, StringComparer.OrdinalIgnoreCase).ToList();
        var licenses = (await db.LicenseInsightLicenses.AsNoTracking().Where(l => l.RunId == run.Id && l.OrganizationId == run.OrganizationId).ToListAsync(ct))
            .OrderByDescending(l => l.Assigned).ThenBy(l => l.SkuPartNumber, StringComparer.Ordinal).ToList();
        return XlsxWriter.Write([Summary(run, organizationName, now), PerUser(run, users), PerLicense(licenses, run.NamesConcealed)]);
    }

    private static string YesNo(bool value) => value ? "Sí" : "No";

    private static XlsxCell Pct(double? value) => value is { } v ? XlsxCell.Of(v) : XlsxCell.Of("Sin datos de uso");

    internal static XlsxSheet Summary(LicenseInsightRun run, string organizationName, DateTimeOffset now)
    {
        var sheet = new XlsxSheet("Resumen");
        sheet.ColumnWidths.AddRange([38, 22, 22, 22, 18, 16, 16, 16, 16, 16, 16, 16, 16, 16, 18, 18]);
        sheet.Row(XlsxCell.Of("Uso de licencias de Microsoft 365", bold: true));
        sheet.Row("Cliente", organizationName);
        sheet.Row("Organización en Microsoft Entra", run.TenantDisplayName ?? "—");
        sheet.Row("Periodo", $"{LicenseInsightCalculator.Days(run.Period)} días ({run.Period})");
        sheet.Row("Fecha de corte del reporte", run.ReportRefreshDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—");
        sheet.Row("Fecha de lectura (UTC)", (run.CompletedAt ?? run.CreatedAt).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        sheet.Row("Fecha de generación (UTC)", now.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        sheet.Row("Usuarios analizados", run.UsersAnalyzed);
        sheet.Row("Usuarios licenciados", run.UsersLicensed);
        sheet.Row("Licenciados sin herramientas medibles", run.LicensedWithoutMeasurableTools);
        sheet.Row("Reporte de Copilot disponible", YesNo(run.CopilotAvailable));
        sheet.Row("Nombres ocultos", YesNo(run.NamesConcealed));
        sheet.Row("Nota", "Microsoft publica los reportes de uso con unas 48 horas de retraso: los datos llegan hasta la fecha de corte.");
        if (run.NamesConcealed)
        {
            sheet.Row("Nombres ocultos", "El tenant oculta los nombres en los reportes: solo hay agregados por herramienta y licencia, sin detalle por usuario.");
        }

        sheet.Blank().Row(XlsxCell.Of("Adopción por herramienta", bold: true))
            .Header("Herramienta", "Usuarios con licencia", "Usuarios que la usan", "Usuarios que no la usan", "% de adopción");
        foreach (var t in run.ToolSummary)
        {
            sheet.Row(t.Label, t.LicensedUsers, XlsxCell.Of(t.UsersUsing), XlsxCell.Of(t.UsersNotUsing), Pct(t.AdoptionPercent));
        }
        if (!run.CopilotAvailable && run.ToolSummary.All(t => t.Key != "Copilot"))
        {
            sheet.Row("Microsoft 365 Copilot", "Sin datos de uso");
        }

        sheet.Blank().Row(XlsxCell.Of("Plataformas", bold: true)).Header("Plataforma", "Usuarios", "% de usuarios");
        foreach (var p in run.PlatformSummary)
        {
            sheet.Row(PlatformLabel(p.Platform), p.Users, p.Percent);
        }

        sheet.Blank().Row(XlsxCell.Of("Segmentos de adopción", bold: true)).Header("Segmento", "Usuarios", "% de usuarios");
        foreach (var s in run.SegmentSummary)
        {
            sheet.Row(SegmentLabel(s.Segment), s.Users, s.Percent);
        }

        var tools = run.ToolSummary.Select(t => (t.Key, t.Label)).ToList();
        sheet.Blank().Row(XlsxCell.Of("Por departamento", bold: true))
            .Header([.. new[] { "Departamento", "Usuarios", "Adopción promedio (%)" }, .. tools.Select(t => $"% {t.Label}"),
                "% inactivos", "Promedio de correos enviados", "Promedio de mensajes de Teams", "Promedio de reuniones de Teams"]);
        foreach (var d in run.DepartmentSummary)
        {
            sheet.Row([d.Department, d.Users, d.AverageAdoption, .. tools.Select(t => XlsxCell.Of(d.ToolPercent.GetValueOrDefault(t.Key))),
                d.InactivePercent, d.AverageEmailsSent, d.AverageTeamsMessages, d.AverageTeamsMeetings]);
        }
        return sheet;
    }

    internal static string PlatformLabel(string platform) => platform switch
    {
        "Movil" or "Mobile" => "Móvil",
        _ => platform,
    };

    internal static XlsxSheet PerUser(LicenseInsightRun run, IReadOnlyList<LicenseInsightUser> users)
    {
        var sheet = new XlsxSheet("Por usuario");
        if (run.NamesConcealed)
        {
            sheet.ColumnWidths.Add(120);
            sheet.Row(XlsxCell.Of("Sin detalle por usuario", bold: true));
            sheet.Row("El tenant tiene activado «Mostrar nombres ocultos de usuarios, grupos y sitios en todos los informes». Para ver el detalle, un administrador lo desactiva en el Centro de administración de Microsoft 365 → Configuración → Configuración de la organización → Servicios → Informes; la siguiente lectura traerá el detalle.");
            return sheet;
        }
        sheet.FreezeHeader = true;
        sheet.AutoFilter = true;
        sheet.ColumnWidths.AddRange([34, 26, 20, 20, 14, 12, 18, 11, 40, 8, 8, 11, 9, 9, 9, 9, 10, 11, 9, 32, 32, 28, 12, 12, 11, 20, 10, 8, 8, 8, 11, 11, 11, 13, 13, 12, 12, 16]);
        sheet.Header("UPN", "Nombre", "Departamento", "Cargo", "Ciudad", "País", "Empresa", "Habilitado", "Licencias", "Word", "Excel", "PowerPoint",
            "Outlook", "OneNote", "Correo", "Teams", "OneDrive", "SharePoint", "Copilot", "Herramientas incluidas", "No utiliza", "Incluidas sin datos de uso",
            "Herramientas medibles", "Herramientas usadas", "% de adopción", "Segmento", "Usa Windows", "Usa Mac", "Usa web", "Usa móvil",
            "Correos enviados", "Correos recibidos", "Correos leídos", "Mensajes en canales de Teams", "Mensajes en chats de Teams", "Llamadas de Teams",
            "Reuniones de Teams", "Última actividad en Microsoft 365");
        foreach (var u in users)
        {
            var d = ToDto(u, run.CopilotAvailable);
            sheet.Row(d.UserPrincipalName, d.DisplayName, d.Department, d.JobTitle, d.City, d.Country, d.CompanyName, YesNo(d.AccountEnabled),
                string.Join("; ", d.Licenses.Select(l => l.DisplayName)), YesNo(d.Word), YesNo(d.Excel), YesNo(d.PowerPoint), YesNo(d.Outlook),
                YesNo(d.OneNote), YesNo(d.Email), YesNo(d.Teams), YesNo(d.OneDrive), YesNo(d.SharePoint),
                run.CopilotAvailable ? YesNo(d.Copilot) : "Sin datos de uso", string.Join(", ", d.IncludedTools), string.Join(", ", d.UnusedTools),
                string.Join(", ", d.IncludedWithoutUsageData), d.MeasurableTools, d.ToolsUsed, d.AdoptionPercent, SegmentLabel(d.Segment),
                YesNo(d.UsesWindows), YesNo(d.UsesMac), YesNo(d.UsesWeb), YesNo(d.UsesMobile), d.EmailsSent, d.EmailsReceived, d.EmailsRead,
                d.TeamChatMessages, d.PrivateChatMessages, d.TeamsCalls, d.TeamsMeetings,
                d.LastActivityDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
        return sheet;
    }

    internal static XlsxSheet PerLicense(IReadOnlyList<LicenseInsightLicense> licenses, bool namesConcealed)
    {
        var sheet = new XlsxSheet("Por licencia") { FreezeHeader = true, AutoFilter = true };
        sheet.ColumnWidths.AddRange([40, 30, 12, 12, 12, 12, 14, 12, 18, 14, 14, 16, 12, 16, 50]);
        sheet.Header("Licencia", "SkuPartNumber", "Estado", "Compradas", "Asignadas", "Disponibles", "En advertencia", "Suspendidas",
            "Asignadas a cuentas deshabilitadas", "Usuarios analizados", "Usuarios activos", "Usuarios sin actividad", "% activos", "Adopción promedio (%)",
            "Herramientas incluidas");
        var noUsage = namesConcealed ? "Sin datos (nombres ocultos)" : "Sin datos de uso";
        foreach (var l in licenses)
        {
            sheet.Row(l.DisplayName, l.SkuPartNumber, l.CapabilityStatus, l.Unlimited ? "Ilimitada" : XlsxCell.Of(l.Purchased), l.Assigned,
                l.Unlimited ? "Ilimitada" : XlsxCell.Of(l.Available), l.Warning, l.Suspended, l.AssignedToDisabled, l.UsersAnalyzed,
                l.ActiveUsers is { } a ? a : noUsage, l.InactiveUsers is { } i ? i : noUsage, l.ActivePercent is { } p ? p : noUsage,
                l.AverageAdoption is { } avg ? avg : noUsage, l.IncludedTools);
        }
        return sheet;
    }
}
