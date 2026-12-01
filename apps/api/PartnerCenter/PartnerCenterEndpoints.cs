using CspCommerce.Api.Domain;
using CspCommerce.Api.Organizations;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CspCommerce.Api.PartnerCenter;

public sealed record SyncRunDto(
    Guid Id, SyncKind Kind, SyncStatus Status, DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt,
    int ItemsRead, int ItemsCreated, int ItemsUpdated, int ItemsFailed, string? Error,
    // SYNC-ONLINE-01: manual (console), scheduled (automatic) or a customer's "Actualizar" (with its organization).
    SyncTrigger Trigger = SyncTrigger.Manual, Guid? OrganizationId = null,
    // CATALOG-SYNC-01: catalog items marked as no longer offered by Partner Center.
    int ItemsRetired = 0,
    // CATALOG-SYNC-02: new offers not created as drafts (term and cycle not allowed) and sync drafts removed for that reason.
    int ItemsSkipped = 0, int ItemsCleaned = 0);

public sealed record SubscriptionDto(
    Guid Id, string PartnerCenterSubscriptionId, string? OfferId, string? OfferName, string? FriendlyName, string? ProductType,
    int Quantity, string? Status, string? BillingCycle, string? TermDuration, bool AutoRenewEnabled, bool IsTrial,
    DateTimeOffset? CommitmentEndDate, DateTimeOffset? CancellationAllowedUntilDate, DateTimeOffset LastSyncedAt,
    DateTimeOffset? MissingFromSourceSince, int? MinQuantity = null, int? MaxQuantity = null, decimal? UnitPriceUsd = null,
    // SUBS-NEW-01: bought through the portal (order and purchase time), still waiting for Microsoft's listing, and the
    // effective end of the portal's cancellation window (SUBS-QTY-01: Partner Center's date − margin, capped at
    // purchase + 144 h). Null when not applicable.
    Guid? SourceOrderId = null, string? SourceOrderNumber = null, DateTimeOffset? PurchasedAt = null,
    DateTimeOffset? PendingSourceSince = null, bool IsTermBased = false, DateTimeOffset? CancelAllowedUntil = null,
    bool AwaitingSubscriptionId = false,
    // SUBS-QTY-01: whether its licenses can be changed from the portal, the portal's window in hours, and the latest change.
    bool SupportsQuantityChange = false, int CancellationWindowHours = CancellationWindow.DefaultPortalHours,
    Marketplace.SubscriptionQuantityChangeDto? QuantityChange = null);

/// <summary>A purchasable combination for building a catalog item: SKU + availability + term + billing cycle.</summary>
public sealed record ProductOfferDto(
    string SkuId, string? SkuTitle, int MinimumQuantity, int MaximumQuantity, bool IsTrial,
    string AvailabilityId, string? CatalogItemId, string? TermDuration, string? BillingCycle, string? TermDescription);

/// <summary>
/// PC-MODE-BADGE-01: how the Hub writes to Partner Center, for the console's top bar. Read-only and partner roles only;
/// it carries how many customer tenants are allowlisted, never their IDs, and no secret or app registration value.
/// </summary>
/// <param name="AllowlistedTenants">Tenants on the effective allowlist (PROV-AUTO-03: the variable plus active portals, without repeats).</param>
/// <param name="AllowActiveSelfServicePortals">PROV-AUTO-03: whether an active self-service portal authorizes its customer.</param>
/// <param name="ConfiguredTenants">Tenants of PartnerCenter:Writes:TenantAllowlist.</param>
/// <param name="ActivePortalTenants">Tenants authorized by an active self-service portal (0 with the flag off), some may also be configured.</param>
public sealed record PartnerCenterWriteModeDto(
    PartnerCenterWriteMode Mode, bool IntegrationEnabled, int AllowlistedTenants, bool AttestationAccepted, bool AutoProvision,
    bool SelfServiceDirectExecution, bool AllowActiveSelfServicePortals, int ConfiguredTenants, int ActivePortalTenants);

public sealed record ProductDto(string ProductId, string Country, string TargetView, string? Title, string? ProductType, string? PublisherName);

public static class PartnerCenterEndpoints
{
    public static IServiceCollection AddPartnerCenter(this IServiceCollection services)
    {
        services.AddOptions<PartnerCenterOptions>()
            .BindConfiguration(PartnerCenterOptions.Section)
            .ValidateDataAnnotations()
            .Validate(o => !o.Enabled || (!string.IsNullOrEmpty(o.TenantId) && !string.IsNullOrEmpty(o.ClientId)),
                "PartnerCenter:TenantId and PartnerCenter:ClientId are required when PartnerCenter:Enabled is true.")
            // PROV-AUTO-03 keeps this: the variable stays the partner's explicit, deliberate list for Live, even when active
            // self-service portals also authorize their customers (AllowActiveSelfServicePortals only widens it).
            .Validate(o => o.Writes.Mode != PartnerCenterWriteMode.Live || o.Writes.TenantAllowlist is { Length: > 0 },
                "PartnerCenter:Writes:TenantAllowlist is required when writes are Live.")
            .Validate(o => o.Writes.TenantAllowlist is null || o.Writes.TenantAllowlist.All(id => Guid.TryParse(id, out _)),
                "PartnerCenter:Writes:TenantAllowlist must contain tenant GUIDs.")
            .Validate(o => o.SubscriptionSyncTenantIds is null || o.SubscriptionSyncTenantIds.All(id => Guid.TryParse(id, out _)),
                "PartnerCenter:SubscriptionSyncTenantIds must contain tenant GUIDs.")
            .Validate(o => o.OnlineSync.SubscriptionIntervalMinutes is >= 0 and <= 1440 && o.OnlineSync.CustomersIntervalHours is >= 0 and <= 720 &&
                           o.OnlineSync.ProductsIntervalHours is >= 0 and <= 720 && o.OnlineSync.CatalogIntervalHours is >= 0 and <= 720 && o.OnlineSync.ExpectedPropagationMinutes is >= 1 and <= 240 &&
                           o.OnlineSync.PortalPollSeconds is >= 2 and <= 300 && o.OnlineSync.PortalPollMaxMinutes is >= 1 and <= 120,
                "PartnerCenter:OnlineSync values are out of range (intervals ≥ 0, ExpectedPropagationMinutes 1-240, PortalPollSeconds 2-300, PortalPollMaxMinutes 1-120).")
            .Validate(o => o.Writes.AutoProvisionMaxOrderAgeHours is >= 1 and <= 720,
                "PartnerCenter:Writes:AutoProvisionMaxOrderAgeHours must be between 1 and 720.")
            .Validate(o => CatalogDraftTerms.Parse(o.CatalogDraftTermCycles) is not null,
                "PartnerCenter:CatalogDraftTermCycles must list TERM/cycle combinations the portal sells (P1M/monthly, P1Y/monthly, P1Y/annual, P3Y/monthly, P3Y/annual, P3Y/triennial), e.g. \"P1Y/monthly,P1M/monthly\".")
            .ValidateOnStart();
        // CATALOG-SYNC-02: also as one comma-separated value.
        services.AddSingleton<IPostConfigureOptions<PartnerCenterOptions>, CatalogDraftTerms.CommaSeparatedValue>();

        services.AddSingleton<IPartnerCenterTokenProvider, AzureIdentityTokenProvider>();
        services.AddSingleton<IRetryDelay, TaskRetryDelay>();
        // PROV-AUTO-03: the effective write allowlist (variable + active self-service portals), read fresh on every check.
        services.AddSingleton<Provisioning.IPartnerCenterWriteAllowlist, Provisioning.PartnerCenterWriteAllowlist>();
        services.AddTransient<WriteGuardHandler>();
        services.AddTransient<RetryHandler>();
        services.AddTransient<PartnerCenterAuthHandler>();

        services.AddHttpClient<IPartnerCenterClient, PartnerCenterClient>(PartnerCenterClient.HttpClientName, (sp, http) =>
            {
                var o = sp.GetRequiredService<IOptions<PartnerCenterOptions>>().Value;
                http.BaseAddress = new Uri(o.BaseUrl.EndsWith('/') ? o.BaseUrl : o.BaseUrl + "/");
                http.Timeout = o.RequestTimeout;
            })
            // Outermost first: guard writes, then retry, then authenticate each attempt.
            .AddHttpMessageHandler<WriteGuardHandler>()
            .AddHttpMessageHandler<RetryHandler>()
            .AddHttpMessageHandler<PartnerCenterAuthHandler>();

        services.AddScoped<PartnerCenterSyncService>();
        services.AddScoped<CatalogSyncService>();
        services.AddSingleton<SyncQueue>();
        services.AddSingleton<SyncRunner>();
        services.AddHostedService<SyncWorker>();
        // SYNC-ONLINE-01: periodic incremental sync (read-only).
        services.AddSingleton<OnlineSyncScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<OnlineSyncScheduler>());
        return services;
    }

    public static IEndpointRouteBuilder MapPartnerCenterEndpoints(this IEndpointRouteBuilder app)
    {
        var sync = app.MapGroup("/api/v1/partner-center/sync").WithTags("Partner Center")
            .RequireAuthorization(Policies.ManageOrganizations);
        sync.MapPost("/{kind}", StartSyncAsync).Produces<SyncRunDto>();
        sync.MapGet("/runs/{id:guid}", GetRunAsync).Produces<SyncRunDto>().WithName("GetSyncRun");
        sync.MapGet("/runs", ListRunsAsync).Produces<List<SyncRunDto>>();

        app.MapGet("/api/v1/organizations/{id:guid}/subscriptions", ListSubscriptionsAsync).Produces<List<SubscriptionDto>>().WithTags("Subscriptions");
        app.MapGet("/api/v1/organizations/{id:guid}/subscriptions/{subscriptionId:guid}/refundable", RefundableAsync).Produces<RefundableDto>().WithTags("Subscriptions");
        app.MapGet("/api/v1/partner-center/write-mode", WriteMode).Produces<PartnerCenterWriteModeDto>().WithTags("Partner Center")
            .RequireAuthorization(Policies.PartnerStaff)
            .WithSummary("Modo de escritura de Partner Center (desactivado, simulado o Live limitado a la allowlist), sin IDs de tenants ni secretos.");
        app.MapGet("/api/v1/partner-center/products", ListProductsAsync).Produces<PagedResult<ProductDto>>().WithTags("Partner Center")
            .RequireAuthorization(Policies.PartnerStaff);
        app.MapGet("/api/v1/partner-center/products/{productId}/offers", ListProductOffersAsync).Produces<List<ProductOfferDto>>().WithTags("Partner Center")
            .RequireAuthorization(Policies.ManageCatalog);
        return app;
    }

    /// <summary>
    /// PC-MODE-BADGE-01: the configured write mode; Live always comes with a non-empty TenantAllowlist (validated at
    /// startup). PROV-AUTO-03: <paramref name="counts"/> adds the customers an active self-service portal authorizes.
    /// </summary>
    internal static PartnerCenterWriteModeDto WriteModeOf(PartnerCenterOptions options, Provisioning.WriteAllowlistCounts? counts = null)
    {
        var writes = options.Writes;
        var configured = Provisioning.PartnerCenterWriteAllowlist.ConfiguredTenants(writes).Count;
        counts ??= new Provisioning.WriteAllowlistCounts(configured, 0, configured);
        return new PartnerCenterWriteModeDto(writes.Mode, options.Enabled, counts.Effective, writes.PartnerOnRecordAttestationAccepted,
            writes.AutoProvision, writes.SelfServiceDirectExecution, writes.AllowActiveSelfServicePortals, counts.Configured, counts.ActivePortals);
    }

    private static async Task<IResult> WriteMode(IOptions<PartnerCenterOptions> options, Provisioning.IPartnerCenterWriteAllowlist allowlist, CancellationToken ct) =>
        Results.Ok(WriteModeOf(options.Value, await allowlist.CountAsync(ct)));

    internal static SyncRunDto ToDto(SyncRun r) =>
        new(r.Id, r.Kind, r.Status, r.CreatedAt, r.StartedAt, r.CompletedAt, r.ItemsRead, r.ItemsCreated, r.ItemsUpdated, r.ItemsFailed, r.Error,
            r.Trigger, r.OrganizationId, r.ItemsRetired, r.ItemsSkipped, r.ItemsCleaned);

    private static async Task<IResult> StartSyncAsync(
        string kind, AppDbContext db, SyncQueue queue, ICurrentUser user, IOptions<PartnerCenterOptions> options, Operations.AppInstance instance, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Partner Center integration is not enabled.");
        }
        if (!Enum.TryParse<SyncKind>(kind, ignoreCase: true, out var syncKind) || !Enum.IsDefined(syncKind))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["Use customers, subscriptions, products or catalog."] });
        }

        // One active run per kind keeps syncs from racing each other on the same rows (scheduled runs included).
        if (await db.SyncRuns.AnyAsync(r => r.Kind == syncKind && r.Scope == SyncRun.AllScope && (r.Status == SyncStatus.Pending || r.Status == SyncStatus.Running), ct))
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: $"A {syncKind} sync is already in progress.");
        }

        var run = new SyncRun { Kind = syncKind, Status = SyncStatus.Pending, RequestedBy = user.ObjectId, OwnerInstanceId = instance.Id, Trigger = SyncTrigger.Manual };
        db.SyncRuns.Add(run);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // SYNC-ONLINE-01: a scheduled run of this kind started at the same moment (one active run per kind, unique index).
            return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: $"A {syncKind} sync is already in progress.");
        }
        await queue.EnqueueAsync(run.Id, ct);

        return Results.AcceptedAtRoute("GetSyncRun", new { id = run.Id }, ToDto(run));
    }

    private static async Task<IResult> GetRunAsync(Guid id, AppDbContext db, CancellationToken ct)
    {
        var run = await db.SyncRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        return run is null ? Results.NotFound() : Results.Ok(ToDto(run));
    }

    private static async Task<IResult> ListRunsAsync(AppDbContext db, CancellationToken ct)
    {
        // SYNC-ONLINE-01: scheduled runs make this table grow, so PostgreSQL sorts and limits; SQLite (local tests) cannot
        // order by DateTimeOffset and sorts in memory.
        var runs = db.Database.IsNpgsql()
            ? await db.SyncRuns.AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(50).ToListAsync(ct)
            : (await db.SyncRuns.AsNoTracking().ToListAsync(ct)).OrderByDescending(r => r.CreatedAt).Take(50).ToList();
        return Results.Ok(runs.Select(ToDto));
    }

    /// <summary>
    /// Live refundable licenses of one subscription. NCE allows removing licenses added recently (each addition has
    /// its own window) even after the subscription's general cancellation window closed (Codex review H08).
    /// </summary>
    private static async Task<IResult> RefundableAsync(
        Guid id, Guid subscriptionId, AppDbContext db, IPartnerCenterClient client, IOptions<PartnerCenterOptions> options,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Partner Center integration is not enabled.");
        }
        var org = await db.Organizations.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
        var sub = await db.CustomerSubscriptions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == subscriptionId && s.OrganizationId == id, ct);
        if (org?.PartnerCenterTenantId is not { } tenant || sub is null)
        {
            return Results.NotFound();
        }
        var state = NceSubscriptionState.FromResource(
            await client.GetSubscriptionResourceAsync(tenant, sub.PartnerCenterSubscriptionId, http.TraceIdentifier, ct));
        var now = clock.GetUtcNow();
        // SUBS-QTY-01: each window closes the same margin earlier than Microsoft's (6 days instead of 7 by default).
        var margin = CancellationWindow.Margin(options.Value.Writes.CancellationWindow);
        return Results.Ok(new RefundableDto(state.Quantity, NceRules.ReducibleQuantity(state, now, margin),
            state.Refundable.Where(d => d.AllowedUntil - margin > now).OrderBy(d => d.AllowedUntil)
                .Select(d => d with { AllowedUntil = d.AllowedUntil - margin }).ToList()));
    }

    private static async Task<IResult> ListSubscriptionsAsync(
        Guid id, AppDbContext db, Marketplace.PricingService pricing, IOptions<PartnerCenterOptions> options, TimeProvider clock, CancellationToken ct)
    {
        // Organization visibility check first so another tenant's ID yields 404, not an empty list.
        if (!await db.Organizations.AnyAsync(o => o.Id == id, ct))
        {
            return Results.NotFound();
        }

        var subs = await db.CustomerSubscriptions.AsNoTracking()
            .Where(s => s.OrganizationId == id)
            .OrderBy(s => s.OfferName).ThenBy(s => s.PartnerCenterSubscriptionId)
            .ToListAsync(ct);
        // Quantity limits come from the catalog item mapped to the exact offer, so the portal can validate as the
        // customer types instead of letting the API reject absurd quantities later (Diagnóstico P0-03).
        var productIds = subs.Select(s => s.OfferId?.Split(':')[0]).Where(p => p is not null).Distinct().ToList();
        var catalog = (await db.CatalogItems.AsNoTracking().Where(i => productIds.Contains(i.PartnerCenterProductId)).ToListAsync(ct))
            .ToLookup(i => (i.PartnerCenterProductId, i.PartnerCenterSkuId));
        // The customer's own price per unit, so the portal can show what each subscription costs (Diagnóstico UX-07).
        var prices = await pricing.CustomerPricesAsync(id, ct);
        var orderIds = subs.Where(s => s.SourceOrderId != null).Select(s => s.SourceOrderId!.Value).Distinct().ToList();
        var orderNumbers = orderIds.Count == 0 ? []
            : await db.Orders.AsNoTracking().Where(o => orderIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Number, ct);
        var window = options.Value.Writes.CancellationWindow;
        var changes = await Marketplace.SubscriptionChangeRules.LatestChangesAsync(db, id, subs.ToDictionary(s => s.Id, s => s.Quantity), clock.GetUtcNow(), ct);
        var items = subs.Select(s =>
        {
            var parts = s.OfferId?.Split(':') ?? [];
            var item = parts.Length >= 2
                ? Billing.Rebilling.ResolveItem(catalog[(parts[0], parts[1])].ToList(), parts.Length > 2 ? parts[2] : null, s.TermDuration, s.BillingCycle)
                : null;
            return new SubscriptionDto(s.Id, s.PartnerCenterSubscriptionId, s.OfferId, s.OfferName, s.FriendlyName, s.ProductType,
                s.Quantity, s.Status, s.BillingCycle, s.TermDuration, s.AutoRenewEnabled, s.IsTrial, s.CommitmentEndDate,
                s.CancellationAllowedUntilDate, s.LastSyncedAt, s.MissingFromSourceSince, item?.MinQuantity, item?.MaxQuantity,
                item is null ? null : Marketplace.Pricing.UnitPriceUsd(item, prices.GetValueOrDefault(item.Id)),
                s.SourceOrderId, s.SourceOrderId is { } o ? orderNumbers.GetValueOrDefault(o) : null, s.PurchasedAt,
                s.PendingSourceSince, s.IsTermBased, s.CancelAllowedUntil(window), s.HasPlaceholderId,
                Marketplace.SubscriptionChangeRules.SupportsQuantity(s, item), options.Value.Writes.CancellationWindowHours,
                changes.GetValueOrDefault(s.Id));
        }).ToList();
        return Results.Ok(items);
    }

    /// <summary>
    /// Live, read-only lookup of a product's SKUs, availabilities and terms in the partner's market, so catalog items
    /// can be mapped by choosing an option instead of typing Partner Center IDs.
    /// </summary>
    private static async Task<IResult> ListProductOffersAsync(
        string productId, IPartnerCenterClient client, IOptions<PartnerCenterOptions> options, HttpContext http, CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Partner Center integration is not enabled.");
        }
        var country = options.Value.CatalogCountries.FirstOrDefault() ?? options.Value.DefaultCountryCode;
        var correlationId = http.TraceIdentifier;
        var offers = new List<ProductOfferDto>();
        try
        {
            await foreach (var sku in client.GetSkusAsync(productId, country, correlationId, ct))
            {
                await foreach (var availability in client.GetAvailabilitiesAsync(productId, sku.Id, country, correlationId, ct))
                {
                    if (!availability.IsPurchasable)
                    {
                        continue;
                    }
                    foreach (var term in availability.Terms is { Count: > 0 } terms ? terms : [new PcTerm(null, null, null)])
                    {
                        offers.Add(new ProductOfferDto(sku.Id, sku.Title, sku.MinimumQuantity, sku.MaximumQuantity, sku.IsTrial,
                            availability.Id, availability.CatalogItemId, term.Duration, term.BillingCycle?.ToLowerInvariant(), term.Description));
                    }
                }
            }
        }
        catch (PartnerCenterException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
        {
            return Results.NotFound();
        }
        return Results.Ok(offers);
    }

    private static async Task<IResult> ListProductsAsync(
        AppDbContext db, string? country = null, string? targetView = null, string? search = null, int page = 1, int pageSize = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, OrganizationEndpoints.MaxPageSize);

        var query = db.PartnerCenterProducts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(country))
        {
            var cc = country.Trim().ToUpperInvariant();
            query = query.Where(p => p.Country == cc);
        }
        if (!string.IsNullOrWhiteSpace(targetView))
        {
            query = query.Where(p => p.TargetView == targetView);
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.WhereAnyContains(db, search, p => p.Title);
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderBy(p => p.Title).ThenBy(p => p.ProductId)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new ProductDto(p.ProductId, p.Country, p.TargetView, p.Title, p.ProductType, p.PublisherName))
            .ToListAsync(ct);
        return Results.Ok(new PagedResult<ProductDto>(items, page, pageSize, total));
    }
}
