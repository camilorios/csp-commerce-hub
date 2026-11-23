using System.Text.Json;
using System.Text.Json.Serialization;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Support;

/// <summary>Managed-services plan level, from the lowest to the highest (PLANS-CAT-01).</summary>
public enum ManagedPlanTier
{
    Business = 1,
    Enterprise = 2,
    VIP = 3,
}

/// <summary>Kind of activity in the support matrix: a request (a change the customer asks for) or an incident (something broken).</summary>
public enum PlanActivityType
{
    Request,
    Incident,
}

/// <summary>
/// One support activity and the line that attends it in each plan: 0 = not included, 1 = L1, 2 = L2, 3 = L3.
/// </summary>
public sealed record PlanActivityDto(string Id, string Area, PlanActivityType Type, string Name, Dictionary<ManagedPlanTier, int> Levels);

/// <summary>An area of a service line (PLANS-M365-02) and the admin center where its activities are done, when known.</summary>
public sealed record PlanAreaDto(string Name, string? AdminCenter);

/// <summary>
/// The activities of one service line. <c>Areas</c> is optional (PLANS-M365-02): the areas in display order with their
/// admin center; a line without it groups its activities by <c>Area</c> as before.
/// </summary>
public sealed record PlanActivityLineDto(ManagedServiceLine ServiceLine, List<PlanActivityDto> Activities, List<PlanAreaDto>? Areas = null);

/// <summary>The versioned matrix of what each managed-services plan includes, per service line.</summary>
public sealed record PlanActivitiesDto(string Version, string Source, List<ManagedPlanTier> Plans, List<PlanActivityLineDto> ServiceLines);

/// <summary>The plan a customer holds on one service line, or none (<c>Tier</c> null).</summary>
public sealed record CustomerPlanLineDto(ManagedServiceLine ServiceLine, ManagedPlanTier? Tier, string? PlanName, DateTimeOffset? Since);

public sealed record CustomerPlanDto(List<CustomerPlanLineDto> Lines);

/// <summary>
/// PLANS-CAT-01: the matrix of support activities per plan (Business, Enterprise, VIP) and level (L1, L2, L3), ported
/// from portal-soporte as versioned data (<c>Support/PlanActivities/plan-activities.json</c>, embedded in the API) instead
/// of code. Microsoft 365 has the full matrix; Azure is an empty, documented slot until the partner publishes its own.
/// </summary>
public static class PlanActivities
{
    public const string ResourceName = "CspCommerce.Api.Support.PlanActivities.plan-activities.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly Lazy<PlanActivitiesDto> Matrix = new(Load);

    public static PlanActivitiesDto Current => Matrix.Value;

    private static PlanActivitiesDto Load()
    {
        using var stream = typeof(PlanActivities).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Missing embedded resource {ResourceName}.");
        var matrix = JsonSerializer.Deserialize<PlanActivitiesDto>(stream, JsonOptions)
            ?? throw new InvalidOperationException("The plan activities matrix is empty.");
        Validate(matrix);
        return matrix;
    }

    /// <summary>
    /// Fails at startup (and in tests) on a malformed matrix: unknown level, a plan missing, duplicated IDs, or (when a line
    /// declares its areas) a duplicated area or an activity in an undeclared one.
    /// </summary>
    internal static void Validate(PlanActivitiesDto matrix)
    {
        foreach (var line in matrix.ServiceLines.Where(l => l.Areas is not null))
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var area in line.Areas!)
            {
                if (string.IsNullOrWhiteSpace(area.Name) || !names.Add(area.Name))
                {
                    throw new InvalidOperationException($"{line.ServiceLine} has an empty or duplicated area '{area.Name}'.");
                }
            }
            if (line.Activities.FirstOrDefault(a => !names.Contains(a.Area)) is { } orphan)
            {
                throw new InvalidOperationException($"Plan activity {orphan.Id} is in area '{orphan.Area}', which {line.ServiceLine} does not declare.");
            }
        }
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var activity in matrix.ServiceLines.SelectMany(l => l.Activities))
        {
            if (!ids.Add(activity.Id))
            {
                throw new InvalidOperationException($"Duplicated plan activity {activity.Id}.");
            }
            if (string.IsNullOrWhiteSpace(activity.Name) || string.IsNullOrWhiteSpace(activity.Area))
            {
                throw new InvalidOperationException($"Plan activity {activity.Id} needs an area and a name.");
            }
            foreach (var plan in matrix.Plans)
            {
                if (!activity.Levels.TryGetValue(plan, out var level) || level is < 0 or > 3)
                {
                    throw new InvalidOperationException($"Plan activity {activity.Id} needs a level 0-3 for {plan}.");
                }
            }
        }
    }

    /// <summary>Activities of one service line.</summary>
    public static IReadOnlyList<PlanActivityDto> For(ManagedServiceLine line) =>
        Current.ServiceLines.FirstOrDefault(l => l.ServiceLine == line)?.Activities ?? [];

    /// <summary>
    /// The plan level a name or SKU stands for ("MS-M365-ENTERPRISE", "VIP", " enterprise "); null when none matches.
    /// VIP is checked first, then Enterprise, so "Enterprise VIP" reads as VIP.
    /// </summary>
    public static ManagedPlanTier? ParseTier(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        if (text.Contains("VIP", StringComparison.OrdinalIgnoreCase))
        {
            return ManagedPlanTier.VIP;
        }
        if (text.Contains("ENTERPRISE", StringComparison.OrdinalIgnoreCase))
        {
            return ManagedPlanTier.Enterprise;
        }
        return text.Contains("BUSINESS", StringComparison.OrdinalIgnoreCase) ? ManagedPlanTier.Business : null;
    }

    /// <summary>
    /// The customer's plan on each service line, from the managed-services plans delivered in the Hub (MANAGED-01). The
    /// level comes from the catalog SKU (the stable key) and falls back to the name, since the partner can rename a plan.
    /// </summary>
    public static async Task<CustomerPlanDto> CustomerPlanAsync(AppDbContext db, Guid organizationId, DateTimeOffset asOf, CancellationToken ct)
    {
        var active = await ManagedServicePlans.ActiveAsync(db, organizationId, asOf, ct);
        var itemIds = active.Select(p => p.CatalogItemId).ToList();
        var skus = await db.CatalogItems.AsNoTracking().Where(i => itemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.Sku, ct);
        var lines = new List<CustomerPlanLineDto>();
        foreach (var line in Enum.GetValues<ManagedServiceLine>())
        {
            var plan = active.FirstOrDefault(p => p.ServiceLine == line);
            lines.Add(plan is null
                ? new(line, null, null, null)
                : new(line, ParseTier(skus.GetValueOrDefault(plan.CatalogItemId)) ?? ParseTier(plan.Name), plan.Name, plan.Since));
        }
        return new(lines);
    }

    public static IEndpointRouteBuilder MapPlanActivityEndpoints(this IEndpointRouteBuilder app)
    {
        // The matrix is the same for every customer and holds no customer data: any signed-in user may read it.
        app.MapGet("/api/v1/plan-activities", () => Results.Ok(Current)).WithTags("Support").Produces<PlanActivitiesDto>();
        app.MapGet("/api/v1/organizations/{organizationId:guid}/plan", CustomerPlanEndpointAsync).WithTags("Support").Produces<CustomerPlanDto>();
        return app;
    }

    private static async Task<IResult> CustomerPlanEndpointAsync(Guid organizationId, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        // The organization filter turns organizations the caller does not belong to into 404.
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        return Results.Ok(await CustomerPlanAsync(db, organizationId, clock.GetUtcNow(), ct));
    }
}
