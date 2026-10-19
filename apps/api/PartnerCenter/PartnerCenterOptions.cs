using System.ComponentModel.DataAnnotations;

namespace CspCommerce.Api.PartnerCenter;

public sealed class PartnerCenterOptions
{
    public const string Section = "PartnerCenter";
    public const string Scope = "https://api.partnercenter.microsoft.com/.default";

    /// <summary>Off by default: sync endpoints return 503 until an approved app registration is configured.</summary>
    public bool Enabled { get; set; }

    [Required, Url]
    public string BaseUrl { get; set; } = "https://api.partnercenter.microsoft.com/v1/";

    /// <summary>Partner's Entra tenant ID that owns the Partner Center app registration.</summary>
    public string? TenantId { get; set; }

    public string? ClientId { get; set; }

    /// <summary>
    /// Only for local development, supplied from Key Vault or user secrets. When empty, DefaultAzureCredential
    /// is used (managed identity / workload identity federation in Azure).
    /// </summary>
    public string? ClientSecret { get; set; }

    [Range(1, 500)]
    public int CustomerPageSize { get; set; } = 100;

    [Range(0, 10)]
    public int MaxRetries { get; set; } = 5;

    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(100);

    /// <summary>Country assigned to organizations created by customer sync (the customer list does not include it).</summary>
    [Required, RegularExpression("^[A-Za-z]{2}$")]
    public string DefaultCountryCode { get; set; } = "CO";

    /// <summary>Catalog views to sync, e.g. OnlineServices (includes NCE) and MicrosoftAzure.</summary>
    public string[] CatalogTargetViews { get; set; } = ["OnlineServices", "MicrosoftAzure"];

    public string[] CatalogCountries { get; set; } = ["CO"];
}
