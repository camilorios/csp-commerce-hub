namespace CspCommerce.Api.Domain;

/// <summary>
/// A business scenario ("gestión de dispositivos") translated into the Microsoft licenses that cover it, by company
/// size (Diagnóstico 4.4). Managed by the partner in the console; the portal shows it in /portal/solutions.
/// </summary>
public class UseCase : Entity
{
    public const int SlugMaxLength = 64;

    /// <summary>Stable URL key (/portal/solutions/{slug}).</summary>
    public required string Slug { get; set; }
    public required string Title { get; set; }
    public required string Summary { get; set; }
    public List<string> Outcomes { get; set; } = [];

    /// <summary>The professional service offered with it (quote request).</summary>
    public required string Service { get; set; }
    public int SortOrder { get; set; }
    public bool IsPublished { get; set; } = true;
    public List<UseCaseTier> Tiers { get; set; } = [];
}

/// <summary>Licenses recommended for a range of users (e.g. Business plans up to 300 users).</summary>
public class UseCaseTier : Entity
{
    public Guid UseCaseId { get; set; }
    public int MinUsers { get; set; } = 1;
    public int? MaxUsers { get; set; }
    public required string Label { get; set; }
    public int SortOrder { get; set; }
    public List<UseCaseItem> Items { get; set; } = [];
}

public enum UseCaseItemRole
{
    /// <summary>Alternatives for the base license (the customer picks one).</summary>
    Base,

    /// <summary>Added on top of the base license.</summary>
    AddOn,
}

/// <summary>
/// One recommended license. Matched to the catalog by identity, never by name: a catalog item (<see cref="CatalogItemId"/>)
/// and/or a Partner Center product and SKU, which also matches every term and billing variant of that SKU.
/// <see cref="LicenseName"/> is only the label shown to the customer.
/// </summary>
public class UseCaseItem : Entity
{
    public Guid TierId { get; set; }
    public UseCaseItemRole Role { get; set; }
    public required string LicenseName { get; set; }
    public required string Why { get; set; }
    public Guid? CatalogItemId { get; set; }
    public string? PartnerCenterProductId { get; set; }
    public string? PartnerCenterSkuId { get; set; }
    public int SortOrder { get; set; }

    public bool IsLinked => CatalogItemId is not null || (PartnerCenterProductId is not null && PartnerCenterSkuId is not null);
}
