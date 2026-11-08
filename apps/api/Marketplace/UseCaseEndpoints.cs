using System.Text.RegularExpressions;
using CspCommerce.Api.Domain;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Marketplace;

/// <summary>Customer view of a recommended license: the catalog items it matches for this organization, best first.</summary>
public sealed record UseCaseItemDto(Guid Id, string LicenseName, string Why, IReadOnlyList<Guid> CatalogItemIds);
public sealed record UseCaseTierDto(Guid Id, int MinUsers, int? MaxUsers, string Label, IReadOnlyList<UseCaseItemDto> Base, IReadOnlyList<UseCaseItemDto> AddOns);
public sealed record UseCaseDto(Guid Id, string Slug, string Title, string Summary, IReadOnlyList<string> Outcomes, string Service, IReadOnlyList<UseCaseTierDto> Tiers);

/// <summary>Partner view, with the catalog link of every item and how many catalog items it matches (0 = broken link).</summary>
public sealed record UseCaseItemAdminDto(
    UseCaseItemRole Role, string LicenseName, string Why, Guid? CatalogItemId, string? CatalogItemName, string? PartnerCenterProductId,
    string? PartnerCenterSkuId, int MatchCount);
public sealed record UseCaseTierAdminDto(int MinUsers, int? MaxUsers, string Label, IReadOnlyList<UseCaseItemAdminDto> Items);
public sealed record UseCaseAdminDto(
    Guid Id, string Slug, string Title, string Summary, IReadOnlyList<string> Outcomes, string Service, int SortOrder, bool IsPublished,
    Guid ConcurrencyStamp, IReadOnlyList<UseCaseTierAdminDto> Tiers);

public sealed record UpsertUseCaseItem(
    UseCaseItemRole Role, string? LicenseName, string? Why, Guid? CatalogItemId = null, string? PartnerCenterProductId = null, string? PartnerCenterSkuId = null);
public sealed record UpsertUseCaseTier(int MinUsers, int? MaxUsers, string? Label, IReadOnlyList<UpsertUseCaseItem>? Items);
public sealed record UpsertUseCaseRequest(
    string? Slug, string? Title, string? Summary, IReadOnlyList<string>? Outcomes, string? Service, int SortOrder, bool IsPublished,
    IReadOnlyList<UpsertUseCaseTier>? Tiers, Guid? ConcurrencyStamp = null);

/// <summary>
/// Licensing recommendations by use case, stored in the database (Diagnóstico 4.4). Items match the catalog by catalog
/// item ID or Partner Center product and SKU, never by name, so renaming a catalog item keeps the recommendation working.
/// </summary>
public static partial class UseCaseEndpoints
{
    public const int MaxTiers = 6;
    public const int MaxItemsPerTier = 10;
    public const int MaxOutcomes = 10;

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SlugPattern();

    public static IEndpointRouteBuilder MapUseCaseEndpoints(this IEndpointRouteBuilder app)
    {
        var mkt = app.MapGroup("/api/v1/marketplace").WithTags("Marketplace");
        mkt.MapGet("/use-cases", ListAsync).Produces<List<UseCaseDto>>();
        mkt.MapGet("/admin/use-cases", ListAdminAsync).Produces<List<UseCaseAdminDto>>().RequireAuthorization(Policies.PartnerStaff);
        mkt.MapPost("/admin/use-cases", CreateAsync).Produces<UseCaseAdminDto>(StatusCodes.Status201Created).RequireAuthorization(Policies.ManageCatalog);
        mkt.MapPut("/admin/use-cases/{id:guid}", UpdateAsync).Produces<UseCaseAdminDto>().RequireAuthorization(Policies.ManageCatalog);
        mkt.MapDelete("/admin/use-cases/{id:guid}", DeleteAsync).RequireAuthorization(Policies.ManageCatalog);
        mkt.MapPost("/admin/use-cases/link-by-name", LinkByNameAsync).Produces<UseCaseLinkResult>().RequireAuthorization(Policies.ManageCatalog);
        return app;
    }

    private static IQueryable<UseCase> WithTiers(AppDbContext db) =>
        db.UseCases.Include(u => u.Tiers).ThenInclude(t => t.Items);

    private static bool Matches(UseCaseItem item, CatalogItem i) =>
        i.Id == item.CatalogItemId ||
        (item.PartnerCenterProductId is not null && item.PartnerCenterSkuId is not null &&
         string.Equals(i.PartnerCenterProductId, item.PartnerCenterProductId, StringComparison.OrdinalIgnoreCase) &&
         string.Equals(i.PartnerCenterSkuId, item.PartnerCenterSkuId, StringComparison.OrdinalIgnoreCase));

    private static async Task<IResult> ListAsync(AppDbContext db, PricingService pricing, Guid organizationId, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var cases = await WithTiers(db).AsNoTracking().Where(u => u.IsPublished).OrderBy(u => u.SortOrder).ThenBy(u => u.Title).ToListAsync(ct);
        var visible = await pricing.VisibleItems(organizationId).AsNoTracking().ToListAsync(ct);

        UseCaseItemDto Item(UseCaseItem item) => new(item.Id, item.LicenseName, item.Why, visible.Where(i => Matches(item, i))
            .OrderBy(i => i.Id == item.CatalogItemId ? 0 : 1).ThenBy(UseCaseSeed.VariantRank).ThenBy(i => i.Name.Length)
            .Select(i => i.Id).ToList());

        return Results.Ok(cases.Select(u => new UseCaseDto(u.Id, u.Slug, u.Title, u.Summary, u.Outcomes, u.Service,
            u.Tiers.OrderBy(t => t.SortOrder).ThenBy(t => t.MinUsers).Select(t => new UseCaseTierDto(t.Id, t.MinUsers, t.MaxUsers, t.Label,
                t.Items.Where(i => i.Role == UseCaseItemRole.Base).OrderBy(i => i.SortOrder).Select(Item).ToList(),
                t.Items.Where(i => i.Role == UseCaseItemRole.AddOn).OrderBy(i => i.SortOrder).Select(Item).ToList())).ToList())).ToList());
    }

    private static async Task<List<UseCaseAdminDto>> AdminDtosAsync(AppDbContext db, IEnumerable<UseCase> cases, CancellationToken ct)
    {
        var catalog = await db.CatalogItems.AsNoTracking().ToListAsync(ct);
        UseCaseItemAdminDto Item(UseCaseItem i) => new(i.Role, i.LicenseName, i.Why, i.CatalogItemId,
            catalog.FirstOrDefault(c => c.Id == i.CatalogItemId)?.Name, i.PartnerCenterProductId, i.PartnerCenterSkuId, catalog.Count(c => Matches(i, c)));
        return cases.Select(u => new UseCaseAdminDto(u.Id, u.Slug, u.Title, u.Summary, u.Outcomes, u.Service, u.SortOrder, u.IsPublished, u.ConcurrencyStamp,
            u.Tiers.Where(t => !t.IsDeleted).OrderBy(t => t.SortOrder).Select(t => new UseCaseTierAdminDto(t.MinUsers, t.MaxUsers, t.Label,
                t.Items.Where(i => !i.IsDeleted).OrderBy(i => i.Role).ThenBy(i => i.SortOrder).Select(Item).ToList())).ToList())).ToList();
    }

    private static async Task<IResult> ListAdminAsync(AppDbContext db, CancellationToken ct)
    {
        var cases = await WithTiers(db).AsNoTracking().OrderBy(u => u.SortOrder).ThenBy(u => u.Title).ToListAsync(ct);
        return Results.Ok(await AdminDtosAsync(db, cases, ct));
    }

    private static async Task<IResult> CreateAsync(UpsertUseCaseRequest request, AppDbContext db, CancellationToken ct)
    {
        if (await ValidateAsync(request, db, null, ct) is { } invalid)
        {
            return invalid;
        }
        var useCase = new UseCase { Slug = "", Title = "", Summary = "", Service = "" };
        Apply(useCase, request);
        useCase.Tiers = BuildTiers(request);
        db.UseCases.Add(useCase);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/marketplace/admin/use-cases/{useCase.Id}", (await AdminDtosAsync(db, [useCase], ct))[0]);
    }

    private static async Task<IResult> UpdateAsync(Guid id, UpsertUseCaseRequest request, AppDbContext db, CancellationToken ct)
    {
        var useCase = await WithTiers(db).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (useCase is null)
        {
            return Results.NotFound();
        }
        if (request.ConcurrencyStamp is not { } stamp)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["concurrencyStamp"] = ["Se requiere concurrencyStamp."] });
        }
        if (await ValidateAsync(request, db, id, ct) is { } invalid)
        {
            return invalid;
        }
        db.Entry(useCase).Property(u => u.ConcurrencyStamp).OriginalValue = stamp;
        Apply(useCase, request);
        // Tiers and items are replaced as a whole (soft-deleted, so the audit keeps the previous version).
        foreach (var tier in useCase.Tiers.ToList())
        {
            db.UseCaseItems.RemoveRange(tier.Items);
            db.UseCaseTiers.Remove(tier);
        }
        foreach (var tier in BuildTiers(request))
        {
            tier.UseCaseId = useCase.Id;
            db.UseCaseTiers.Add(tier);
        }
        // The aggregate changed even if only its children did: bump its stamp so stale editors conflict.
        db.Entry(useCase).State = EntityState.Modified;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Otra persona modificó este caso de uso. Recarga y vuelve a intentarlo.");
        }
        var saved = await WithTiers(db).AsNoTracking().SingleAsync(u => u.Id == id, ct);
        return Results.Ok((await AdminDtosAsync(db, [saved], ct))[0]);
    }

    private static async Task<IResult> DeleteAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var useCase = await WithTiers(db).FirstOrDefaultAsync(u => u.Id == id, ct);
        if (useCase is null)
        {
            return Results.NotFound();
        }
        foreach (var tier in useCase.Tiers)
        {
            db.UseCaseItems.RemoveRange(tier.Items);
            db.UseCaseTiers.Remove(tier);
        }
        db.UseCases.Remove(useCase);
        await db.SaveChangesAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> LinkByNameAsync(AppDbContext db, CancellationToken ct) =>
        Results.Ok(await UseCaseSeed.LinkByNameAsync(db, ct));

    private static void Apply(UseCase useCase, UpsertUseCaseRequest r)
    {
        useCase.Slug = r.Slug!.Trim().ToLowerInvariant();
        useCase.Title = r.Title!.Trim();
        useCase.Summary = r.Summary!.Trim();
        useCase.Service = r.Service!.Trim();
        useCase.Outcomes = (r.Outcomes ?? []).Select(o => o.Trim()).Where(o => o.Length > 0).ToList();
        useCase.SortOrder = r.SortOrder;
        useCase.IsPublished = r.IsPublished;
    }

    private static List<UseCaseTier> BuildTiers(UpsertUseCaseRequest r) =>
        r.Tiers!.Select((t, ti) => new UseCaseTier
        {
            MinUsers = t.MinUsers,
            MaxUsers = t.MaxUsers,
            Label = t.Label!.Trim(),
            SortOrder = ti,
            Items = t.Items!.Select((i, ii) => new UseCaseItem
            {
                Role = i.Role,
                LicenseName = i.LicenseName!.Trim(),
                Why = i.Why?.Trim() ?? "",
                CatalogItemId = i.CatalogItemId,
                PartnerCenterProductId = Blank(i.PartnerCenterProductId),
                PartnerCenterSkuId = Blank(i.PartnerCenterSkuId),
                SortOrder = ii,
            }).ToList(),
        }).ToList();

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task<IResult?> ValidateAsync(UpsertUseCaseRequest r, AppDbContext db, Guid? id, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string key, string message) => errors[key] = [.. errors.GetValueOrDefault(key) ?? [], message];
        static bool Len(string? s, int min, int max) => s?.Trim() is { } v && v.Length >= min && v.Length <= max;

        var slug = r.Slug?.Trim().ToLowerInvariant();
        if (slug is null || slug.Length > UseCase.SlugMaxLength || !SlugPattern().IsMatch(slug))
        {
            Add("slug", "Usa minúsculas, números y guiones (máx. 64), p. ej. gestion-de-dispositivos.");
        }
        if (!Len(r.Title, 3, 200))
        {
            Add("title", "El título debe tener entre 3 y 200 caracteres.");
        }
        if (!Len(r.Summary, 3, 1000))
        {
            Add("summary", "El resumen debe tener entre 3 y 1000 caracteres.");
        }
        if (!Len(r.Service, 3, 1000))
        {
            Add("service", "Describe el servicio profesional (3 a 1000 caracteres).");
        }
        if (r.Outcomes is { Count: > MaxOutcomes } || r.Outcomes?.Any(o => o is null || o.Trim().Length > 200) == true)
        {
            Add("outcomes", $"Hasta {MaxOutcomes} beneficios de máximo 200 caracteres.");
        }
        if (r.Tiers is not { Count: > 0 and <= MaxTiers })
        {
            Add("tiers", $"Define entre 1 y {MaxTiers} rangos de usuarios.");
        }
        var catalogIds = new HashSet<Guid>();
        foreach (var (t, ti) in (r.Tiers ?? []).Select((t, i) => (t, i)))
        {
            var key = $"tiers[{ti}]";
            if (t.MinUsers < 1 || t.MaxUsers is { } max && max < t.MinUsers)
            {
                Add(key, "El rango de usuarios no es válido (mínimo 1 y máximo mayor o igual que el mínimo).");
            }
            if (!Len(t.Label, 1, 100))
            {
                Add(key, "Cada rango necesita una etiqueta (máx. 100 caracteres).");
            }
            if (t.Items is not { Count: > 0 and <= MaxItemsPerTier } || t.Items.All(i => i.Role != UseCaseItemRole.Base))
            {
                Add(key, $"Cada rango necesita al menos una licencia base y hasta {MaxItemsPerTier} licencias.");
                continue;
            }
            foreach (var item in t.Items)
            {
                if (!Enum.IsDefined(item.Role) || !Len(item.LicenseName, 2, 200) || (item.Why?.Trim().Length ?? 0) > 500)
                {
                    Add(key, "Cada licencia necesita un nombre (2 a 200 caracteres) y una explicación de máximo 500.");
                }
                if (Blank(item.PartnerCenterProductId) is null != (Blank(item.PartnerCenterSkuId) is null) ||
                    item.PartnerCenterProductId?.Trim().Length > 64 || item.PartnerCenterSkuId?.Trim().Length > 64)
                {
                    Add(key, "Indica el producto y el SKU de Partner Center juntos (máx. 64 caracteres).");
                }
                if (item.CatalogItemId is { } cid)
                {
                    catalogIds.Add(cid);
                }
            }
        }
        if (catalogIds.Count > 0 && await db.CatalogItems.CountAsync(i => catalogIds.Contains(i.Id), ct) != catalogIds.Count)
        {
            Add("tiers", "Una licencia apunta a un ítem del catálogo que no existe.");
        }
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }
        if (await db.UseCases.AnyAsync(u => u.Slug == slug && u.Id != id, ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Ya existe un caso de uso con ese identificador.");
        }
        return null;
    }
}
