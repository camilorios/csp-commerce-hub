using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.Learning;

public sealed class LearningOptions
{
    public const string Section = "Learning";

    /// <summary>Reads the public Microsoft Learn catalog (no key). Needs outbound HTTPS to learn.microsoft.com.</summary>
    public bool Enabled { get; set; } = true;

    public string CatalogUrl { get; set; } = "https://learn.microsoft.com/api/catalog/";

    /// <summary>Locale of titles and summaries (Learn falls back to English when there is no translation).</summary>
    public string Locale { get; set; } = "es-es";

    public TimeSpan RefreshInterval { get; set; } = TimeSpan.FromHours(24);
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromMinutes(30);
    public TimeSpan StartupDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Largest response accepted per product (the Azure catalog is the big one).</summary>
    public long MaxResponseBytes { get; set; } = 60L * 1024 * 1024;
}

/// <summary>Kind of Learn content: learningPath, module, certification or exam.</summary>
public static class LearnTypes
{
    public const string LearningPath = "learningPath";
    public const string Module = "module";
    public const string Certification = "certification";
    public const string Exam = "exam";

    public static readonly string[] All = [LearningPath, Module, Certification, Exam];

    /// <summary>The arrays of the Learn catalog response and the type each one holds.</summary>
    internal static readonly (string Array, string Type)[] Arrays =
        [("learningPaths", LearningPath), ("modules", Module), ("certifications", Certification), ("exams", Exam)];
}

public sealed record LearnItem(
    string Uid, string Type, string Title, string Summary, string Url, int? DurationMinutes,
    string[] Levels, string[] Roles, double Popularity, DateTimeOffset? LastModified, bool Microsoft365, bool Azure);

public sealed record LearnSnapshot(DateTimeOffset UpdatedAt, IReadOnlyList<LearnItem> Items);

/// <summary>
/// LEARN-01: the Microsoft Learn catalog cached in the API (portal-soporte «CatalogoLearn»). Users never call Microsoft:
/// the worker reads it once a day and keeps the last good copy if a read fails. Only metadata and https links to
/// learn.microsoft.com are kept.
/// </summary>
public sealed class LearnCatalogCache
{
    private volatile LearnSnapshot? _current;

    public LearnSnapshot? Current => _current;

    public void Publish(LearnSnapshot snapshot) => _current = snapshot;
}

public sealed class LearnCatalogReader(IHttpClientFactory factory, IOptions<LearningOptions> options, TimeProvider clock, ILogger<LearnCatalogReader> logger)
{
    public const string HttpClientName = "MicrosoftLearn";

    /// <summary>Learn product slugs read for each technology (as portal-soporte).</summary>
    internal static readonly string[] Microsoft365Products =
        ["m365", "office-365", "office-teams", "office-sp", "office-exchange-online", "microsoft-365-copilot", "microsoft-365-copilot-chat"];
    internal const string AzureProduct = "azure";

    private const int SummaryMaxLength = 320;

    /// <summary>
    /// Reads every product and merges by uid. Returns the new snapshot, or null when nothing could be read — or when some
    /// product failed and <paramref name="previous"/> exists (the last good catalog is kept rather than a partial one).
    /// </summary>
    public async Task<(LearnSnapshot? Snapshot, int Failures)> ReadAsync(LearnSnapshot? previous, CancellationToken ct)
    {
        var byUid = new Dictionary<string, LearnItem>(StringComparer.Ordinal);
        var failures = 0;
        foreach (var (product, azure) in Microsoft365Products.Select(p => (p, false)).Prepend((AzureProduct, true)))
        {
            try
            {
                foreach (var item in await ReadProductAsync(product, azure, ct))
                {
                    byUid[item.Uid] = byUid.TryGetValue(item.Uid, out var seen)
                        ? seen with { Microsoft365 = seen.Microsoft365 || item.Microsoft365, Azure = seen.Azure || item.Azure }
                        : item;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidDataException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                failures++;
                logger.LogWarning("Could not read the Microsoft Learn catalog for {Product}: {Error}", product, ex.GetType().Name);
            }
        }
        if (byUid.Count == 0 || (failures > 0 && previous is not null))
        {
            return (null, failures);
        }
        return (new LearnSnapshot(clock.GetUtcNow(), byUid.Values.OrderByDescending(i => i.Popularity).ToList()), failures);
    }

    private async Task<List<LearnItem>> ReadProductAsync(string product, bool azure, CancellationToken ct)
    {
        var o = options.Value;
        var url = $"{o.CatalogUrl}?locale={Uri.EscapeDataString(o.Locale)}&type=learningPaths,modules,certifications,exams&product={Uri.EscapeDataString(product)}";
        using var response = await factory.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > o.MaxResponseBytes)
        {
            throw new InvalidDataException("Microsoft Learn response too large.");
        }
        // Bounded read even without Content-Length.
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = await body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > o.MaxResponseBytes)
            {
                throw new InvalidDataException("Microsoft Learn response too large.");
            }
            buffer.Write(chunk, 0, n);
        }
        buffer.Position = 0;
        using var doc = await JsonDocument.ParseAsync(buffer, cancellationToken: ct);
        return Parse(doc.RootElement, azure);
    }

    internal static List<LearnItem> Parse(JsonElement root, bool azure)
    {
        var list = new List<LearnItem>();
        foreach (var (array, type) in LearnTypes.Arrays)
        {
            if (!root.TryGetProperty(array, out var items) || items.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var e in items.EnumerateArray())
            {
                var uid = Text(e, "uid");
                var title = Text(e, "title");
                var url = CleanUrl(Text(e, "url"));
                if (uid is null || title is null || url is null)
                {
                    continue;
                }
                var summary = Text(e, "summary") ?? Text(e, "subtitle") ?? "";
                if (summary.Length > SummaryMaxLength)
                {
                    summary = summary[..SummaryMaxLength] + "…";
                }
                list.Add(new LearnItem(
                    uid, type, title, summary, url,
                    e.TryGetProperty("duration_in_minutes", out var d) && d.ValueKind == JsonValueKind.Number && d.TryGetInt32(out var minutes) ? minutes : null,
                    Strings(e, "levels"), Strings(e, "roles"),
                    e.TryGetProperty("popularity", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0,
                    DateTimeOffset.TryParse(Text(e, "last_modified"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var modified) ? modified.ToUniversalTime() : null,
                    Microsoft365: !azure, Azure: azure));
            }
        }
        return list;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

    private static string[] Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())).Select(x => x.GetString()!).ToArray()
            : [];

    /// <summary>Only https links to learn.microsoft.com, without the query (tracking parameters).</summary>
    internal static string? CleanUrl(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
        u.Host.Equals("learn.microsoft.com", StringComparison.OrdinalIgnoreCase)
            ? u.GetLeftPart(UriPartial.Path)
            : null;
}

/// <summary>Refreshes the cache once a day (every <see cref="LearningOptions.RetryInterval"/> after a failed read).</summary>
public sealed class LearnCatalogWorker(LearnCatalogReader reader, LearnCatalogCache cache, IOptions<LearningOptions> options, TimeProvider clock, ILogger<LearnCatalogWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (!o.Enabled)
        {
            logger.LogInformation("Microsoft Learn catalog is off (Learning:Enabled=false)");
            return;
        }
        try
        {
            await Task.Delay(o.StartupDelay, clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                var ok = await RefreshAsync(stoppingToken);
                await Task.Delay(ok ? o.RefreshInterval : o.RetryInterval, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    /// <summary>One refresh; true when every product was read.</summary>
    public async Task<bool> RefreshAsync(CancellationToken ct)
    {
        var (snapshot, failures) = await reader.ReadAsync(cache.Current, ct);
        if (snapshot is not null)
        {
            cache.Publish(snapshot);
            logger.LogInformation("Microsoft Learn catalog updated: {Items} items ({Failures} failed reads)", snapshot.Items.Count, failures);
        }
        return snapshot is not null && failures == 0;
    }
}
