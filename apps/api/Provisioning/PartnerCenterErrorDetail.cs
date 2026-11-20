using System.Text.Json;
using CspCommerce.Api.PartnerCenter;

namespace CspCommerce.Api.Provisioning;

/// <summary>
/// PROV-AVAIL-01: stable reasons of a failed provisioning operation (<c>failureCode</c>). The portal shows its own message
/// for each one in Spanish or English (messages <c>provisioning.failure.*</c>); the operation's <c>error</c> keeps the
/// technical text.
/// </summary>
public static class ProvisioningFailureCodes
{
    /// <summary>Partner Center offers no purchasable availability for the item's term and billing cycle: no cart was created.</summary>
    public const string AvailabilityNotFound = "availability-not-found";

    /// <summary>The live availability lookup failed: nothing was created; retrying later is safe.</summary>
    public const string AvailabilityLookupFailed = "availability-lookup-failed";

    /// <summary>Partner Center answered 400019 again after the availability was refreshed once (no third attempt).</summary>
    public const string AvailabilityRetired = "availability-retired";

    /// <summary>Partner Center rejected the cart or its checkout for another reason (see the detail).</summary>
    public const string PartnerCenterRejected = "partner-center-rejected";
}

/// <summary>One line error of a cart (<c>lineItems[].error</c>).</summary>
public sealed record CartLineErrorDto(int? LineItemId, string? CatalogItemId, string? ErrorCode, string? ErrorDescription);

/// <summary>
/// PROV-AVAIL-01: what Partner Center answered when it rejected an operation. Stored as JSON on the operation and returned
/// as is by the API. Contains Partner Center codes, descriptions, catalog IDs and the request ID only; never a token.
/// </summary>
public sealed record PartnerCenterErrorDetail(
    int? HttpStatus, string? Code, string? Description, string? RequestId, IReadOnlyList<CartLineErrorDto> LineErrors)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static PartnerCenterErrorDetail From(PartnerCenterException ex, PcCart? cart) =>
        new(ex.StatusCode, ex.ErrorCode?.ToString(System.Globalization.CultureInfo.InvariantCulture), Clip(ex.Description), ex.RequestId, Lines(cart));

    public static PartnerCenterErrorDetail From(CheckoutResult result, PcCart? cart) =>
        new(null, result.ErrorCode, Clip(result.ErrorDescription ?? result.Error), null, Lines(cart));

    public static IReadOnlyList<CartLineErrorDto> Lines(PcCart? cart) =>
        CatalogAvailability.LineErrors(cart)
            .Take(10)
            .Select(l => new CartLineErrorDto(l.Id, l.CatalogItemId, l.Error!.ErrorCode, Clip(l.Error.ErrorDescription)))
            .ToList();

    /// <summary>A one-line summary for the operation's error text and the log.</summary>
    public string Summary()
    {
        var head = $"Partner Center{(HttpStatus is { } s ? $" HTTP {s}" : "")}{(Code is { } c ? $" code {c}" : "")}" +
                   $"{(string.IsNullOrWhiteSpace(Description) ? "" : $": {Description}")}{(string.IsNullOrEmpty(RequestId) ? "" : $" (request {RequestId})")}";
        return LineErrors.Count == 0
            ? head
            : head + ". Cart line errors: " + string.Join("; ", LineErrors.Select(l =>
                $"line {l.LineItemId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"} {l.ErrorCode}: {l.ErrorDescription}"));
    }

    public string ToJson()
    {
        var json = JsonSerializer.Serialize(this, Json);
        // The column is bounded: drop line errors before cutting the JSON (which would make it unreadable).
        return json.Length <= Domain.ProvisioningOperation.PartnerCenterErrorMaxLength
            ? json
            : JsonSerializer.Serialize(this with { LineErrors = LineErrors.Take(1).ToList() }, Json);
    }

    public static PartnerCenterErrorDetail? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<PartnerCenterErrorDetail>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Clip(string? value) => value is { Length: > 500 } ? value[..500] : value;
}
