using System.Reflection;
using System.Text.Json;

namespace CspCommerce.Api.Learning;

public sealed record LearnItemDto(
    string Uid, string Type, string Title, string Summary, string Url, int? DurationMinutes, List<string> Levels, List<string> Roles,
    bool Microsoft365, bool Azure, DateTimeOffset? LastModified);

/// <summary>
/// One page of the catalog. <c>Ready=false</c> while the first read has not finished (or the catalog is off:
/// <c>Enabled=false</c>). <c>Recommended</c> only on the first page without filters other than the technology.
/// </summary>
public sealed record LearnCatalogPageDto(
    bool Enabled,
    bool Ready,
    DateTimeOffset? UpdatedAt,
    List<LearnItemDto> Items,
    int Page,
    int PageSize,
    int TotalCount,
    List<string> Roles,
    List<LearnItemDto> Recommended);

/// <summary>LEARN-01: the partner's recommended Learn items per technology (<c>Learning/recomendadas.json</c>, versioned).</summary>
public sealed class LearnRecommendations
{
    public const string M365 = "m365";
    public const string Azure = "azure";

    /// <summary>Keys of the file (as in portal-soporte) mapped to the technology filter.</summary>
    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft 365"] = M365,
        ["Microsoft Azure"] = Azure,
    };

    public IReadOnlyDictionary<string, string[]> ByTechnology { get; }

    public LearnRecommendations() : this(Load())
    {
    }

    public LearnRecommendations(IReadOnlyDictionary<string, string[]> byTechnology) => ByTechnology = byTechnology;

    internal static IReadOnlyDictionary<string, string[]> Load()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CspCommerce.Api.Learning.recomendadas.json")
            ?? throw new InvalidOperationException("Learning/recomendadas.json is not embedded.");
        var raw = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream) ?? [];
        return raw.Where(kv => Keys.ContainsKey(kv.Key))
            .ToDictionary(kv => Keys[kv.Key], kv => kv.Value.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct().ToArray());
    }
}

public static class LearningEndpoints
{
    public const int DefaultPageSize = 24;
    public const int MaxPageSize = 60;
    public const int MaxRoles = 30;
    public const int MaxQueryLength = 80;

    public static IServiceCollection AddLearning(this IServiceCollection services)
    {
        services.AddOptions<LearningOptions>().BindConfiguration(LearningOptions.Section)
            .Validate(o => Uri.TryCreate(o.CatalogUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
                           u.Host.Equals("learn.microsoft.com", StringComparison.OrdinalIgnoreCase),
                "Learning:CatalogUrl must be an https URL on learn.microsoft.com.")
            .Validate(o => o.RefreshInterval > TimeSpan.Zero && o.RetryInterval > TimeSpan.Zero, "Learning intervals must be positive.")
            .Validate(o => o.MaxResponseBytes > 0, "Learning:MaxResponseBytes must be positive.")
            .ValidateOnStart();
        services.AddHttpClient(LearnCatalogReader.HttpClientName, http => http.Timeout = TimeSpan.FromMinutes(2));
        services.AddSingleton<LearnCatalogCache>();
        services.AddSingleton<LearnCatalogReader>();
        services.AddSingleton(_ => new LearnRecommendations());
        services.AddSingleton<LearnCatalogWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<LearnCatalogWorker>());
        return services;
    }

    public static IEndpointRouteBuilder MapLearningEndpoints(this IEndpointRouteBuilder app)
    {
        // Public Microsoft content: any signed-in user (customers and partner staff).
        app.MapGet("/api/v1/learning/catalog", GetCatalog).WithTags("Learning").Produces<LearnCatalogPageDto>()
            .WithSummary("Catálogo de Microsoft Learn (Microsoft 365 y Azure) en caché, con filtros y recomendadas del partner.");
        return app;
    }

    private static LearnItemDto ToDto(LearnItem i) =>
        new(i.Uid, i.Type, i.Title, i.Summary, i.Url, i.DurationMinutes, [.. i.Levels], [.. i.Roles], i.Microsoft365, i.Azure, i.LastModified);

    internal static IResult GetCatalog(
        LearnCatalogCache cache, LearnRecommendations recommendations, Microsoft.Extensions.Options.IOptions<LearningOptions> options,
        string? technology = null, string? type = null, string? level = null, string? role = null, string? q = null, string? sort = null,
        int page = 1, int pageSize = DefaultPageSize)
    {
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var snapshot = cache.Current;
        if (!options.Value.Enabled || snapshot is null)
        {
            return Results.Ok(new LearnCatalogPageDto(options.Value.Enabled, false, null, [], 1, pageSize, 0, [], []));
        }

        // Unknown values are ignored, like portal-soporte.
        technology = technology is LearnRecommendations.M365 or LearnRecommendations.Azure ? technology : null;
        type = LearnTypes.All.Contains(type) ? type : null;
        level = level is "beginner" or "intermediate" or "advanced" ? level : null;
        var search = (q ?? "").Trim();
        if (search.Length > MaxQueryLength)
        {
            search = search[..MaxQueryLength];
        }
        // Roles offered: the most frequent ones in the catalog.
        var roles = snapshot.Items.SelectMany(i => i.Roles).GroupBy(r => r).OrderByDescending(g => g.Count()).Take(MaxRoles)
            .Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
        role = role is not null && roles.Contains(role) ? role : null;

        IEnumerable<LearnItem> items = snapshot.Items;
        if (technology == LearnRecommendations.M365)
        {
            items = items.Where(i => i.Microsoft365);
        }
        else if (technology == LearnRecommendations.Azure)
        {
            items = items.Where(i => i.Azure);
        }
        if (type is not null)
        {
            items = items.Where(i => i.Type == type);
        }
        if (level is not null)
        {
            items = items.Where(i => i.Levels.Contains(level));
        }
        if (role is not null)
        {
            items = items.Where(i => i.Roles.Contains(role));
        }
        if (search.Length > 0)
        {
            items = items.Where(i => i.Title.Contains(search, StringComparison.OrdinalIgnoreCase) || i.Summary.Contains(search, StringComparison.OrdinalIgnoreCase));
        }
        items = sort == "recent"
            ? items.OrderByDescending(i => i.LastModified ?? DateTimeOffset.MinValue)
            : items.OrderByDescending(i => i.Popularity);
        var list = items.ToList();
        var pages = Math.Max(1, (int)Math.Ceiling(list.Count / (double)pageSize));
        page = Math.Clamp(page, 1, pages);

        var recommended = new List<LearnItemDto>();
        if (page == 1 && type is null && level is null && role is null && search.Length == 0)
        {
            var keys = technology is null ? [LearnRecommendations.M365, LearnRecommendations.Azure] : new[] { technology };
            var byUid = snapshot.Items.ToDictionary(i => i.Uid, StringComparer.Ordinal);
            recommended = keys.SelectMany(k => recommendations.ByTechnology.GetValueOrDefault(k) ?? [])
                .Distinct()
                .Select(u => byUid.GetValueOrDefault(u))
                .OfType<LearnItem>()
                .Select(ToDto)
                .ToList();
        }

        return Results.Ok(new LearnCatalogPageDto(
            true, true, snapshot.UpdatedAt, list.Skip((page - 1) * pageSize).Take(pageSize).Select(ToDto).ToList(), page, pageSize, list.Count, roles, recommended));
    }
}
