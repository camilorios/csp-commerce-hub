using CspCommerce.Api.Domain;
using CspCommerce.Api.Marketplace;
using CspCommerce.Api.Persistence;
using CspCommerce.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace CspCommerce.Api.Organizations;

/// <summary>HOME-01: the customer's managed-services plan of one technology («Sin plan» when null).</summary>
public sealed record HomePlanDto(ManagedServiceLine ServiceLine, string? PlanName, decimal? PercentOfStatement, DateTimeOffset? Since);

/// <summary>HOME-01: one product line of the licenses card.</summary>
public sealed record HomeLicenseDto(string Name, int Quantity);

/// <summary>
/// HOME-01: licenses as Partner Center reports them (the synced subscriptions): purchased seats of active license-based
/// subscriptions, and whether the customer has an Azure plan. Assigned seats need the customer's directory and are not read yet.
/// </summary>
public sealed record HomeLicensesDto(int TotalLicenses, int ActiveSubscriptions, bool HasAzure, IReadOnlyList<HomeLicenseDto> Top);

/// <summary>HOME-01: an open support case, as its requester (or their organization's admin) sees it.</summary>
public sealed record HomeCaseDto(Guid Id, string Number, string Subject, SupportCaseStatus Status, SupportSeverity Severity, DateTimeOffset UpdatedAt);

public sealed record HomeCasesDto(int Open, IReadOnlyList<HomeCaseDto> Recent);

/// <summary>HOME-01: «Inicio» of the customer: plans, licenses, active cases and the Microsoft service status.</summary>
public sealed record CustomerHomeDto(IReadOnlyList<HomePlanDto> Plans, HomeLicensesDto Licenses, HomeCasesDto Cases, ServiceStatusSnapshotDto ServiceStatus);

public static class CustomerHomeEndpoints
{
    public const int TopLicenses = 5;
    public const int RecentCases = 5;

    public static IServiceCollection AddCustomerHome(this IServiceCollection services)
    {
        services.AddOptions<ServiceStatusOptions>().BindConfiguration(ServiceStatusOptions.Section).ValidateDataAnnotations().ValidateOnStart();
        services.AddHttpClient(ServiceStatusMonitor.HttpClientName, http =>
        {
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("CspCommerceHub-ServiceStatus/1.0");
        }).RemoveAllLoggers();
        services.AddSingleton<ServiceStatusMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<ServiceStatusMonitor>());
        return services;
    }

    public static IEndpointRouteBuilder MapCustomerHomeEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/organizations/{organizationId:guid}/home", HomeAsync).WithTags("Organizations").Produces<CustomerHomeDto>();
        // Public data, cached in memory: any signed-in user (the fallback policy requires authentication).
        app.MapGet("/api/v1/service-status", (ServiceStatusMonitor monitor) => Results.Ok(monitor.Current)).WithTags("Support")
            .Produces<ServiceStatusSnapshotDto>();
        return app;
    }

    private static readonly SupportCaseStatus[] OpenStatuses = [SupportCaseStatus.New, SupportCaseStatus.InProgress, SupportCaseStatus.WaitingCustomer];

    /// <summary>Members of the organization only (the filters turn others into 404). Never another organization's data.</summary>
    private static async Task<IResult> HomeAsync(
        Guid organizationId, AppDbContext db, ServiceStatusMonitor status, TimeProvider clock, CancellationToken ct)
    {
        if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
        {
            return Results.NotFound();
        }
        var active = await ManagedServicePlans.ActiveAsync(db, organizationId, clock.GetUtcNow(), ct);
        var plans = new[] { ManagedServiceLine.Microsoft365, ManagedServiceLine.Azure }.Select(line =>
        {
            var p = active.Where(a => a.ServiceLine == line).OrderByDescending(a => a.Since).FirstOrDefault();
            return new HomePlanDto(line, p?.Name, p?.Percent, p?.Since);
        }).ToList();

        var subs = await db.CustomerSubscriptions.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId && s.MissingFromSourceSince == null)
            .Select(s => new { s.OfferName, s.FriendlyName, s.ProductType, s.Quantity, s.Status })
            .ToListAsync(ct);
        var live = subs.Where(s => string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase)).ToList();
        bool IsAzure(string? productType, string? offer) =>
            string.Equals(productType, "Azure", StringComparison.OrdinalIgnoreCase) || (offer?.StartsWith("Azure plan", StringComparison.OrdinalIgnoreCase) ?? false);
        var licenses = live.Where(s => !IsAzure(s.ProductType, s.OfferName)).ToList();
        var top = licenses.GroupBy(s => s.FriendlyName ?? s.OfferName ?? "—")
            .Select(g => new HomeLicenseDto(g.Key, g.Sum(s => s.Quantity)))
            .OrderByDescending(l => l.Quantity).ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase).Take(TopLicenses).ToList();

        // The support filters already limit cases to the caller's own (and, where allowed, their organization's).
        var open = await db.SupportCases.AsNoTracking()
            .Where(c => c.OrganizationId == organizationId && OpenStatuses.Contains(c.Status))
            .Select(c => new { c.Id, c.Number, c.Subject, c.Status, c.Severity, Updated = c.UpdatedAt ?? c.CreatedAt })
            .ToListAsync(ct);
        var recent = open.OrderByDescending(c => c.Updated).Take(RecentCases)
            .Select(c => new HomeCaseDto(c.Id, c.Number, c.Subject, c.Status, c.Severity, c.Updated)).ToList();

        return Results.Ok(new CustomerHomeDto(
            plans,
            new HomeLicensesDto(licenses.Sum(s => s.Quantity), live.Count, live.Any(s => IsAzure(s.ProductType, s.OfferName)), top),
            new HomeCasesDto(open.Count, recent),
            status.Current));
    }
}
