using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>
/// CATALOG-SYNC-02: which NCE term/billing-cycle combinations the catalog sync creates drafts for
/// (<see cref="PartnerCenterOptions.CatalogDraftTermCycles"/>). By default the ones the partner sells: an annual term billed
/// monthly and a monthly term billed monthly.
/// </summary>
public static class CatalogDraftTerms
{
    /// <summary>Annual term billed monthly and monthly term billed monthly.</summary>
    public const string Default = "P1Y/monthly,P1M/monthly";

    public const string ConfigurationKey = PartnerCenterOptions.Section + ":" + nameof(PartnerCenterOptions.CatalogDraftTermCycles);

    /// <summary>
    /// The configured combinations, normalized (<c>P1Y/monthly</c>), in order and without repeats; the default when nothing
    /// is configured. Null when an entry is not a combination the portal can sell (startup validation rejects it).
    /// </summary>
    public static IReadOnlyList<string>? Parse(IEnumerable<string?>? entries)
    {
        var values = (entries ?? [])
            .SelectMany(e => (e ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToList();
        if (values.Count == 0)
        {
            values = [.. Default.Split(',')];
        }
        var result = new List<string>();
        foreach (var value in values)
        {
            var parts = value.Split('/', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !NceRules.IsSupportedTerm(parts[0], parts[1]))
            {
                return null;
            }
            var combination = Key(parts[0], parts[1]);
            if (!result.Contains(combination))
            {
                result.Add(combination);
            }
        }
        return result;
    }

    /// <summary>The effective combinations of the options (the default if the configuration is invalid, which startup rejects anyway).</summary>
    public static IReadOnlyList<string> Allowed(PartnerCenterOptions options) =>
        Parse(options.CatalogDraftTermCycles) ?? Parse(null)!;

    public static string Key(string? term, string? cycle) => $"{term?.Trim().ToUpperInvariant()}/{cycle?.Trim().ToLowerInvariant()}";

    /// <summary>
    /// A single comma-separated value (<c>PartnerCenter__CatalogDraftTermCycles=P1Y/monthly,P1M/monthly</c>) is not bound to
    /// an array by the configuration binder: it is read here and added to the list.
    /// </summary>
    internal sealed class CommaSeparatedValue(IConfiguration configuration) : IPostConfigureOptions<PartnerCenterOptions>
    {
        public void PostConfigure(string? name, PartnerCenterOptions options)
        {
            if (configuration[ConfigurationKey] is { } raw)
            {
                options.CatalogDraftTermCycles = [.. options.CatalogDraftTermCycles ?? [], raw];
            }
        }
    }
}
