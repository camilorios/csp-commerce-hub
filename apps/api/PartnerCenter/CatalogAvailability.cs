using CspCommerce.Api.Domain;

namespace CspCommerce.Api.PartnerCenter;

/// <summary>What a live availability lookup found for a catalog item (PROV-AVAIL-01).</summary>
public enum AvailabilityLookupOutcome
{
    /// <summary>The stored availability is still the one Partner Center offers for the item's term and billing cycle.</summary>
    Current,

    /// <summary>Partner Center offers another availability for the item's term and billing cycle (the stored one was retired).</summary>
    Changed,

    /// <summary>No purchasable availability matches the item's term and billing cycle.</summary>
    NoMatch,

    /// <summary>The lookup itself failed (HTTP, network, unreadable answer); nothing can be decided.</summary>
    LookupFailed,
}

/// <param name="Availability">The availability to buy (Current or Changed); null otherwise.</param>
/// <param name="Detail">For a failed lookup, a short technical reason (status, code, request ID); never a secret.</param>
public sealed record AvailabilityLookup(AvailabilityLookupOutcome Outcome, PcAvailability? Availability, string? Detail = null);

/// <summary>
/// PROV-AVAIL-01: Partner Center retires availabilities (the third part of a new-commerce catalogItemId) and publishes new
/// ones for the same product, SKU, term and billing cycle. A stored availability ID goes stale, and a cart that references it
/// fails with error 400019 ("Availability … was not found"). These helpers read the current one, read-only, through
/// <c>GET /v1/products/{productId}/skus/{skuId}/availabilities?country=…</c>, and choose the one whose
/// <c>terms[].duration</c> and <c>terms[].billingCycle</c> match the catalog item.
/// </summary>
public static class CatalogAvailability
{
    /// <summary>Partner Center's error code for a cart line that references an availability that does not exist (any more).</summary>
    public const int RetiredAvailabilityErrorCode = 400019;

    /// <summary>
    /// The market used to read availabilities for a customer: its own country when it is a valid ISO code, otherwise the
    /// country the catalog is mapped in (the first catalog country, as the offer picker uses).
    /// </summary>
    public static string CountryFor(string? customerCountry, PartnerCenterOptions options) =>
        customerCountry is { Length: 2 } c && c.All(char.IsAsciiLetter)
            ? c.ToUpperInvariant()
            : CatalogCountry(options);

    /// <summary>The market the catalog is mapped in.</summary>
    public static string CatalogCountry(PartnerCenterOptions options) =>
        (options.CatalogCountries.FirstOrDefault() ?? options.DefaultCountryCode).ToUpperInvariant();

    /// <summary>Whether the item can be looked up: a Microsoft item with product, SKU, term and billing cycle.</summary>
    public static bool CanResolve(CatalogItem item) =>
        !item.IsPartnerService &&
        !string.IsNullOrWhiteSpace(item.PartnerCenterProductId) && !string.IsNullOrWhiteSpace(item.PartnerCenterSkuId) &&
        !string.IsNullOrWhiteSpace(item.TermDuration) && !string.IsNullOrWhiteSpace(item.BillingCycle);

    /// <summary>
    /// The purchasable availability whose terms match the item's term and billing cycle. When several match, the stored one
    /// wins (nothing changes), then a commercial (or unsegmented) one, then the lowest ID, so the choice is stable.
    /// <paramref name="exclude"/> drops an ID Partner Center just rejected.
    /// </summary>
    public static PcAvailability? Pick(IEnumerable<PcAvailability> availabilities, CatalogItem item, string? exclude = null)
    {
        var matches = availabilities
            .Where(a => a.IsPurchasable && !string.IsNullOrWhiteSpace(a.Id) &&
                        !string.Equals(a.Id, exclude, StringComparison.OrdinalIgnoreCase) &&
                        (a.Terms ?? []).Any(t =>
                            string.Equals(t.Duration, item.TermDuration, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(t.BillingCycle, item.BillingCycle, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        return matches.FirstOrDefault(a => string.Equals(a.Id, item.PartnerCenterAvailabilityId, StringComparison.OrdinalIgnoreCase))
            ?? matches
                .OrderBy(a => a.Segment is null || string.Equals(a.Segment, "commercial", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(a => a.Id, StringComparer.Ordinal)
                .FirstOrDefault();
    }

    /// <summary>Reads the item's availabilities (read-only) and decides which one to buy. Never throws for a Partner Center or network error.</summary>
    public static async Task<AvailabilityLookup> LookupAsync(
        IPartnerCenterClient client, CatalogItem item, string country, string correlationId, CancellationToken ct, string? exclude = null)
    {
        var list = new List<PcAvailability>();
        try
        {
            await foreach (var availability in client.GetAvailabilitiesAsync(item.PartnerCenterProductId!, item.PartnerCenterSkuId!, country, correlationId, ct))
            {
                list.Add(availability);
            }
        }
        catch (PartnerCenterException ex)
        {
            return new AvailabilityLookup(AvailabilityLookupOutcome.LookupFailed, null,
                $"HTTP {ex.StatusCode}{(ex.ErrorCode is { } c ? $" code {c}" : "")}{(string.IsNullOrWhiteSpace(ex.Description) ? "" : $": {ex.Description}")} (request {ex.RequestId})");
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new AvailabilityLookup(AvailabilityLookupOutcome.LookupFailed, null, ex.GetType().Name);
        }
        var picked = Pick(list, item, exclude);
        if (picked is null)
        {
            return new AvailabilityLookup(AvailabilityLookupOutcome.NoMatch, null);
        }
        return new AvailabilityLookup(
            string.Equals(picked.Id, item.PartnerCenterAvailabilityId, StringComparison.OrdinalIgnoreCase)
                ? AvailabilityLookupOutcome.Current : AvailabilityLookupOutcome.Changed,
            picked);
    }

    /// <summary>Whether Partner Center rejected the cart because an availability does not exist (error 400019, on the call or on a line).</summary>
    public static bool IsRetired(int? errorCode, IEnumerable<PcCartLineItem>? lines, string? orderErrorCode = null) =>
        errorCode == RetiredAvailabilityErrorCode ||
        orderErrorCode == RetiredAvailabilityErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
        (lines ?? []).Any(l => l.Error?.ErrorCode == RetiredAvailabilityErrorCode.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The cart lines that carry an error.</summary>
    public static IReadOnlyList<PcCartLineItem> LineErrors(PcCart? cart) =>
        cart?.LineItems?.Where(l => l.Error is not null).ToList() ?? [];
}
