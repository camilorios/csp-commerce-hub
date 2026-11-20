using System.Globalization;
using System.IO.Compression;
using System.Text;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

public sealed record PriceListSummaryDto(string Market, string Currency, int Rows, int Products, DateTimeOffset ImportedAt);

/// <summary>A price-list offer as shown in the catalog builder: partner cost, Microsoft ERP and catalog status.</summary>
public sealed record PriceListOfferDto(
    string ProductId, string SkuId, string ProductTitle, string SkuTitle, string? TermDuration, string? BillingCycle, string? Segment,
    decimal CostUsd, decimal? ErpPriceUsd, string? SuggestedCategorySlug, bool IsAddOn, bool IsRecommended, Guid? CatalogItemId);

/// <param name="BelowCost">Items or customer prices whose fixed price is now below the new cost (see GET /admin/below-cost).</param>
public sealed record ApplyCostsResultDto(int Updated, int Unchanged, int NotInPriceList, int BelowCost = 0);

/// <summary>
/// Imports the Partner Center NCE license-based price list (CSV or the zip Partner Center downloads) and uses it to
/// build and reprice the catalog. The price-sheet API only supports App+User tokens of an Admin/Sales Agent, so the
/// partner downloads the file from Partner Center → Pricing → Price lists → License-based services and uploads it here.
/// </summary>
public static class PriceListEndpoints
{
    public const long MaxUploadBytes = 200L * 1024 * 1024;

    // Bounds for untrusted files: a small zip can expand to gigabytes, and a quoted field can grow without end.
    public const long MaxUncompressedBytes = 1024L * 1024 * 1024;
    public const int MaxRows = 2_000_000;
    public const int MaxFieldChars = 8_000;
    public const int MaxFields = 64;

    /// <summary>
    /// Best-selling licenses offered as a starting catalog, matched on SKU title (normalized). Keeps the catalog
    /// focused instead of importing thousands of SKUs. Titles follow the NCE price list naming.
    /// </summary>
    public static readonly IReadOnlyList<(string Title, string Category, bool AddOn)> Recommended =
    [
        ("Microsoft 365 Business Basic", "business", false),
        ("Microsoft 365 Business Standard", "business", false),
        ("Microsoft 365 Business Premium", "business", false),
        ("Microsoft 365 E3", "enterprise", false),
        ("Microsoft 365 E3 (no Teams)", "enterprise", false),
        ("Microsoft 365 E5", "enterprise", false),
        ("Microsoft 365 E5 (no Teams)", "enterprise", false),
        ("Microsoft 365 F1", "frontline", false),
        ("Microsoft 365 F3", "frontline", false),
        ("Office 365 E1", "office-365", false),
        ("Office 365 E1 (no Teams)", "office-365", false),
        ("Office 365 E3", "office-365", false),
        ("Office 365 E3 (no Teams)", "office-365", false),
        ("Office 365 E5", "office-365", false),
        ("Microsoft 365 Apps for business", "apps-only", false),
        ("Microsoft 365 Apps for enterprise", "apps-only", false),
        ("Exchange Online (Plan 1)", "addon-comms", true),
        ("Exchange Online (Plan 2)", "addon-comms", true),
        ("Exchange Online Archiving for Exchange Online", "addon-compliance", true),
        ("Microsoft Teams Essentials", "addon-comms", true),
        ("Microsoft Teams Enterprise", "addon-comms", true),
        ("Microsoft Teams Premium", "addon-comms", true),
        ("Microsoft Teams Phone Standard", "addon-comms", true),
        ("Microsoft Teams Audio Conferencing with dial-out to USA/CAN", "addon-comms", true),
        ("Microsoft 365 Copilot", "addon-ai", true),
        ("Power BI Pro", "addon-ai", true),
        ("Power BI Premium Per User", "addon-ai", true),
        ("Microsoft Defender for Business", "addon-security", true),
        ("Microsoft Defender for Endpoint P1", "addon-security", true),
        ("Microsoft Defender for Endpoint P2", "addon-security", true),
        ("Microsoft Defender for Office 365 (Plan 1)", "addon-security", true),
        ("Microsoft Defender for Office 365 (Plan 2)", "addon-security", true),
        ("Microsoft Entra ID P1", "addon-security", true),
        ("Microsoft Entra ID P2", "addon-security", true),
        ("Microsoft Intune Plan 1", "addon-device", true),
        ("Microsoft Intune Suite", "addon-device", true),
        ("Visio Plan 2", "addon-device", true),
        ("Project Plan 3", "addon-device", true),
        ("Project Plan 5", "addon-device", true),
    ];

    private static readonly Dictionary<string, (string Category, bool AddOn)> RecommendedByTitle =
        Recommended.ToDictionary(r => Normalize(r.Title), r => (r.Category, r.AddOn));

    public static IEndpointRouteBuilder MapPriceListEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/v1/marketplace/admin/price-list").WithTags("Marketplace");
        g.MapPost("/", UploadAsync).Produces<PriceListSummaryDto>().RequireAuthorization(Policies.ManageCatalog).DisableAntiforgery()
            // The form limit (128 MB by default) must be raised too, or files between 128 and 200 MB fail while binding.
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxUploadBytes),
                new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = MaxUploadBytes });
        g.MapGet("/", SummaryAsync).Produces<PriceListSummaryDto>().RequireAuthorization(Policies.PartnerStaff);
        g.MapGet("/offers", OffersAsync).Produces<List<PriceListOfferDto>>().RequireAuthorization(Policies.PartnerStaff);
        g.MapPost("/apply-costs", ApplyCostsAsync).Produces<ApplyCostsResultDto>().RequireAuthorization(Policies.ManageCatalog);
        return app;
    }

    /// <summary>CATALOG-SYNC-01: the starting-catalog category and add-on flag of a recommended license title, if it is one.</summary>
    public static (string Category, bool AddOn)? RecommendedFor(string? title) =>
        title is not null && RecommendedByTitle.TryGetValue(Normalize(title), out var r) ? r : null;

    public static string Normalize(string title) =>
        new string(title.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()).Replace("  ", " ").Trim();

    private static async Task<IResult> UploadAsync(IFormFile? file, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Upload the license-based price list (.csv or .zip)."] });
        }

        List<PriceListEntry> entries;
        try
        {
            await using var stream = file.OpenReadStream();
            entries = await ParseAsync(stream, clock.GetUtcNow(), ct);
        }
        catch (FormatException e)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [e.Message] });
        }
        if (entries.Count == 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["No current license-based prices were found in the file."] });
        }
        if (entries.Select(e => e.Currency).Distinct().ToList() is { Count: > 1 } or [not "USD"])
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["The price list must be in USD (the platform bills in USD)."] });
        }

        // A new file replaces the previous list for its markets, so prices always reflect one download.
        var markets = entries.Select(e => e.Market).Distinct().ToList();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.PriceListEntries.IgnoreQueryFilters().Where(e => markets.Contains(e.Market)).ExecuteDeleteAsync(ct);
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        foreach (var batch in entries.Chunk(2000))
        {
            db.PriceListEntries.AddRange(batch);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        await tx.CommitAsync(ct);

        return Results.Ok(await SummarizeAsync(db, ct));
    }

    private static async Task<PriceListSummaryDto?> SummarizeAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = (await db.PriceListEntries.AsNoTracking().Select(e => new { e.Market, e.Currency, e.ProductId, e.CreatedAt }).ToListAsync(ct))
            .GroupBy(e => new { e.Market, e.Currency })
            .Select(g => new { g.Key.Market, g.Key.Currency, Rows = g.Count(), Products = g.Select(e => e.ProductId).Distinct().Count(), ImportedAt = g.Max(e => e.CreatedAt) })
            .ToList();
        var first = rows.OrderByDescending(r => r.Rows).FirstOrDefault();
        return first is null ? null : new PriceListSummaryDto(first.Market, first.Currency, first.Rows, first.Products, first.ImportedAt);
    }

    private static async Task<IResult> SummaryAsync(AppDbContext db, CancellationToken ct) =>
        await SummarizeAsync(db, ct) is { } s ? Results.Ok(s) : Results.NotFound();

    /// <summary>Recommended offers by default; with <paramref name="search"/>, any offer whose product or SKU title matches.</summary>
    private static async Task<IResult> OffersAsync(AppDbContext db, string? search = null, CancellationToken ct = default)
    {
        var query = db.PriceListEntries.AsNoTracking();
        List<PriceListEntry> entries;
        if (!string.IsNullOrWhiteSpace(search))
        {
            entries = await query.WhereAnyContains(db, search, e => e.SkuTitle, e => e.ProductTitle)
                .OrderBy(e => e.SkuTitle).Take(300).ToListAsync(ct);
        }
        else
        {
            // Titles are matched in memory after a coarse SQL filter on the families the recommended list covers.
            entries = (await query.Where(e => e.Segment == null || e.Segment == "Commercial").ToListAsync(ct))
                .Where(e => RecommendedByTitle.ContainsKey(Normalize(e.SkuTitle))).ToList();
        }

        var items = await db.CatalogItems.AsNoTracking()
            .Where(i => i.PartnerCenterProductId != null)
            .Select(i => new { i.Id, i.PartnerCenterProductId, i.PartnerCenterSkuId, i.TermDuration, i.BillingCycle })
            .ToListAsync(ct);
        var existing = items.ToDictionary(i => (i.PartnerCenterProductId!, i.PartnerCenterSkuId ?? "", i.TermDuration ?? "", i.BillingCycle ?? ""), i => i.Id);

        var result = entries
            .Select(e =>
            {
                var rec = RecommendedByTitle.GetValueOrDefault(Normalize(e.SkuTitle));
                return new PriceListOfferDto(e.ProductId, e.SkuId, e.ProductTitle, e.SkuTitle, e.TermDuration, e.BillingCycle, e.Segment,
                    e.UnitPrice, e.ErpPrice, rec.Category, rec.AddOn, rec.Category is not null,
                    existing.TryGetValue((e.ProductId, e.SkuId, e.TermDuration ?? "", e.BillingCycle ?? ""), out var id) ? id : null);
            })
            .DistinctBy(o => (o.ProductId, o.SkuId, o.TermDuration, o.BillingCycle, o.Segment))
            .OrderBy(o => o.SkuTitle).ThenBy(o => o.TermDuration).ThenBy(o => o.BillingCycle)
            .ToList();
        return Results.Ok(result);
    }

    /// <summary>Sets every mapped catalog item's cost to the current price-list unit price.</summary>
    private static async Task<IResult> ApplyCostsAsync(AppDbContext db, CancellationToken ct)
    {
        var prices = (await db.PriceListEntries.AsNoTracking().Where(e => e.Segment == null || e.Segment == "Commercial").ToListAsync(ct))
            .GroupBy(e => (e.ProductId, e.SkuId, e.TermDuration ?? "", e.BillingCycle ?? ""))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.EffectiveStartDate).First().UnitPrice);
        if (prices.Count == 0)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Upload a price list first.");
        }

        int updated = 0, unchanged = 0, missing = 0;
        foreach (var item in await db.CatalogItems.Where(i => i.PartnerCenterProductId != null).ToListAsync(ct))
        {
            if (!prices.TryGetValue((item.PartnerCenterProductId!, item.PartnerCenterSkuId ?? "", item.TermDuration ?? "", item.BillingCycle ?? ""), out var cost))
            {
                missing++;
            }
            else if (item.CostUsd == cost)
            {
                unchanged++;
            }
            else
            {
                item.CostUsd = cost;
                updated++;
            }
        }
        await db.SaveChangesAsync(ct);

        // New costs can leave fixed prices underwater: report how many so the partner reviews them.
        var items = await db.CatalogItems.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var belowCost = items.Values.Count(i => Pricing.UnitPriceUsd(i, null) < i.CostUsd)
            + (await db.CustomerPrices.AsNoTracking().ToListAsync(ct))
                .Count(p => items.TryGetValue(p.CatalogItemId, out var i) && Pricing.UnitPriceUsd(i, p) < i.CostUsd);
        return Results.Ok(new ApplyCostsResultDto(updated, unchanged, missing, belowCost));
    }

    public static string? BillingCycleFrom(string? billingPlan) => billingPlan?.Trim().ToLowerInvariant() switch
    {
        "monthly" => "monthly",
        "annual" => "annual",
        "triennial" => "triennial",
        "onetime" or "one time" or "none" => "none",
        null or "" => null,
        var other => other,
    };

    /// <summary>
    /// Parses the price list, keeping current, base-tier rows with a known term. Accepts the CSV or a zip that
    /// contains it. Throws <see cref="FormatException"/> when the expected columns are missing.
    /// </summary>
    public static async Task<List<PriceListEntry>> ParseAsync(Stream input, DateTimeOffset now, CancellationToken ct)
    {
        await using var buffered = new MemoryStream();
        await input.CopyToAsync(buffered, ct);
        buffered.Position = 0;
        ZipArchive? zip = null;
        Stream csv = buffered;
        if (buffered.Length > 4 && buffered.GetBuffer() is [(byte)'P', (byte)'K', ..])
        {
            zip = new ZipArchive(buffered, ZipArchiveMode.Read, leaveOpen: true);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                ?? throw new FormatException("The zip file does not contain a .csv price list.");
            if (entry.Length > MaxUncompressedBytes)
            {
                throw new FormatException("The price list inside the zip is too large.");
            }
            csv = new LimitedStream(entry.Open(), MaxUncompressedBytes);
        }

        using var zipScope = zip;
        using var reader = new StreamReader(csv, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var header = ReadRecord(reader) ?? throw new FormatException("The file is empty.");
        var col = header.Select((h, i) => (h.Trim(), i)).GroupBy(x => x.Item1, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().i, StringComparer.OrdinalIgnoreCase);
        string[] required = ["ProductTitle", "ProductId", "SkuId", "SkuTitle", "TermDuration", "BillingPlan", "Market", "Currency", "UnitPrice"];
        if (required.FirstOrDefault(r => !col.ContainsKey(r)) is { } missingColumn)
        {
            throw new FormatException($"Column '{missingColumn}' not found. Download the license-based (NCE) price list from Partner Center.");
        }

        string? Get(string[] r, string name) => col.TryGetValue(name, out var i) && i < r.Length && r[i].Length > 0 ? r[i].Trim() : null;
        var result = new List<PriceListEntry>();
        var rows = 0;
        while (ReadRecord(reader) is { } r)
        {
            if (++rows > MaxRows)
            {
                throw new FormatException($"The file has more than {MaxRows:N0} rows.");
            }
            if (rows % 10_000 == 0)
            {
                ct.ThrowIfCancellationRequested();
            }
            var term = Get(r, "TermDuration");
            if (term is not ("P1M" or "P1Y" or "P3Y"))
            {
                continue;
            }
            // Tiered prices repeat the SKU; the base tier (min empty, 0 or 1) is the per-license cost.
            if (Get(r, "PricingTierRangeMin") is { } tier && decimal.TryParse(tier, CultureInfo.InvariantCulture, out var min) && min > 1)
            {
                continue;
            }
            var start = ParseDate(Get(r, "EffectiveStartDate"));
            var end = ParseDate(Get(r, "EffectiveEndDate"));
            if ((start is { } s && s > now) || (end is { } e && e <= now))
            {
                continue;
            }
            if (!decimal.TryParse(Get(r, "UnitPrice"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price) ||
                Get(r, "ProductId") is not { } productId || Get(r, "SkuId") is not { } skuId)
            {
                continue;
            }
            result.Add(new PriceListEntry
            {
                Market = (Get(r, "Market") ?? "").ToUpperInvariant(),
                Currency = (Get(r, "Currency") ?? "").ToUpperInvariant(),
                ProductId = productId,
                SkuId = skuId,
                ProductTitle = Truncate(Get(r, "ProductTitle") ?? productId, 300),
                SkuTitle = Truncate(Get(r, "SkuTitle") ?? skuId, 300),
                TermDuration = term,
                BillingCycle = BillingCycleFrom(Get(r, "BillingPlan")),
                Segment = Get(r, "Segment"),
                UnitPrice = price,
                ErpPrice = decimal.TryParse(Get(r, "ERP Price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var erp) ? erp : null,
                EffectiveStartDate = start,
                EffectiveEndDate = end,
            });
        }
        return result;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private static DateTimeOffset? ParseDate(string? value) =>
        value is not null && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    /// <summary>Reads one RFC 4180 record (quoted fields may contain commas, quotes and newlines); null at end of file.</summary>
    private static string[]? ReadRecord(TextReader reader)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var any = false;
        int c;
        while ((c = reader.Read()) != -1)
        {
            any = true;
            if (field.Length > MaxFieldChars)
            {
                throw new FormatException("A field in the file is too long.");
            }
            var ch = (char)c;
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (reader.Peek() == '"')
                    {
                        field.Append('"');
                        reader.Read();
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                fields.Add(field.ToString());
                field.Clear();
                if (fields.Count > MaxFields)
                {
                    throw new FormatException("A row has too many columns.");
                }
            }
            else if (ch == '\n')
            {
                break;
            }
            else if (ch != '\r')
            {
                field.Append(ch);
            }
        }
        if (!any)
        {
            return null;
        }
        fields.Add(field.ToString());
        return fields.Count == 1 && fields[0].Length == 0 ? [] : fields.ToArray();
    }

    /// <summary>Read-only stream that fails once more than <c>limit</c> bytes were read (zip-bomb guard).</summary>
    private sealed class LimitedStream(Stream inner, long limit) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            _read += n;
            return _read > limit ? throw new FormatException("The price list is too large once uncompressed.") : n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
