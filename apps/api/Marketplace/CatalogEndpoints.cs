using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

public sealed record CategoryDto(Guid Id, string Name, string Slug, int SortOrder);
public sealed record CreateCategoryRequest(string? Name, string? Slug, int SortOrder);

/// <summary>Customer-facing view: price only, no cost, margin or Partner Center identifiers.</summary>
public sealed record CatalogItemDto(
    Guid Id, string Sku, string Name, string? Description, Guid CategoryId, CatalogItemKind Kind, string? TermDuration,
    string? BillingCycle, int MinQuantity, int MaxQuantity, PriceQuote? Price);

/// <summary>Partner staff view, including cost, margin, publication state and Partner Center mapping.</summary>
public sealed record CatalogItemAdminDto(
    Guid Id, string Sku, string Name, string? Description, Guid CategoryId, CatalogItemKind Kind, string? TermDuration,
    string? BillingCycle, int MinQuantity, int MaxQuantity, decimal CostUsd, decimal DefaultMarginPercent, bool IsPublished,
    string? PartnerCenterProductId, string? PartnerCenterSkuId, string? PartnerCenterAvailabilityId, Guid ConcurrencyStamp,
    PriceQuote ListPrice);

public sealed record UpsertCatalogItemRequest(
    string? Sku, string? Name, string? Description, Guid CategoryId, CatalogItemKind Kind, string? TermDuration, string? BillingCycle,
    decimal CostUsd, decimal DefaultMarginPercent, int MinQuantity, int MaxQuantity, bool IsPublished,
    string? PartnerCenterProductId, string? PartnerCenterSkuId, string? PartnerCenterAvailabilityId, Guid? ConcurrencyStamp);

public sealed record SetCustomerPriceRequest(decimal? MarginPercent, decimal? FixedUnitPriceUsd);

public sealed record ExchangeRateDto(string FromCurrency, string ToCurrency, decimal Rate, DateOnly EffectiveDate, string Source);
public sealed record CreateExchangeRateRequest(decimal Rate, DateOnly EffectiveDate, string? Source);

public static class CatalogEndpoints
{
    public const decimal MaxMarginPercent = 300m;

    public static IServiceCollection AddMarketplace(this IServiceCollection services)
    {
        services.AddOptions<MarketplaceOptions>().BindConfiguration(MarketplaceOptions.Section)
            .Validate(o => Pricing.NormalizeCurrency(o.LocalCurrency) is null or { Length: 3 }, "Marketplace:LocalCurrency must be an ISO 4217 code or empty.")
            .ValidateOnStart();
        services.AddScoped<PricingService>();
        return services;
    }

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        var mkt = app.MapGroup("/api/v1/marketplace").WithTags("Marketplace");
        mkt.MapGet("/categories", ListCategoriesAsync);
        mkt.MapPost("/categories", CreateCategoryAsync).RequireAuthorization(Policies.ManageCatalog);
        mkt.MapGet("/items", ListItemsAsync);
        mkt.MapGet("/admin/items", ListAdminItemsAsync).RequireAuthorization(Policies.PartnerStaff);
        mkt.MapPost("/admin/items", CreateItemAsync).RequireAuthorization(Policies.ManageCatalog);
        mkt.MapPut("/admin/items/{id:guid}", UpdateItemAsync).RequireAuthorization(Policies.ManageCatalog);

        app.MapPut("/api/v1/organizations/{organizationId:guid}/prices/{itemId:guid}", SetCustomerPriceAsync)
            .WithTags("Marketplace").RequireAuthorization(Policies.ManageCatalog);

        var fx = app.MapGroup("/api/v1/finance/exchange-rates").WithTags("Finance");
        fx.MapGet("/current", CurrentRateAsync);
        fx.MapPost("/", CreateRateAsync).RequireAuthorization(Policies.ManageFinance);
        return app;
    }

    private static async Task<IResult> ListCategoriesAsync(AppDbContext db, CancellationToken ct) =>
        Results.Ok(await db.ProductCategories.AsNoTracking().OrderBy(c => c.SortOrder).ThenBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Name, c.Slug, c.SortOrder)).ToListAsync(ct));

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
        var category = new ProductCategory { Name = name, Slug = slug, SortOrder = request.SortOrder };
        db.ProductCategories.Add(category);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/marketplace/categories/{category.Id}", new CategoryDto(category.Id, name, slug, category.SortOrder));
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

        var query = db.CatalogItems.AsNoTracking().Where(i => i.IsPublished);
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
            var term = search.Trim().ToLower();
            query = query.Where(i => i.Name.ToLower().Contains(term) || i.Sku.ToLower().Contains(term));
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(i => i.Name).ThenBy(i => i.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        var prices = await pricing.CustomerPricesAsync(organizationId, ct);
        var rate = await pricing.CurrentLocalRateAsync(ct);

        var dtos = items.Select(i => new CatalogItemDto(i.Id, i.Sku, i.Name, i.Description, i.CategoryId, i.Kind, i.TermDuration,
            i.BillingCycle, i.MinQuantity, i.MaxQuantity, Pricing.Quote(i, prices.GetValueOrDefault(i.Id), rate))).ToList();
        return Results.Ok(new PagedResult<CatalogItemDto>(dtos, page, pageSize, total));
    }

    private static CatalogItemAdminDto ToAdminDto(CatalogItem i, ExchangeRate? rate) =>
        new(i.Id, i.Sku, i.Name, i.Description, i.CategoryId, i.Kind, i.TermDuration, i.BillingCycle, i.MinQuantity, i.MaxQuantity,
            i.CostUsd, i.DefaultMarginPercent, i.IsPublished, i.PartnerCenterProductId, i.PartnerCenterSkuId,
            i.PartnerCenterAvailabilityId, i.ConcurrencyStamp, Pricing.Quote(i, null, rate));

    private static async Task<IResult> ListAdminItemsAsync(AppDbContext db, PricingService pricing, CancellationToken ct)
    {
        var rate = await pricing.CurrentLocalRateAsync(ct);
        var items = await db.CatalogItems.AsNoTracking().OrderBy(i => i.Name).ToListAsync(ct);
        return Results.Ok(items.Select(i => ToAdminDto(i, rate)));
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
        if (r.IsPublished && string.IsNullOrWhiteSpace(r.PartnerCenterProductId))
        {
            errors["isPublished"] = ["Only items mapped to a Partner Center product can be published."];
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
    }

    private static async Task<IResult> CreateItemAsync(UpsertCatalogItemRequest request, AppDbContext db, PricingService pricing, CancellationToken ct)
    {
        var errors = await ValidateAsync(request, db, null, ct);
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        var item = new CatalogItem { Sku = "", Name = "" };
        Apply(item, request);
        db.CatalogItems.Add(item);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/marketplace/admin/items/{item.Id}", ToAdminDto(item, await pricing.CurrentLocalRateAsync(ct)));
    }

    private static async Task<IResult> UpdateItemAsync(Guid id, UpsertCatalogItemRequest request, AppDbContext db, PricingService pricing, CancellationToken ct)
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
        if (request.ConcurrencyStamp is { } stamp)
        {
            db.Entry(item).Property(i => i.ConcurrencyStamp).OriginalValue = stamp;
        }
        Apply(item, request);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "The item was modified by someone else.");
        }
        return Results.Ok(ToAdminDto(item, await pricing.CurrentLocalRateAsync(ct)));
    }

    private static async Task<IResult> SetCustomerPriceAsync(
        Guid organizationId, Guid itemId, SetCustomerPriceRequest request, AppDbContext db, PricingService pricing, CancellationToken ct)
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

        var price = await db.CustomerPrices.FirstOrDefaultAsync(p => p.OrganizationId == organizationId && p.CatalogItemId == itemId, ct);
        if (price is null)
        {
            price = new CustomerPrice { OrganizationId = organizationId, CatalogItemId = itemId };
            db.CustomerPrices.Add(price);
        }
        price.MarginPercent = request.MarginPercent;
        price.FixedUnitPriceUsd = request.FixedUnitPriceUsd;
        await db.SaveChangesAsync(ct);

        return Results.Ok(Pricing.Quote(item, price, await pricing.CurrentLocalRateAsync(ct)));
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
