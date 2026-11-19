using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace CspCommerce.Api.Support;

/// <summary>HOME-01: how a Microsoft service is doing, as its public status feed shows it.</summary>
public enum ServiceHealth
{
    Operational,
    Degraded,
    Outage,

    /// <summary>The feed was never read (or not yet).</summary>
    Unknown,
}

/// <summary>One row of the card: Microsoft 365, Power Platform or Microsoft Azure.</summary>
public sealed record ServiceStatusDto(string Key, string Name, ServiceHealth Health, DateTimeOffset? UpdatedAt, string Link, bool Stale);

/// <summary>An active event (degradation or outage) Microsoft published. Public data: no customer or personal data.</summary>
public sealed record ServiceEventDto(string Source, string Title, string Description, string Status, DateTimeOffset? PublishedAt, string Link, bool Severe);

/// <summary>The last read of the feeds, replaced whole on each refresh.</summary>
public sealed record ServiceStatusSnapshotDto(DateTimeOffset? CheckedAt, IReadOnlyList<ServiceStatusDto> Services, IReadOnlyList<ServiceEventDto> Events);

/// <summary>HOME-01: <c>ServiceStatus:*</c>.</summary>
public sealed class ServiceStatusOptions
{
    public const string Section = "ServiceStatus";

    /// <summary>Reads Microsoft's public status feeds in the background. Off in tests; on in appsettings.json.</summary>
    public bool Enabled { get; set; }

    /// <summary>Minutes between reads (portal-soporte read every 2).</summary>
    [Range(1, 120)]
    public int RefreshMinutes { get; set; } = 5;

    /// <summary>After this many minutes without a successful read of a feed, its row is marked stale.</summary>
    [Range(5, 1440)]
    public int StaleAfterMinutes { get; set; } = 30;
}

/// <summary>
/// HOME-01: the public feeds of status.cloud.microsoft (Microsoft 365, Power Platform) and Azure Status, ported from
/// portal-soporte <c>EstadoServicios.cs</c>. Safe XML (no DTD, no external entities), at most 1 MB per feed, at most 20
/// items, text cleaned of HTML, and links only to Microsoft's official status pages.
/// </summary>
public static partial class ServiceStatusFeed
{
    public sealed record Source(string Key, string Name, string Origin, string Url);

    public sealed record FeedItem(string Title, string Description, string Status, DateTimeOffset? PublishedAt, string Link);

    public sealed record Feed(IReadOnlyList<FeedItem> Items, DateTimeOffset? BuiltAt);

    public static readonly Source[] Sources =
    [
        new("m365", "Microsoft 365", "Microsoft 365", "https://status.cloud.microsoft/api/feed/mac"),
        new("powerplatform", "Power Platform", "Power Platform", "https://status.cloud.microsoft/api/feed/ppac"),
        new("azure", "Microsoft Azure", "Azure", "https://rssfeed.azure.status.microsoft/en-us/status/feed/"),
    ];

    public const int MaxBytes = 1_000_000;
    public const int MaxItems = 20;
    public const int MaxEvents = 10;

    public static async Task<Feed> ReadAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxBytes)
            {
                throw new InvalidDataException("The status feed is larger than allowed.");
            }
        }
        buffer.Position = 0;
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersFromEntities = 0 };
        using var reader = XmlReader.Create(buffer, settings);
        var doc = XDocument.Load(reader);
        var built = ParseDate(doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "lastBuildDate")?.Value ?? "");
        var items = doc.Descendants().Where(e => e.Name.LocalName == "item").Take(MaxItems).Select(item =>
        {
            string V(string name) => item.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() ?? "";
            return new FeedItem(V("title"), V("description"), V("status"), ParseDate(V("pubDate")), V("link"));
        }).ToList();
        return new Feed(items, built);
    }

    /// <summary>The service's row and its active events. «Available» is the normal item of the Microsoft 365 feeds, not an incident.</summary>
    public static (ServiceStatusDto Service, List<ServiceEventDto> Events) Evaluate(Source source, Feed feed, bool stale)
    {
        var events = new List<ServiceEventDto>();
        foreach (var it in feed.Items)
        {
            if (IsNormal(it.Status))
            {
                continue;
            }
            var title = Clean(it.Title, 120);
            if (title.Length == 0)
            {
                title = source.Origin;
            }
            var severe = new[] { it.Status, title }.Any(s => s.Contains("Interruption", StringComparison.OrdinalIgnoreCase) || s.Contains("Outage", StringComparison.OrdinalIgnoreCase));
            events.Add(new ServiceEventDto(source.Origin, title, Clean(it.Description, 380), Clean(it.Status, 60), it.PublishedAt, SafeLink(it.Link, source.Origin), severe));
        }
        var health = events.Count == 0 ? ServiceHealth.Operational : events.Any(e => e.Severe) ? ServiceHealth.Outage : ServiceHealth.Degraded;
        var updated = feed.Items.Select(i => i.PublishedAt).Where(d => d.HasValue).DefaultIfEmpty(feed.BuiltAt).Max() ?? feed.BuiltAt;
        return (new ServiceStatusDto(source.Key, source.Name, health, updated, SafeLink("", source.Origin), stale), events);
    }

    private static bool IsNormal(string status) =>
        string.IsNullOrWhiteSpace(status)
            ? false
            : new[] { "Available", "Operational", "Resolved", "Restored" }.Any(s => status.Contains(s, StringComparison.OrdinalIgnoreCase)) ||
              status.Equals("Normal", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s(Z|GMT|UT)$")]
    private static partial Regex UtcSuffix();

    /// <summary>The feeds carry encoded HTML: decode, strip tags, collapse spaces and cut. The web escapes it again when rendering.</summary>
    public static string Clean(string text, int max)
    {
        var t = WebUtility.HtmlDecode(text);
        t = Tags().Replace(t, " ");
        t = WebUtility.HtmlDecode(t);
        t = Spaces().Replace(t, " ").Trim();
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    public static DateTimeOffset? ParseDate(string s)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            return null;
        }
        s = UtcSuffix().Replace(s, " +0000");
        return DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToUniversalTime() : null;
    }

    /// <summary>Only links to Microsoft's official status pages; anything else becomes the source's status page.</summary>
    public static string SafeLink(string url, string origin)
    {
        var fallback = origin == "Azure" ? "https://azure.status.microsoft/en-us/status/" : "https://status.cloud.microsoft/";
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps &&
               (u.Host == "status.cloud.microsoft" || u.Host == "azure.status.microsoft")
            ? u.ToString()
            : fallback;
    }
}

/// <summary>
/// HOME-01: reads the public status feeds every <see cref="ServiceStatusOptions.RefreshMinutes"/> and keeps the result in
/// memory, so customers never call Microsoft and every replica serves its own cached copy. A feed that fails keeps its
/// last good read (marked stale after <see cref="ServiceStatusOptions.StaleAfterMinutes"/>).
/// </summary>
public sealed class ServiceStatusMonitor(
    IHttpClientFactory httpClients,
    Microsoft.Extensions.Options.IOptions<ServiceStatusOptions> options,
    TimeProvider clock,
    ILogger<ServiceStatusMonitor> logger) : BackgroundService
{
    public const string HttpClientName = "ServiceStatus";

    private readonly Dictionary<string, (ServiceStatusFeed.Feed Feed, DateTimeOffset ReadAt)> _reads = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile ServiceStatusSnapshotDto _current = new(null,
        ServiceStatusFeed.Sources.Select(s => new ServiceStatusDto(s.Key, s.Name, ServiceHealth.Unknown, null, ServiceStatusFeed.SafeLink("", s.Origin), false)).ToList(),
        []);

    public ServiceStatusSnapshotDto Current => _current;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            await RefreshAsync(stoppingToken);
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(options.Value.RefreshMinutes), clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One read of every feed (also used by tests).</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var http = httpClients.CreateClient(HttpClientName);
            var now = clock.GetUtcNow();
            var reads = ServiceStatusFeed.Sources.Select(async s =>
            {
                try
                {
                    using var response = await http.GetAsync(s.Url, HttpCompletionOption.ResponseHeadersRead, ct);
                    response.EnsureSuccessStatusCode();
                    await using var stream = await response.Content.ReadAsStreamAsync(ct);
                    return (s.Key, Feed: (ServiceStatusFeed.Feed?)await ServiceStatusFeed.ReadAsync(stream, ct));
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogWarning("Could not read the {Source} status feed: {Error}", s.Name, ex.GetType().Name);
                    return (s.Key, Feed: (ServiceStatusFeed.Feed?)null);
                }
            }).ToList();
            foreach (var (key, feed) in await Task.WhenAll(reads))
            {
                if (feed is not null)
                {
                    _reads[key] = (feed, now);
                }
            }

            var services = new List<ServiceStatusDto>();
            var events = new List<ServiceEventDto>();
            var staleAfter = TimeSpan.FromMinutes(options.Value.StaleAfterMinutes);
            foreach (var source in ServiceStatusFeed.Sources)
            {
                if (_reads.TryGetValue(source.Key, out var read))
                {
                    var (service, evs) = ServiceStatusFeed.Evaluate(source, read.Feed, now - read.ReadAt > staleAfter);
                    services.Add(service);
                    events.AddRange(evs);
                }
                else
                {
                    services.Add(new ServiceStatusDto(source.Key, source.Name, ServiceHealth.Unknown, null, ServiceStatusFeed.SafeLink("", source.Origin), false));
                }
            }
            var checkedAt = _reads.Count == 0 ? (DateTimeOffset?)null : _reads.Values.Max(r => r.ReadAt);
            _current = new ServiceStatusSnapshotDto(checkedAt, services,
                events.OrderByDescending(e => e.Severe).ThenByDescending(e => e.PublishedAt ?? DateTimeOffset.MinValue).Take(ServiceStatusFeed.MaxEvents).ToList());
        }
        finally
        {
            _gate.Release();
        }
    }
}
