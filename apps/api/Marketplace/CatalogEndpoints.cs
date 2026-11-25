using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

public sealed record CategoryDto(Guid Id, string Name, string Slug, int SortOrder, CategoryGroup Group);
public sealed record CreateCategoryRequest(string? Name, string? Slug, int SortOrder, CategoryGroup? Group = null);

/// <summary>Customer-facing view: price only, no cost, margin or Partner Center identifiers.</summary>
public sealed record CatalogItemDto(
    Guid Id, string Sku, string Name, string? Description, Guid CategoryId, CatalogItemKind Kind, string? TermDuration,
    string? BillingCycle, int MinQuantity, int MaxQuantity, PriceQuote? Price, string? Badge, string? BestFor,
    IReadOnlyList<string> Highlights, bool IsFeatured, bool IsQuoteOnly, string ProductKey,
    CatalogPricingModel PricingModel = CatalogPricingModel.PerUnit, ManagedServiceLine? ServiceLine = null, decimal? PercentOfStatement = null,
    ManagedServiceLine? PercentBase = null);

/// <summary>Partner staff view, including cost, margin, publication state and Partner Center mapping.</summary>
public sealed record CatalogItemAdminDto(
    Guid Id, string Sku, string Name, string? Description, Guid CategoryId, CatalogItemKind Kind, string? TermDuration,
    string? BillingCycle, int MinQuantity, int MaxQuantity, decimal CostUsd, decimal DefaultMarginPercent, bool IsPublished,
    string? PartnerCenterProductId, string? PartnerCenterSkuId, string? PartnerCenterAvailabilityId, Guid ConcurrencyStamp,
    PriceQuote ListPrice, decimal? FixedListPriceUsd, bool PublishToAllCustomers, IReadOnlyList<AudienceMemberDto> Audience,
    string? Badge, string? BestFor, IReadOnlyList<string> Highlights, bool IsFeatured, bool IsQuoteOnly,
    CatalogPricingModel PricingModel = CatalogPricingModel.PerUnit, ManagedServiceLine? ServiceLine = null, decimal? PercentOfStatement = null,
    ManagedServiceLine? PercentBase = null,
    // CATALOG-SYNC-01: the SKU's name in Partner Center and, when Partner Center no longer offers it, since when and why.
    string? MicrosoftName = null, DateTimeOffset? UnavailableSince = null, string? UnavailableReason = null);

/// <summary>CATALOG-SYNC-01: the catalog sync as the catalog screen shows it: schedule, latest run and items no longer offered.</summary>
public sealed record CatalogSyncStatusDto(
    bool Enabled, int IntervalMinutes, DateTimeOffset? NextRunAt, PartnerCenter.SyncRunDto? LastRun, int UnavailableItems, int DraftItems,
    // CATALOG-SYNC-02: the term/billing-cycle combinations new drafts are limited to (TERM/cycle, e.g. "P1Y/monthly").
    IReadOnlyList<string>? AllowedDraftTermCycles = null);

public sealed record UpsertCatalogItemRequest(
    string? Sku, string? Name, string? Description, Guid CategoryId, CatalogItemKind Kind, string? TermDuration, string? BillingCycle,
    decimal CostUsd, decimal DefaultMarginPercent, int MinQuantity, int MaxQuantity, bool IsPublished,
    string? PartnerCenterProductId, string? PartnerCenterSkuId, string? PartnerCenterAvailabilityId, Guid? ConcurrencyStamp,
    decimal? FixedListPriceUsd = null, bool? PublishToAllCustomers = null, string? Badge = null, string? BestFor = null,
    IReadOnlyList<string>? Highlights = null, bool IsFeatured = false, IReadOnlyList<Guid>? AudienceOrganizationIds = null,
    bool IsQuoteOnly = false, bool AllowBelowCost = false, string? Justification = null,
    CatalogPricingModel PricingModel = CatalogPricingModel.PerUnit, ManagedServiceLine? ServiceLine = null, decimal? PercentOfStatement = null,
    ManagedServiceLine? PercentBase = null);

public sealed record AudienceMemberDto(Guid OrganizationId, string Name);

/// <summary>A customer-specific price override, for the catalog editor.</summary>
public sealed record CustomerPriceDto(Guid OrganizationId, string OrganizationName, decimal? MarginPercent, decimal? FixedUnitPriceUsd, PriceQuote Price);

public sealed record SetCustomerPriceRequest(decimal? MarginPercent, decimal? FixedUnitPriceUsd, bool AllowBelowCost = false, string? Justification = null);

/// <summary>A list or customer price that no longer covers the partner's cost (e.g. after a price-list update).</summary>
public sealed record BelowCostPriceDto(Guid CatalogItemId, string ItemName, decimal CostUsd, decimal PriceUsd, Guid? OrganizationId,
    string? OrganizationName, string? Justification);

public sealed record ExchangeRateDto(string FromCurrency, string ToCurrency, decimal Rate, DateOnly EffectiveDate, string Source);
public sealed record CreateExchangeRateRequest(decimal Rate, DateOnly EffectiveDate, string? Source);

public static class CatalogEndpoints
{
    public const decimal MaxMarginPercent = 300m;
    public const int MaxHighlights = 10;

    /// <summary>MANAGED-01: highest percentage of the statement a managed-services plan may charge.</summary>
    public const decimal MaxStatementPercent = 100m;

    public static IServiceCollection AddMarketplace(this IServiceCollection services)
    {
        services.AddOptions<MarketplaceOptions>().BindConfiguration(MarketplaceOptions.Section)
            .Validate(o => Pricing.NormalizeCurrency(o.LocalCurrency) is null or { Length: 3 }, "Marketplace:LocalCurrency must be an ISO 4217 code or empty.")
            .ValidateOnStart();
        // MANAGED-02: decisions D1-D3 about ending and changing managed-services plans (docs/MARKETPLACE.md).
        services.AddOptions<ManagedServicesOptions>().BindConfiguration(ManagedServicesOptions.Section).ValidateOnStart();
        // PLAN-TAGS-01: plan = Hub + customer tags in Partner Center. No documented API writes tags: the default writer sends nothing.
        services.AddSingleton<ICustomerTagWriter, UndocumentedCustomerTagWriter>();
        services.AddScoped<PlanTagService>();
        services.AddScoped<PricingService>();
        // Order use cases (Diagnóstico BE-08).
        services.AddScoped<AddOrderLineHandler>();
        services.AddScoped<SubscriptionQuantityChangeHandler>();
        services.AddScoped<RemoveOrderLineHandler>();
        services.AddScoped<UpdateOrderLineHandler>();
        return services;
    }

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var mkt = app.MapGroup("/api/v1/marketplace").WithTags("Marketplace");
        mkt.MapGet("/categories", ListCategoriesAsync).Produces<List<CategoryDto>>();
        mkt.MapPost("/categories", CreateCategoryAsync).Produces<CategoryDto>().RequireAuthorization(Policies.ManageCatalog);
        mkt.MapGet("/items", ListItemsAsync).Produces<PagedResult<CatalogItemDto>>();
        mkt.MapGet("/admin/items", ListAdminItemsAsync).Produces<List<CatalogItemAdminDto>>().RequireAuthorization(Policies.PartnerStaff);
        mkt.MapPost("/admin/items", CreateItemAsync).Produces<CatalogItemAdminDto>().RequireAuthorization(Policies.ManageCatalog);
        mkt.MapPut("/admin/items/{id:guid}", UpdateItemAsync).Produces<CatalogItemAdminDto>().RequireAuthorization(Policies.ManageCatalog);
        mkt.MapGet("/admin/items/{id:guid}/prices", ListCustomerPricesAsync).Produces<List<CustomerPriceDto>>().RequireAuthorization(Policies.PartnerStaff);
        mkt.MapGet("/admin/catalog-sync", CatalogSyncStatusAsync).Produces<CatalogSyncStatusDto>().RequireAuthorization(Policies.PartnerStaff);
        mkt.MapGet("/admin/below-cost", ListBelowCostAsync).Produces<List<BelowCostPriceDto>>().RequireAuthorization(Policies.PartnerStaff);

        app.MapPut("/api/v1/organizations/{organizationId:guid}/prices/{itemId:guid}", SetCustomerPriceAsync).Produces<PriceQuote>()
            .WithTags("Marketplace").RequireAuthorization(Policies.ManageCatalog);
        app.MapDelete("/api/v1/organizations/{organizationId:guid}/prices/{itemId:guid}", DeleteCustomerPriceAsync)
            .WithTags("Marketplace").RequireAuthorization(Policies.ManageCatalog);

        var fx = app.MapGroup("/api/v1/finance/exchange-rates").WithTags("Finance");
        fx.MapGet("/current", CurrentRateAsync).Produces<ExchangeRateDto>();
        fx.MapPost("/", CreateRateAsync).Produces<ExchangeRateDto>().RequireAuthorization(Policies.ManageFinance);
        return app;
    }

    private static async Task<IResult> ListCategoriesAsync(AppDbContext db, CancellationToken ct) =>
        Results.Ok(await db.ProductCategories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Slug, c.SortOrder, c.Group)).ToListAsync(ct));

    private static async Task<IResult> CreateCategoryAsync(CreateCategoryRequest request, AppDbContext db, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        var slug = request.Slug?.Trim().ToLowerInvariant() ?? "";
        if (name.Length is < 2 or > 100 || !System.Text.RegularExpressions.Regex.IsMatch(slug, "^[a-z0-9]+(-[a-z0-9]+)*$"))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["category"] = ["Name 2-100 chars and a lowercase kebab-case slug are required."] });
        }
        if (await db.ProductCategories.AnyAsync(c => c.Slug == slug, ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Category slug already exists.");
        }
        var category = new ProductCategory { Name = name, Slug = slug, SortOrder = request.SortOrder, Group = request.Group ?? CategoryGroup.Plan };
        db.ProductCategories.Add(category);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/marketplace/categories/{category.Id}", new CategoryDto(category.Id, name, slug, category.SortOrder, category.Group));
    }

    /// <summary>
    /// Published items with prices for one organization. Customers must name an organization they belong to;
    /// the tenant filter on organizations turns any other ID into 404.
    /// </summary>
    private static async Task<IResult> ListItemsAsync(
        AppDbContext db, PricingService pricing, Guid organizationId, Guid? categoryId = null, string? search = null,
        CatalogItemKind? kind = null, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, OrganizationEndpoints.MaxPageSize);

        var query = pricing.VisibleItems(organizationId).AsNoTracking();
        if (categoryId is { } cat)
        {
            query = query.Where(i => i.CategoryId == cat);
        }
        if (kind is { } k)
        {
            query = query.Where(i => i.Kind == k);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.WhereAnyContains(db, search, i => i.Name, i => i.Sku);
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(i => i.Name).ThenBy(i => i.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var prices = await pricing.CustomerPricesAsync(organizationId, ct);
        var rate = await pricing.CurrentLocalRateAsync(ct);

        // MANAGED-01: a percentage plan has no fixed price (null); the portal shows its percentage of the statement instead.
        var dtos = items.Select(i => new CatalogItemDto(i.Id, i.Sku, i.Name, i.Description, i.CategoryId, i.Kind, i.TermDuration,
            i.BillingCycle, i.MinQuantity, i.MaxQuantity, i.IsPercentPriced ? null : Pricing.Quote(i, prices.GetValueOrDefault(i.Id), rate),
            i.Badge, i.BestFor, i.Highlights, i.IsFeatured, i.IsQuoteOnly, ProductKey(i), i.PricingModel, i.ServiceLine,
            i.IsPercentPriced ? i.PercentOfStatement : null, i.IsPercentPriced ? i.EffectivePercentBase : null)).ToList();
        return Results.Ok(new PagedResult<CatalogItemDto>(dtos, page, pageSize, total));
    }

    /// <summary>
    /// Opaque key shared by the variants (term, billing cycle) of one product, so the marketplace can group them into a
    /// single card (Diagnóstico UX-02) without revealing Partner Center identifiers to customers.
    /// </summary>
    public static string ProductKey(CatalogItem i)
    {
        var source = i.PartnerCenterProductId is { } product ? $"{product}:{i.PartnerCenterSkuId}" : $"item:{i.Id}";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source)))[..16].ToLowerInvariant();
    }

    private static CatalogItemAdminDto ToAdminDto(CatalogItem i, IReadOnlyList<AudienceMemberDto> audience, ExchangeRate? rate) =>
        new(i.Id, i.Sku, i.Name, i.Description, i.CategoryId, i.Kind, i.TermDuration, i.BillingCycle, i.MinQuantity, i.MaxQuantity,
            i.CostUsd, i.DefaultMarginPercent, i.IsPublished, i.PartnerCenterProductId, i.PartnerCenterSkuId,
            i.PartnerCenterAvailabilityId, i.ConcurrencyStamp, Pricing.Quote(i, null, rate), i.FixedListPriceUsd,
            i.PublishToAllCustomers, audience, i.Badge, i.BestFor, i.Highlights, i.IsFeatured, i.IsQuoteOnly, i.PricingModel, i.ServiceLine,
            i.PercentOfStatement, i.PercentBase, i.MicrosoftName, i.UnavailableSince, i.UnavailableReason);

    /// <summary>CATALOG-SYNC-01: when the catalog was last synced from Partner Center, with what result, and what it left to review.</summary>
    private static async Task<IResult> CatalogSyncStatusAsync(
        AppDbContext db, Microsoft.Extensions.Options.IOptions<PartnerCenter.PartnerCenterOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var o = options.Value;
        var interval = PartnerCenter.SyncSchedule.Interval(o.OnlineSync, SyncKind.Catalog);
        var enabled = o.Enabled && interval > TimeSpan.Zero;
        // Few catalog runs exist (one a day by default): sorted in memory, portable to SQLite.
        var runs = await db.SyncRuns.AsNoTracking().Where(r => r.Kind == SyncKind.Catalog).ToListAsync(ct);
        var last = runs.OrderByDescending(r => r.CreatedAt).FirstOrDefault();
        var unavailable = await db.CatalogItems.CountAsync(i => i.UnavailableSince != null, ct);
        var drafts = await db.CatalogItems.CountAsync(i => !i.IsPublished && i.MicrosoftName != null, ct);
        return Results.Ok(new CatalogSyncStatusDto(enabled, (int)interval.TotalMinutes,
            enabled ? await PartnerCenter.SyncSchedule.NextRunAsync(db, o.OnlineSync, SyncKind.Catalog, clock.GetUtcNow(), ct) : null,
            last is null ? null : PartnerCenter.PartnerCenterEndpoints.ToDto(last), unavailable, drafts,
            PartnerCenter.CatalogDraftTerms.Allowed(o)));
    }

    private static async Task<List<AudienceMemberDto>> AudienceAsync(AppDbContext db, Guid itemId, CancellationToken ct) =>
        (await db.CatalogItemAudiences.AsNoTracking().Where(a => a.CatalogItemId == itemId)
            .Join(db.Organizations.AsNoTracking(), a => a.OrganizationId, o => o.Id, (a, o) => new AudienceMemberDto(o.Id, o.Name))
            .ToListAsync(ct)).OrderBy(m => m.Name).ToList();

    private static async Task<IResult> ListAdminItemsAsync(AppDbContext db, PricingService pricing, CancellationToken ct)
    {
        var rate = await pricing.CurrentLocalRateAsync(ct);
        var items = await db.CatalogItems.AsNoTracking().OrderBy(i => i.Name).ToListAsync(ct);
        var audiences = (await db.CatalogItemAudiences.AsNoTracking()
                .Join(db.Organizations.AsNoTracking(), a => a.OrganizationId, o => o.Id, (a, o) => new { a.CatalogItemId, o.Id, o.Name })
                .ToListAsync(ct))
            .ToLookup(a => a.CatalogItemId, a => new AudienceMemberDto(a.Id, a.Name));
        return Results.Ok(items.Select(i => ToAdminDto(i, audiences[i.Id].OrderBy(m => m.Name).ToList(), rate)));
    }

    private static async Task<Dictionary<string, string[]>> ValidateAsync(UpsertCatalogItemRequest r, AppDbContext db, Guid? existingId, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var sku = r.Sku?.Trim() ?? "";
        if (sku.Length is < 2 or > 64)
        {
            errors["sku"] = ["SKU must be 2-64 characters."];
        }
        else if (await db.CatalogItems.AnyAsync(i => i.Sku == sku && i.Id != existingId, ct))
        {
            errors["sku"] = ["SKU already exists."];
        }
        if ((r.Name?.Trim().Length ?? 0) is < 2 or > 200)
        {
            errors["name"] = ["Name must be 2-200 characters."];
        }
        if (!await db.ProductCategories.AnyAsync(c => c.Id == r.CategoryId, ct))
        {
            errors["categoryId"] = ["Unknown category."];
        }
        if (r.CostUsd < 0)
        {
            errors["costUsd"] = ["Cost cannot be negative."];
        }
        if (r.DefaultMarginPercent is < 0 or > MaxMarginPercent)
        {
            errors["defaultMarginPercent"] = [$"Margin must be between 0 and {MaxMarginPercent}%."];
        }
        if (r.FixedListPriceUsd is <= 0)
        {
            errors["fixedListPriceUsd"] = ["Fixed list price must be positive."];
        }
        if (r.Badge?.Trim().Length > 30 || r.BestFor?.Trim().Length > 200)
        {
            errors["badge"] = ["Badge is at most 30 characters and best-for at most 200."];
        }
        if (r.Highlights is { } highlights &&
            (highlights.Count > MaxHighlights || highlights.Any(h => string.IsNullOrWhiteSpace(h) || h.Trim().Length > 100)))
        {
            errors["highlights"] = [$"Up to {MaxHighlights} highlights of 1-100 characters."];
        }
        if (r.AudienceOrganizationIds is { Count: > 0 } audience)
        {
            var ids = audience.Distinct().ToList();
            if (await db.Organizations.CountAsync(o => ids.Contains(o.Id), ct) != ids.Count)
            {
                errors["audienceOrganizationIds"] = ["Unknown organization in the audience."];
            }
        }
        if (r.IsPublished && r.PublishToAllCustomers == false && r.AudienceOrganizationIds is { Count: 0 })
        {
            errors["audienceOrganizationIds"] = ["Choose at least one customer or publish to all customers."];
        }
        if (r.MinQuantity < 1 || r.MaxQuantity < r.MinQuantity)
        {
            errors["quantity"] = ["MinQuantity must be >= 1 and <= MaxQuantity."];
        }
        // An internal item may reference a live Partner Center product only if it has been discovered by catalog sync.
        if (!string.IsNullOrWhiteSpace(r.PartnerCenterProductId) &&
            !await db.PartnerCenterProducts.AnyAsync(p => p.ProductId == r.PartnerCenterProductId, ct))
        {
            errors["partnerCenterProductId"] = ["Product not found in the synced Partner Center catalog."];
        }
        // Microsoft products must be provisionable; the partner's own services have no Partner Center mapping.
        if (r.Kind == CatalogItemKind.ManagedService)
        {
            if (!string.IsNullOrWhiteSpace(r.PartnerCenterProductId))
            {
                errors["partnerCenterProductId"] = ["Managed services are not Partner Center products."];
            }
        }
        else if (r.IsPublished && string.IsNullOrWhiteSpace(r.PartnerCenterProductId))
        {
            errors["isPublished"] = ["Only items mapped to a Partner Center product can be published."];
        }
        if (r.IsQuoteOnly && r.Kind != CatalogItemKind.ManagedService)
        {
            errors["isQuoteOnly"] = ["Only managed services can be priced on request."];
        }
        // MANAGED-01: managed-services plans belong to one service line; a percentage plan is priced on the monthly statement.
        if (r.ServiceLine is not null && r.Kind != CatalogItemKind.ManagedService)
        {
            errors["serviceLine"] = ["Only managed services have a service line."];
        }
        if (r.PricingModel == CatalogPricingModel.PercentOfStatement)
        {
            if (r.Kind != CatalogItemKind.ManagedService)
            {
                errors["pricingModel"] = ["Only managed services can be priced as a percentage of the statement."];
            }
            if (r.ServiceLine is null)
            {
                errors["serviceLine"] = ["Choose the service line (Microsoft365 or Azure) of a percentage plan."];
            }
            if (r.PercentOfStatement is not (> 0 and <= MaxStatementPercent))
            {
                errors["percentOfStatement"] = [$"The percentage must be greater than 0 and at most {MaxStatementPercent}."];
            }
            if (r.FixedListPriceUsd is not null || r.IsQuoteOnly)
            {
                errors["fixedListPriceUsd"] = ["A percentage plan has no fixed price and is not priced on request."];
            }
            if (r.MinQuantity != 1 || r.MaxQuantity != 1)
            {
                errors["quantity"] = ["A percentage plan is bought once: MinQuantity and MaxQuantity must be 1."];
            }
        }
        else if (r.PercentOfStatement is not null || r.PercentBase is not null)
        {
            errors["percentOfStatement"] = ["Only percentage plans have a percentage and a base."];
        }
        return errors;
    }

    private static void Apply(CatalogItem item, UpsertCatalogItemRequest r)
    {
        item.Sku = r.Sku!.Trim();
        item.Name = r.Name!.Trim();
        item.Description = r.Description?.Trim();
        item.CategoryId = r.CategoryId;
        item.Kind = r.Kind;
        item.TermDuration = r.TermDuration;
        item.BillingCycle = r.BillingCycle;
        item.CostUsd = r.CostUsd;
        item.DefaultMarginPercent = r.DefaultMarginPercent;
        item.MinQuantity = r.MinQuantity;
        item.MaxQuantity = r.MaxQuantity;
        item.IsPublished = r.IsPublished;
        item.PartnerCenterProductId = string.IsNullOrWhiteSpace(r.PartnerCenterProductId) ? null : r.PartnerCenterProductId.Trim();
        item.PartnerCenterSkuId = string.IsNullOrWhiteSpace(r.PartnerCenterSkuId) ? null : r.PartnerCenterSkuId.Trim();
        item.PartnerCenterAvailabilityId = string.IsNullOrWhiteSpace(r.PartnerCenterAvailabilityId) ? null : r.PartnerCenterAvailabilityId.Trim();
        item.FixedListPriceUsd = r.FixedListPriceUsd;
        item.PublishToAllCustomers = r.PublishToAllCustomers ?? true;
        item.Badge = string.IsNullOrWhiteSpace(r.Badge) ? null : r.Badge.Trim();
        item.BestFor = string.IsNullOrWhiteSpace(r.BestFor) ? null : r.BestFor.Trim();
        item.Highlights = r.Highlights?.Select(h => h.Trim()).ToList() ?? item.Highlights;
        item.IsFeatured = r.IsFeatured;
        item.IsQuoteOnly = r.IsQuoteOnly;
        item.PricingModel = r.PricingModel;
        item.ServiceLine = r.Kind == CatalogItemKind.ManagedService ? r.ServiceLine : null;
        item.PercentOfStatement = r.PricingModel == CatalogPricingModel.PercentOfStatement ? r.PercentOfStatement : null;
        item.PercentBase = r.PricingModel == CatalogPricingModel.PercentOfStatement ? r.PercentBase : null;
        item.BelowCostJustification = r.FixedListPriceUsd < r.CostUsd ? r.Justification?.Trim() : null;
    }

    /// <summary>Replaces the audience when the request names one; null keeps the current audience.</summary>
    private static async Task SyncAudienceAsync(AppDbContext db, CatalogItem item, IReadOnlyList<Guid>? requested, CancellationToken ct)
    {
        if (requested is null)
        {
            return;
        }
        var wanted = requested.ToHashSet();
        var current = await db.CatalogItemAudiences.Where(a => a.CatalogItemId == item.Id).ToListAsync(ct);
        db.CatalogItemAudiences.RemoveRange(current.Where(a => !wanted.Contains(a.OrganizationId)));
        foreach (var orgId in wanted.Except(current.Select(a => a.OrganizationId)))
        {
            db.CatalogItemAudiences.Add(new CatalogItemAudience { CatalogItemId = item.Id, OrganizationId = orgId });
        }
    }

    private static IResult? ItemBelowCostGuard(UpsertCatalogItemRequest r, HttpContext http) =>
        r.FixedListPriceUsd is { } fixedPrice ? BelowCostGuard(fixedPrice, r.CostUsd, r.AllowBelowCost, r.Justification, http) : null;

    private static async Task<IResult> CreateItemAsync(UpsertCatalogItemRequest request, AppDbContext db, PricingService pricing, HttpContext http, CancellationToken ct)
    {
        var errors = await ValidateAsync(request, db, null, ct);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        if (ItemBelowCostGuard(request, http) is { } refused)
        {
            return refused;
        }
        var item = new CatalogItem { Sku = "", Name = "" };
        Apply(item, request);
        db.CatalogItems.Add(item);
        await SyncAudienceAsync(db, item, request.AudienceOrganizationIds, ct);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/marketplace/admin/items/{item.Id}",
            ToAdminDto(item, await AudienceAsync(db, item.Id, ct), await pricing.CurrentLocalRateAsync(ct)));
    }

    private static async Task<IResult> UpdateItemAsync(Guid id, UpsertCatalogItemRequest request, AppDbContext db, PricingService pricing, HttpContext http, CancellationToken ct)
    {
        var item = await db.CatalogItems.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
        {
            return Results.NotFound();
        }
        var errors = await ValidateAsync(request, db, id, ct);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        if (ItemBelowCostGuard(request, http) is { } refused)
        {
            return refused;
        }
        if (request.ConcurrencyStamp is { } stamp)
        {
            db.Entry(item).Property(i => i.ConcurrencyStamp).OriginalValue = stamp;
        }
        Apply(item, request);
        await SyncAudienceAsync(db, item, request.AudienceOrganizationIds, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The item was modified by someone else.");
        }
        return Results.Ok(ToAdminDto(item, await AudienceAsync(db, item.Id, ct), await pricing.CurrentLocalRateAsync(ct)));
    }

    /// <summary>
    /// Selling below cost needs an explicit, audited decision (Diagnóstico P0-04): 422 unless the request allows it,
    /// the caller is PlatformAdmin and a justification is given. Returns null when the price may be saved.
    /// </summary>
    internal static IResult? BelowCostGuard(decimal priceUsd, decimal costUsd, bool allow, string? justification, HttpContext http)
    {
        if (priceUsd >= costUsd)
        {
            return null;
        }
        if (!allow)
        {
            return Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Price is below cost.",
                detail: $"The price {priceUsd:0.00} USD is below the partner cost {costUsd:0.00} USD.",
                extensions: new Dictionary<string, object?> { ["code"] = "below-cost", ["costUsd"] = costUsd, ["priceUsd"] = priceUsd });
        }
        if (!http.User.IsInRole(PartnerRoles.PlatformAdmin))
        {
            return Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only a PlatformAdmin can approve a price below cost.");
        }
        if ((justification?.Trim().Length ?? 0) < 10)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["justification"] = ["Explain why the price is below cost (at least 10 characters)."] });
        }
        return null;
    }

    private static async Task<IResult> ListBelowCostAsync(AppDbContext db, CancellationToken ct)
    {
        var items = await db.CatalogItems.AsNoTracking().ToDictionaryAsync(i => i.Id, ct);
        var result = items.Values
            .Where(i => !i.IsPercentPriced && Pricing.UnitPriceUsd(i, null) < i.CostUsd)
            .Select(i => new BelowCostPriceDto(i.Id, i.Name, i.CostUsd, Pricing.UnitPriceUsd(i, null), null, null, i.BelowCostJustification))
            .ToList();
        var customerPrices = await db.CustomerPrices.AsNoTracking()
            .Join(db.Organizations.AsNoTracking(), p => p.OrganizationId, o => o.Id, (p, o) => new { p, o.Name })
            .ToListAsync(ct);
        result.AddRange(customerPrices
            .Where(x => items.ContainsKey(x.p.CatalogItemId) && !items[x.p.CatalogItemId].IsPercentPriced && Pricing.UnitPriceUsd(items[x.p.CatalogItemId], x.p) < items[x.p.CatalogItemId].CostUsd)
            .Select(x =>
            {
                var item = items[x.p.CatalogItemId];
                return new BelowCostPriceDto(item.Id, item.Name, item.CostUsd, Pricing.UnitPriceUsd(item, x.p), x.p.OrganizationId, x.Name, x.p.BelowCostJustification);
            }));
        return Results.Ok(result.OrderBy(r => r.ItemName).ThenBy(r => r.OrganizationName));
    }

    private static async Task<IResult> SetCustomerPriceAsync(
        Guid organizationId, Guid itemId, SetCustomerPriceRequest request, AppDbContext db, PricingService pricing, HttpContext http, CancellationToken ct)
    {
        if (request.MarginPercent is null == request.FixedUnitPriceUsd is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["price"] = ["Provide exactly one of marginPercent or fixedUnitPriceUsd."] });
        }
        if (request.MarginPercent is < 0 or > MaxMarginPercent || request.FixedUnitPriceUsd is <= 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["price"] = ["Margin must be 0-300% and fixed price positive."] });
        }
        var item = await db.CatalogItems.FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null || !await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        if (item.IsPercentPriced)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["price"] = ["A percentage plan has no unit price to override; it is calculated on the monthly statement of account."],
            });
        }

        var candidate = new CustomerPrice { MarginPercent = request.MarginPercent, FixedUnitPriceUsd = request.FixedUnitPriceUsd };
        var unitPrice = Pricing.UnitPriceUsd(item, candidate);
        if (BelowCostGuard(unitPrice, item.CostUsd, request.AllowBelowCost, request.Justification, http) is { } refused)
        {
            return refused;
        }

        var price = await db.CustomerPrices.FirstOrDefaultAsync(p => p.OrganizationId == organizationId && p.CatalogItemId == itemId, ct);
        if (price is null)
        {
            price = new CustomerPrice { OrganizationId = organizationId, CatalogItemId = itemId };
            db.CustomerPrices.Add(price);
        }
        price.MarginPercent = request.MarginPercent;
        price.FixedUnitPriceUsd = request.FixedUnitPriceUsd;
        price.BelowCostJustification = unitPrice < item.CostUsd ? request.Justification!.Trim() : null;
        await db.SaveChangesAsync(ct);

        return Results.Ok(Pricing.Quote(item, price, await pricing.CurrentLocalRateAsync(ct)));
    }

    private static async Task<IResult> ListCustomerPricesAsync(Guid id, AppDbContext db, PricingService pricing, CancellationToken ct)
    {
        var item = await db.CatalogItems.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is null)
        {
            return Results.NotFound();
        }
        var rate = await pricing.CurrentLocalRateAsync(ct);
        var rows = await db.CustomerPrices.AsNoTracking().Where(p => p.CatalogItemId == id)
            .Join(db.Organizations.AsNoTracking(), p => p.OrganizationId, o => o.Id, (p, o) => new { p, o.Name })
            .ToListAsync(ct);
        return Results.Ok(rows.OrderBy(r => r.Name)
            .Select(r => new CustomerPriceDto(r.p.OrganizationId, r.Name, r.p.MarginPercent, r.p.FixedUnitPriceUsd, Pricing.Quote(item, r.p, rate))));
    }

    private static async Task<IResult> DeleteCustomerPriceAsync(Guid organizationId, Guid itemId, AppDbContext db, CancellationToken ct)
    {
        var price = await db.CustomerPrices.FirstOrDefaultAsync(p => p.OrganizationId == organizationId && p.CatalogItemId == itemId, ct);
        if (price is null)
        {
            return Results.NotFound();
        }
        db.CustomerPrices.Remove(price);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> CurrentRateAsync(PricingService pricing, CancellationToken ct) =>
        await pricing.CurrentLocalRateAsync(ct) is { } r
            ? Results.Ok(new ExchangeRateDto(r.FromCurrency, r.ToCurrency, r.Rate, r.EffectiveDate, r.Source))
            : Results.NotFound();

    private static async Task<IResult> CreateRateAsync(CreateExchangeRateRequest request, AppDbContext db, PricingService pricing, CancellationToken ct)
    {
        if (pricing.LocalCurrency is not { } local)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "No local currency is configured; prices are in USD only.");
        }
        var source = request.Source?.Trim() ?? "";
        if (request.Rate <= 0 || source.Length is < 2 or > 200)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["rate"] = ["A positive rate and a source (2-200 chars) are required."] });
        }
        // Rates are immutable once recorded so historical prices remain reproducible.
        if (await db.ExchangeRates.AnyAsync(r => r.FromCurrency == Pricing.BaseCurrency && r.ToCurrency == local && r.EffectiveDate == request.EffectiveDate, ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "A rate already exists for that currency and date.");
        }
        var rate = new ExchangeRate
        {
            FromCurrency = Pricing.BaseCurrency,
            ToCurrency = local,
            Rate = request.Rate,
            EffectiveDate = request.EffectiveDate,
            Source = source,
        };
        db.ExchangeRates.Add(rate);
        await db.SaveChangesAsync(ct);
        return Results.Created("/api/v1/finance/exchange-rates/current",
            new ExchangeRateDto(rate.FromCurrency, rate.ToCurrency, rate.Rate, rate.EffectiveDate, rate.Source));
    }
}
